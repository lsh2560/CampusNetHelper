using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

internal interface INetCareTools
{
    // Read-only. Returns false with an "error" entry when the call itself was wrong.
    bool Call(string name, IDictionary<string, object> args, CancellationToken token, out Dictionary<string, object> result);
}

// Which adapter Windows would really use for the internet. A running accelerator takes
// over the default route; an installed but idle VPN does not.
internal sealed class NetCareRoute
{
    internal bool Taken;
    internal string Name;

    [DllImport("iphlpapi.dll")] private static extern int GetBestInterface(uint destination, out uint index);

    // Asks the local routing table only; nothing is sent to this address.
    internal static NetCareRoute Read(LinkSnapshot link)
    {
        var route = new NetCareRoute();
        try
        {
            uint best;
            if (link == null || link.Identity == null || GetBestInterface(BitConverter.ToUInt32(new byte[] { 1, 1, 1, 1 }, 0), out best) != 0) return route;
            foreach (NetworkInterface adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                int index;
                try { index = adapter.GetIPProperties().GetIPv4Properties().Index; } catch { continue; }
                if (index != best) continue;
                route.Taken = !link.Identity.StartsWith(adapter.Id, StringComparison.Ordinal);
                if (route.Taken) route.Name = adapter.Name;
                break;
            }
        }
        catch { }
        return route;
    }
}

internal sealed class NetCareDns
{
    internal string Mode = "未知";
    internal string[] Servers = new string[0], DhcpServers = new string[0];

    internal static NetCareDns Read(LinkSnapshot link)
    {
        var dns = new NetCareDns();
        try
        {
            if (link == null || String.IsNullOrEmpty(link.Identity)) return dns;
            string id = link.Identity.Split('|')[0];
            using (RegistryKey key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\" + id))
            {
                if (key == null) return dns;
                string[] manual = Split(key.GetValue("NameServer") as string);
                dns.DhcpServers = Split(key.GetValue("DhcpNameServer") as string);
                dns.Mode = manual.Length > 0 ? "手动" : "自动";
                dns.Servers = manual.Length > 0 ? manual : dns.DhcpServers;
            }
        }
        catch { }
        return dns;
    }
    private static string[] Split(string value) { return (value ?? "").Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries); }
}

// Where the live tools read from. Tests replace these; the app uses the defaults.
internal sealed class NetCareSources
{
    internal Func<LinkSnapshot> Link = PortalProbe.Link;
    internal Func<PortalState> Portal = PortalProbe.Check;
    internal ICampusProbe Probe = new CampusOnlyProbe();
    internal Func<WifiStatus> Wifi = WifiInfo.Current;
    internal Func<LinkSnapshot, NetCareRoute> Route = NetCareRoute.Read;
    internal Func<LinkSnapshot, NetCareDns> Dns = NetCareDns.Read;
    internal Func<Func<SpeedSample>> Traffic = delegate { return new NetworkSpeedMonitor().Read; };
    internal Func<DateTime, DateTime, List<QualitySample>> Quality = delegate(DateTime from, DateTime to) { return QualityHistory.Load(AppPaths.Quality, from, to); };
    internal Func<List<OutageRecord>> Outages = delegate { return OutageHistory.Load(AppPaths.OutageHistory); };
    internal Func<string> LastLoginFailure = NetCareLoginLog.LastFailure;
    internal Func<CampusStabilitySnapshot> Recorded;                 // game-mode recording, when there is one
    internal Func<string, CancellationToken, string> Ask;            // null: nobody to ask (background)
    internal Func<DateTime> Now = delegate { return DateTime.Now; };
    internal int Samples = 20, IntervalMs = 500;
}

// Why the last sign-in was refused, from this program's own log.
internal static class NetCareLoginLog
{
    internal static string LastFailure()
    {
        try { return File.Exists(AppPaths.Log) ? Classify(AppLog.ReadTail(AppPaths.Log, 65536), DateTime.Now) : null; }
        catch { return null; }
    }
    internal static string Classify(string[] lines, DateTime now)
    {
        for (int i = lines.Length - 1; i >= 0; i--)
        {
            DateTime time;
            if (lines[i].Length < 20 || !DateTime.TryParseExact(lines[i].Substring(0, 19), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out time)) continue;
            if (now - time > TimeSpan.FromHours(12)) return null;
            string text = lines[i];
            if (text.Contains("登录成功") || text.Contains("校园网认证在线") || text.Contains("已经登录")) return null;
            if (text.Contains("修改校园网密码")) return "要求修改密码";
            if (text.Contains("学校要求验证码")) return "要验证码";
            if (text.Contains("未通过账号检查") || text.Contains("认证被拒绝")) return "密码错误";
            if (text.Contains("运营商拨号失败")) return "拨号失败";
        }
        return null;
    }
}

internal sealed class LiveNetCareTools : INetCareTools
{
    private readonly NetCareSources source;
    private readonly Dictionary<string, Dictionary<string, object>> cache = new Dictionary<string, Dictionary<string, object>>();
    private LinkSnapshot link;
    private bool linkRead, sampled;
    private readonly List<object> gateway = new List<object>(), campus = new List<object>(), roams = new List<object>();
    private double download, upload, interval;
    private string sampleSource = "刚才的检测";

    internal LiveNetCareTools(NetCareSources source) { this.source = source ?? new NetCareSources(); }

    public bool Call(string name, IDictionary<string, object> args, CancellationToken token, out Dictionary<string, object> result)
    {
        token.ThrowIfCancellationRequested();
        args = args ?? new Dictionary<string, object>();
        string key = name + "|" + String.Join("|", args.OrderBy(a => a.Key).Select(a => a.Key + "=" + a.Value).ToArray());
        if (name != "ask_user" && cache.TryGetValue(key, out result)) return true;
        bool ok = true;
        switch (name)
        {
            case "get_portal_status": result = PortalStatus(); break;
            case "get_adapter_info": result = Adapter(); break;
            case "get_wifi_info": result = Wifi(token); break;
            case "ping_gateway": result = Gateway(token); break;
            case "ping_campus_server": result = Campus(token); break;
            case "get_dns_config": result = Dns(); break;
            case "get_traffic": result = Traffic(token); break;
            case "get_history": ok = History(args, out result); break;
            case "ask_user":
                string question = NetCareData.Text(args, "question");
                if (String.IsNullOrWhiteSpace(question)) { result = Error("ask_user 需要非空的 question"); return false; }
                string answer = source.Ask == null ? null : source.Ask(question.Trim(), token);
                result = new Dictionary<string, object> { { "answer", String.IsNullOrWhiteSpace(answer) ? "用户没有回答，请按现有数据判断" : answer.Trim() } };
                return true;
            default: result = Error("没有名为 " + name + " 的工具"); return false;
        }
        if (ok) cache[key] = result;
        return ok;
    }

    internal static Dictionary<string, object> Error(string message) { return new Dictionary<string, object> { { "error", message } }; }

    private LinkSnapshot Link()
    {
        if (!linkRead) { linkRead = true; try { link = source.Link(); } catch { link = null; } }
        return link;
    }
    private bool Ready { get { LinkSnapshot l = Link(); return l != null && l.State == LinkState.Ready; } }

    // Enough to recognise the network, not enough to identify the computer.
    internal static string Mask(string address)
    {
        string[] parts = (address ?? "").Split('.');
        return parts.Length == 4 ? parts[0] + "." + parts[1] + ".*.*" : null;
    }

    private Dictionary<string, object> PortalStatus()
    {
        var r = new Dictionary<string, object>();
        if (!Ready) { r["status"] = "状态不明"; r["on_campus"] = false; r["detail"] = "网卡没有连好，没有检查认证"; return r; }
        PortalState state = PortalState.Unknown;
        try { state = source.Portal(); } catch { }
        bool on = SchoolNetwork.OnCampus(Link().Ip, state);
        r["on_campus"] = on;
        if (!on) { r["status"] = "不在校园网"; r["detail"] = "当前地址不是校园网地址，也访问不到学校认证页"; return r; }
        if (state == PortalState.Online) { r["status"] = "在线"; r["detail"] = "学校认证页确认已登录"; return r; }
        if (state == PortalState.Unknown) { r["status"] = "状态不明"; r["detail"] = "学校认证页没有给出明确回答，不等于掉线"; return r; }
        string failure = source.LastLoginFailure == null ? null : source.LastLoginFailure();
        r["status"] = failure ?? "未登录";
        r["detail"] = failure == null ? "学校认证页要求登录" : "学校认证页要求登录；最近一次登录被拒绝，原因：" + failure;
        return r;
    }

    private Dictionary<string, object> Adapter()
    {
        LinkSnapshot l = Link();
        var r = new Dictionary<string, object>();
        r["type"] = l == null ? "未知" : l.Wireless ? "无线" : "有线";
        r["link"] = l == null ? "无法读取" : l.State == LinkState.Ready ? "已连接" : l.State == LinkState.NoIp ? "已连接但没有 IP" : "没有连接";
        r["ipv4"] = l == null ? null : Mask(l.Ip);
        r["gateway"] = l == null ? null : Mask(l.Gateway);
        NetCareRoute route = null;
        try { route = source.Route(l); } catch { }
        r["vpn_active"] = route != null && route.Taken;
        r["vpn_name"] = route != null && route.Taken ? route.Name : null;
        return r;
    }

    private Dictionary<string, object> Dns()
    {
        NetCareDns dns = null;
        try { dns = source.Dns(Link()); } catch { }
        dns = dns ?? new NetCareDns();
        return new Dictionary<string, object> { { "mode", dns.Mode }, { "servers", dns.Servers.Cast<object>().ToList() }, { "dhcp_servers", dns.DhcpServers.Cast<object>().ToList() } };
    }

    // Gateway, campus server, traffic and radio are sampled over the same few seconds, so
    // a spike in one can be matched with the others.
    private void Sample(CancellationToken token)
    {
        if (sampled) return;
        sampled = true;
        if (!Ready || UseRecording()) return;
        string gatewayAddress = CampusTargets.Gateway(Link());
        Func<SpeedSample> traffic = null;
        try { traffic = source.Traffic(); traffic(); } catch { traffic = null; }
        string bssid = null;
        interval = source.IntervalMs / 1000.0;
        bool gatewaySilent = gatewayAddress == null, campusSilent = false;
        for (int i = 0; i < source.Samples; i++)
        {
            token.ThrowIfCancellationRequested();
            var clock = Stopwatch.StartNew();
            Task<CampusProbeResult> g = gatewaySilent ? null : Task.Factory.StartNew(delegate { return source.Probe.Ping(gatewayAddress, CancellationToken.None); });
            Task<CampusProbeResult> c = campusSilent ? null : Task.Factory.StartNew(delegate { return source.Probe.Ping(CampusTargets.Portal, CancellationToken.None); });
            if (Link().Wireless)
            {
                try
                {
                    WifiStatus wifi = source.Wifi();
                    if (wifi != null && bssid != null && wifi.Bssid != bssid) roams.Add(Math.Round(i * interval, 1));
                    if (wifi != null) bssid = wifi.Bssid;
                }
                catch { }
            }
            if (g != null) gateway.Add(Reply(g));
            if (c != null) campus.Add(Reply(c));
            // A gateway that ignores ping stays silent; waiting on it would only slow the check down.
            if (!gatewaySilent && gateway.Count == 5 && gateway.All(x => x == null)) gatewaySilent = true;
            if (!campusSilent && campus.Count == 5 && campus.All(x => x == null)) campusSilent = true;
            int rest = source.IntervalMs - (int)clock.ElapsedMilliseconds;
            if (rest > 0 && i < source.Samples - 1 && token.WaitHandle.WaitOne(rest)) token.ThrowIfCancellationRequested();
        }
        if (traffic != null) try { SpeedSample s = traffic(); download = s.Download; upload = s.Upload; } catch { }
    }

    private static object Reply(Task<CampusProbeResult> task)
    {
        try { return task.Result.Milliseconds.HasValue ? (object)task.Result.Milliseconds.Value : null; } catch { return null; }
    }

    // A game-mode recording of the last minutes covers far more than a fresh 10-second look.
    private bool UseRecording()
    {
        if (source.Recorded == null) return false;
        CampusStabilitySnapshot snapshot = source.Recorded();
        if (snapshot == null || snapshot.Samples == null || snapshot.Samples.Length == 0) return false;
        int segment = snapshot.Samples.Last().Segment;
        DateTimeOffset oldest = DateTimeOffset.UtcNow.AddMinutes(-10);
        CampusStabilitySample[] samples = snapshot.Samples.Where(s => s.Segment == segment && s.Time >= oldest).ToArray();
        if (samples.Length < 30 || samples.Last().Identity != Link().Identity) return false;
        samples = samples.Skip(Math.Max(0, samples.Length - 150)).ToArray();
        interval = 2; sampleSource = "游戏模式记录";
        for (int i = 0; i < samples.Length; i++)
        {
            gateway.Add(samples[i].GatewayPing.Milliseconds.HasValue ? (object)samples[i].GatewayPing.Milliseconds.Value : null);
            campus.Add(samples[i].PortalPing.Milliseconds.HasValue ? (object)samples[i].PortalPing.Milliseconds.Value : null);
            if (samples[i].Roamed) roams.Add(Math.Round((samples[i].Time - samples[0].Time).TotalSeconds));
        }
        download = NetCareData.Median(samples.Where(s => s.Download.HasValue).Select(s => s.Download.Value)) ?? 0;
        upload = NetCareData.Median(samples.Where(s => s.Upload.HasValue).Select(s => s.Upload.Value)) ?? 0;
        return true;
    }

    private Dictionary<string, object> Series(List<object> values)
    {
        var r = new Dictionary<string, object> { { "interval_seconds", interval }, { "source", sampleSource }, { "rtt_ms", values } };
        NetCareData.AddPingTotals(r);
        return r;
    }

    private Dictionary<string, object> Gateway(CancellationToken token)
    {
        Sample(token);
        Dictionary<string, object> r = Series(gateway);
        if (gateway.Count > 0 && gateway.All(x => x == null)) r["note"] = "网关没有回应 Ping。校园网里这很常见，不代表断网";
        return r;
    }

    private Dictionary<string, object> Campus(CancellationToken token)
    {
        Sample(token);
        Dictionary<string, object> r = Series(campus);
        if (!Ready || campus.Any(x => x != null)) return r;
        // No ping replies: time the sign-in page instead, the one campus service that must answer.
        var times = new List<object>();
        for (int i = 0; i < 3; i++)
        {
            token.ThrowIfCancellationRequested();
            var clock = Stopwatch.StartNew();
            string answer = null;
            try { answer = source.Probe.PortalHttp(token); } catch (OperationCanceledException) { throw; } catch { }
            times.Add(answer != null && Regex.IsMatch(answer, @"HTTP \d{3}") ? (object)(double)clock.ElapsedMilliseconds : null);
        }
        r["http_ms"] = times;
        r["http_no_response"] = times.Count(x => x == null);
        double[] replies = times.OfType<double>().ToArray();
        if (replies.Length > 0) r["http_median_ms"] = NetCareData.Median(replies);
        r["note"] = replies.Length > 0 ? "校内服务不回应 Ping，改用认证页的响应时间" : "校内服务没有回应";
        return r;
    }

    private Dictionary<string, object> Wifi(CancellationToken token)
    {
        if (Link() == null || !Link().Wireless) return new Dictionary<string, object> { { "connected", false }, { "note", "当前用的是有线网络" } };
        Sample(token);
        WifiStatus wifi = null;
        try { wifi = source.Wifi(); } catch { }
        if (wifi == null) return new Dictionary<string, object> { { "connected", false }, { "note", "读不到无线信息" } };
        return new Dictionary<string, object>
        {
            { "connected", true }, { "rssi_dbm", wifi.Rssi.HasValue ? (object)wifi.Rssi.Value : null }, { "quality_percent", wifi.Quality },
            { "band", wifi.Band }, { "channel", wifi.Channel.HasValue ? (object)wifi.Channel.Value : null }, { "roam_at_seconds", roams },
        };
    }

    private Dictionary<string, object> Traffic(CancellationToken token)
    {
        Sample(token);
        var r = new Dictionary<string, object> { { "download_mib_s", Math.Round(download / 1048576, 2) }, { "upload_kib_s", Math.Round(upload / 1024, 1) } };
        NetCareData.AddTrafficJudgement(r);
        return r;
    }

    private bool History(IDictionary<string, object> args, out Dictionary<string, object> result)
    {
        DateTime now = source.Now(), from = now.AddHours(-24), to = now;
        string a = NetCareData.Text(args, "from"), b = NetCareData.Text(args, "to");
        if (!String.IsNullOrEmpty(a) && !Parse(a, out from) || !String.IsNullOrEmpty(b) && !Parse(b, out to))
        { result = Error("时间格式应为 yyyy-MM-dd HH:mm"); return false; }
        if (to > now) to = now;
        if (from >= to) { result = Error("from 必须早于 to，且不能晚于现在"); return false; }
        List<QualitySample> samples = source.Quality(now.AddDays(-QualityHistory.KeepDays).ToUniversalTime(), now.ToUniversalTime());
        result = NetCareHistory.Summarize(samples, source.Outages(), from, to, now);
        return true;
    }

    private static bool Parse(string text, out DateTime value)
    {
        return DateTime.TryParseExact(text.Trim(), new[] { "yyyy-MM-dd HH:mm", "yyyy-MM-dd H:mm", "yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd HH:mm:ss" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out value);
    }
}

// What the saved records say about a past period, measured against this computer's own
// usual level rather than a fixed number.
internal static class NetCareHistory
{
    internal const int SlowFloorMs = 1000;

    internal static double? Usual(IEnumerable<QualitySample> samples)
    {
        double[] values = samples.Where(s => s.State == QualitySample.Ok && s.PortalMs >= 0).Select(s => (double)s.PortalMs).ToArray();
        return values.Length < 20 ? null : NetCareData.Median(values);
    }
    internal static double SlowLimit(double? usual) { return Math.Max(SlowFloorMs, (usual ?? 0) * 5); }

    private static DateTime Local(long ticks) { return new DateTime(ticks, DateTimeKind.Utc).ToLocalTime(); }

    internal static Dictionary<string, object> Summarize(IList<QualitySample> all, IList<OutageRecord> outages, DateTime from, DateTime to, DateTime now)
    {
        all = all ?? new List<QualitySample>(); outages = outages ?? new List<OutageRecord>();
        QualitySample[] period = all.Where(s => Local(s.Ticks) >= from && Local(s.Ticks) <= to).ToArray();
        // Records made away from campus say nothing about the campus network.
        QualitySample[] campus = period.Where(s => s.State == QualitySample.Ok || s.State == QualitySample.Auth).ToArray();
        double? usual = Usual(all);
        double limit = SlowLimit(usual);
        var r = new Dictionary<string, object>
        {
            { "from", from.ToString("yyyy-MM-dd HH:mm") }, { "to", to.ToString("yyyy-MM-dd HH:mm") }, { "has_data", campus.Length > 0 },
            { "checks", campus.Length }, { "off_campus_or_unknown_checks", period.Length - campus.Length },
        };
        OutageRecord[] drops = outages.Where(o => Local(o.startUtc) >= from && Local(o.startUtc) <= to).ToArray();
        r["drop_count"] = drops.Length;
        r["drops"] = drops.Take(10).Select(o => (object)(Local(o.startUtc).ToString("MM-dd HH:mm") + (o.endUnknown || o.endUtc == 0 ? " 掉线，恢复时间未知" :
            " 掉线，约 " + OutageSummary.Duration(TimeSpan.FromTicks(o.endUtc - o.startUtc).TotalSeconds) + "后恢复"))).ToList();
        double[] portal = campus.Where(s => s.State == QualitySample.Ok && s.PortalMs >= 0).Select(s => (double)s.PortalMs).ToArray();
        if (portal.Length > 0) { r["portal_median_ms"] = NetCareData.Median(portal); r["portal_max_ms"] = portal.Max(); }
        r["usual_portal_median_ms"] = usual.HasValue ? (object)usual.Value : null;
        r["slow_limit_ms"] = limit;
        var slow = new List<object>();
        foreach (var slot in campus.Where(s => s.State == QualitySample.Ok && s.PortalMs >= 0)
            .GroupBy(s => { DateTime t = Local(s.Ticks); return t.Date.AddMinutes(((int)t.TimeOfDay.TotalMinutes / 15) * 15); }).OrderBy(g => g.Key))
        {
            double[] v = slot.Select(s => (double)s.PortalMs).ToArray();
            if (v.Count(x => x >= limit) < 2 && NetCareData.Median(v) < limit) continue;
            slow.Add(slot.Key.ToString("MM-dd HH:mm") + "–" + slot.Key.AddMinutes(15).ToString("HH:mm") + " 认证页最慢 " + v.Max().ToString("0") + " ms");
        }
        r["slow_period_count"] = slow.Count;
        r["slow_periods"] = slow.Take(12).ToList();
        int replied = campus.Count(s => s.GatewayMs >= 0);
        r["gateway_answers_ping"] = replied > 0;
        OutageSummary pattern = OutageSummary.From(outages, now);
        r["four_week_pattern"] = pattern.Headline;
        if (campus.Length == 0) r["note"] = "这段时间没有校园网记录，可能没开「自动保持在线」、电脑睡眠，或不在学校";
        return r;
    }
}
