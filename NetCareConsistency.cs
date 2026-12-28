using System;
using System.Collections.Generic;
using System.Linq;

// Real runs showed a model quoting true numbers and still concluding the opposite ("no
// spikes to the gateway" → "weak Wi-Fi causes the lag"). Each conclusion therefore has
// conditions the measurements must meet; this only rejects contradictions, it never picks.
internal static class NetCareConsistency
{
    private sealed class Path
    {
        internal bool Measured, Silent, Uneven, Slow; internal int Spikes;
        internal bool Bad { get { return Uneven || Slow; } }
        internal static Path From(NetCareStep step)
        {
            var p = new Path();
            if (step == null) return p;
            double attempts = NetCareData.Number(step.Result, "attempts") ?? 0, missing = NetCareData.Number(step.Result, "no_response") ?? 0;
            double? page = NetCareData.Number(step.Result, "http_median_ms"), median = NetCareData.Number(step.Result, "median_ms");
            p.Measured = attempts > 0; p.Silent = attempts > 0 && missing >= attempts;
            p.Spikes = (int)(NetCareData.Number(step.Result, "spike_count") ?? 0);
            p.Uneven = p.Spikes > 0 || !p.Silent && missing * 100 >= attempts * 15 && missing > 0;
            p.Slow = median > 40 || page > NetCareHistory.SlowFloorMs || NetCareData.Number(step.Result, "http_no_response") >= 2;
            return p;
        }
    }

    // Null when the conclusion can stand; otherwise what contradicts it, in words a model can act on.
    internal static string Problem(NetCareDiagnosis d, NetCareIntent intent)
    {
        Func<string, NetCareStep> last = delegate(string tool) { return d.Steps.LastOrDefault(s => s.Ok && s.Tool == tool && s.Result != null); };
        NetCareStep portal = last("get_portal_status"), adapter = last("get_adapter_info"), wifi = last("get_wifi_info"), dns = last("get_dns_config"), traffic = last("get_traffic");
        Path gateway = Path.From(last("ping_gateway")), campus = Path.From(last("ping_campus_server"));
        string status = portal == null ? null : NetCareData.Text(portal.Result, "status");
        if (status == null) return "还没有查 get_portal_status";

        string needed = Status(d.Cause);
        if (needed != null) return status == needed ? null : "认证状态是「" + status + "」，不是「" + needed + "」";
        switch (d.Cause)
        {
            case "no_link": return adapter == null ? Unchecked("get_adapter_info") : NetCareData.Text(adapter.Result, "link") == "已连接" ? "网卡显示已连接" : null;
            case "no_valid_ip":
                if (adapter == null) return Unchecked("get_adapter_info");
                string ip = NetCareData.Text(adapter.Result, "ipv4");
                return ip != null && !ip.StartsWith("169.254", StringComparison.Ordinal) && NetCareData.Text(adapter.Result, "gateway") != null ? "网卡已经拿到正常的 IP 和网关" : null;
            case "vpn_interference":
                if (adapter == null) return Unchecked("get_adapter_info");
                return !NetCareData.Flag(adapter.Result, "vpn_active") ? "vpn_active 是 false，没有加速器在接管网络" : campus.Measured && !campus.Silent && !campus.Slow ? "校内服务并没有整段变慢" : null;
            case "dns_misconfig": return dns == null ? Unchecked("get_dns_config") : NetCareData.Text(dns.Result, "mode") == "自动" ? "DNS 是自动获取的" : null;
            case "past_drop": return AnyHistory(d, "drop_count") ? null : "历史记录里没有掉线";
            case "past_slow": return AnyHistory(d, "slow_period_count") ? null : "历史记录里没有变慢时段";
        }

        // What follows judges the line as it is now, so it has to have been measured.
        if (!intent.OtherDevice || d.Cause != "insufficient_info")
        {
            if (!gateway.Measured) return Unchecked("ping_gateway");
            if (!campus.Measured) return Unchecked("ping_campus_server");
        }
        // What the person remembers about last night cannot be refuted by how the line looks now.
        if (intent.Past && d.Steps.Any(s => s.Ok && s.Tool == "ask_user") && d.Cause != "no_fault") return null;
        bool any = gateway.Bad || campus.Bad, pingOnly = campus.Silent && !campus.Slow && status == "在线";
        const string NotDown = "校内服务只是不回应 Ping，认证在线，没有变慢的证据，不等于有故障";
        switch (d.Cause)
        {
            case "local_traffic":
                if (traffic == null) return Unchecked("get_traffic");
                return !NetCareData.Flag(traffic.Result, "above_usual") ? "above_usual 是 false，流量不算高" : !any ? "流量虽然高，但网关和校内服务都没有尖峰，网络没有受影响，这不算故障" : null;
            case "wifi_weak": case "wifi_scan": case "wifi_roaming":
                if (wifi == null) return Unchecked("get_wifi_info");
                if (!gateway.Silent && !gateway.Bad) return "到网关没有尖峰，说明无线这一段没受影响，卡顿不是无线造成的";
                if (gateway.Silent && !campus.Bad) return "校内服务没有尖峰，现在没有卡顿";
                double? rssi = NetCareData.Number(wifi.Result, "rssi_dbm"), quality = NetCareData.Number(wifi.Result, "quality_percent");
                if (d.Cause == "wifi_weak") return (rssi.HasValue ? rssi > -70 : quality > 55) ? "无线信号并不弱" : null;
                if (d.Cause == "wifi_roaming") return NetCareData.Series(wifi.Result, "roam_at_seconds").Count == 0 ? "roam_at_seconds 是空的，没有切换热点" : null;
                NetCareStep first = last(gateway.Silent ? "ping_campus_server" : "ping_gateway");
                return (NetCareData.Text(first.Result, "spike_pattern") ?? "").StartsWith("有规律", StringComparison.Ordinal) ? null : "spike_pattern 不是每分钟一次的规律";
            case "gateway_link":
                if (gateway.Silent) return "网关完全不回应，看不出这一段好不好";
                if (!gateway.Bad) return "到网关没有尖峰";
                if (wifi == null || NetCareData.Get(wifi.Result, "rssi_dbm") == null && NetCareData.Get(wifi.Result, "quality_percent") == null) return null;
                if ((NetCareData.Text(last("ping_gateway").Result, "spike_pattern") ?? "").StartsWith("有规律", StringComparison.Ordinal) && NetCareData.Series(wifi.Result, "roam_at_seconds").Count == 0) return "尖峰大约每分钟一次，很有规律，更像 wifi_scan";
                return Weak(wifi) ? "无线信号弱，按判定顺序应先考虑 wifi_weak" : null;
            case "campus_line": return pingOnly ? NotDown : gateway.Bad && !gateway.Silent ? "到网关就已经有尖峰，问题不只在校内线路" : !campus.Bad && !campus.Silent ? "校内服务没有尖峰也不慢" : null;
            case "path_unclear": return pingOnly ? NotDown : !gateway.Silent ? "网关有回应，可以分清是哪一段，不应该答 path_unclear" + (status == "状态不明" ? "；认证状态是「状态不明」" : "") : !campus.Bad && !campus.Silent ? "校内服务没有尖峰也不慢" : null;
            case "no_fault":
                if (status != "在线") return "认证状态是「" + status + "」，不能说没有问题";
                return gateway.Spikes >= 3 || campus.Spikes >= 3 || campus.Slow || gateway.Slow ? "现在就有明显的尖峰或整段变慢，不能说没有问题" : null;
            case "insufficient_info":
                return !intent.OtherDevice && (gateway.Spikes >= 3 || campus.Spikes >= 3) ? "现在就能查到明显的尖峰，应该按现在的数据判断" : null;
        }
        return null;
    }

    private static bool Weak(NetCareStep wifi)
    {
        double? rssi = NetCareData.Number(wifi.Result, "rssi_dbm"), quality = NetCareData.Number(wifi.Result, "quality_percent");
        return rssi.HasValue ? rssi < -72 : quality < 45;
    }
    private static string Unchecked(string tool) { return "还没有查 " + tool; }
    private static bool AnyHistory(NetCareDiagnosis d, string field) { return d.Steps.Any(s => s.Ok && s.Tool == "get_history" && NetCareData.Number(s.Result, field) > 0); }
    private static string Status(string cause)
    {
        switch (cause)
        {
            case "auth_expired": return "未登录"; case "auth_wrong_password": return "密码错误"; case "auth_captcha": return "要验证码";
            case "auth_change_password": return "要求修改密码"; case "auth_dial_failed": return "拨号失败"; case "auth_unclear": return "状态不明"; case "not_on_campus": return "不在校园网";
            default: return null;
        }
    }
}
