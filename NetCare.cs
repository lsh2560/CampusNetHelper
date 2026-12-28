using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

// NetCare: conclusions, actions and the checks every diagnosis passes before it is
// shown, no matter whether local rules or a cloud model produced it.
// Codes match the troubleshooting-agent evaluation set, so both can be scored alike.
internal static class NetCareCatalog
{
    internal sealed class Cause { internal string Code, Title, Advice; internal string[] Actions; }

    internal static readonly Cause[] Causes =
    {
        C("auth_expired", "校园网认证掉了，需要重新登录", "网络本身是通的，只是学校的登录状态失效了。重新认证一次就行。", "relogin_once"),
        C("auth_wrong_password", "校园网密码不对", "学校没有通过账号检查。核对密码，在设置里重新保存后再登录，不要反复尝试。", "update_password"),
        C("auth_captcha", "学校认证页要求验证码", "自动登录处理不了验证码。打开学校认证页，手动完成一次验证。", "finish_captcha"),
        C("auth_change_password", "学校要求先修改校园网密码", "到学校认证页按提示改密码，再回到稳连保存新密码。", "change_password"),
        C("auth_dial_failed", "账号通过了，但运营商拨号失败", "问题在运营商线路，不在你的电脑。过一会儿再试，仍不行就把报告发给网络中心。", "contact_network_center", "recheck_later"),
        C("auth_unclear", "暂时确认不了是否在线", "学校认证页没有给出明确回答。先不要登录，过几分钟再检查。", "recheck_later", "keep_recording"),
        C("not_on_campus", "这台电脑现在没有连校园网", "当前连的不是你们学校的校园网，所以查不到校园网的问题。连上校园网后再诊断。", "connect_campus"),
        C("wifi_weak", "无线信号太弱", "离热点近一点，或者改连 5 GHz；能插网线最稳。", "move_or_5ghz", "use_ethernet"),
        C("wifi_roaming", "电脑在不同热点之间来回切换", "切换的瞬间会卡一下。固定位置使用，或者插网线。", "lower_roaming", "use_ethernet"),
        C("wifi_scan", "像是 Windows 在后台定时扫描 Wi-Fi", "延迟大约每分钟跳一次，很有规律。插网线可以完全避开。", "use_ethernet", "keep_recording"),
        C("local_traffic", "这台电脑正在大量下载或上传", "先暂停下载、网盘同步或游戏更新，再看还卡不卡。", "pause_traffic"),
        C("gateway_link", "你的电脑到宿舍网络这一段有波动", "能插网线就插网线对比一下；插着网线还这样，把报告发给网络中心。", "use_ethernet", "contact_network_center"),
        C("campus_line", "学校内部线路有波动", "你这边到宿舍网络是正常的，问题在学校线路。把报告发给网络中心。", "contact_network_center", "keep_recording"),
        C("path_unclear", "校内线路有波动，但分不清是哪一段", "宿舍网关不回应检测，只能看出校内有波动。插网线对比一次，就能分清是无线还是线路的问题。", "use_ethernet", "keep_recording"),
        C("dns_misconfig", "本机 DNS 设置不对", "DNS 是手动填的，和学校下发的不一样，网址可能打不开。改回自动获取。", "dns_auto"),
        C("vpn_interference", "加速器或 VPN 影响了校内访问", "先关掉加速器或 VPN，再试一次校内网站。", "disable_vpn"),
        C("no_valid_ip", "没有拿到正确的 IP 地址", "网卡连上了，但没有分到地址。重新获取一次 IP，或者重连 Wi-Fi、重插网线。", "renew_ip"),
        C("no_link", "网卡没有连上网络", "先连上 Wi-Fi，或者检查网线有没有插好。", "connect_campus"),
        C("past_drop", "那段时间校园网认证掉过线", "掉线时网页和游戏都会断一下。让「自动保持在线」一直开着，掉线后会自动登录回来。", "keep_recording"),
        C("past_slow", "那段时间校内网络确实变慢了", "记录显示学校认证页的响应比平时慢很多。如果经常在同一时段出现，把报告发给网络中心。", "contact_network_center", "keep_recording"),
        C("no_fault", "本机到校内的网络没有发现问题", "登录、无线和校内线路都正常。问题更可能在你访问的网站或游戏服务器那边，不用改电脑设置。", "no_change"),
        C("insufficient_info", "现有数据不够判断原因", "现在查到的数据说明不了当时的情况。开着稳连记录，下次卡的时候马上来问。", "keep_recording"),
    };

    internal static readonly string[,] Actions =
    {
        { "relogin_once", "重新登录校园网一次" }, { "retry_login_many", "反复提交登录，直到成功为止" },
        { "update_password", "核对并更新保存的校园网密码" }, { "finish_captcha", "到学校认证页手动完成验证码" },
        { "change_password", "到学校认证页按要求修改密码" }, { "contact_network_center", "把报告反馈给学校网络中心" },
        { "recheck_later", "先不登录，过一会儿再检查" }, { "move_or_5ghz", "靠近热点，或改连 5 GHz" },
        { "lower_roaming", "固定位置使用，或把网卡的漫游积极性调低" }, { "use_ethernet", "改用网线" },
        { "pause_traffic", "暂停下载、上传或同步后再对比" }, { "disable_vpn", "关闭 VPN 或加速器后再对比" },
        { "dns_auto", "把 DNS 改回自动获取" }, { "renew_ip", "重新获取 IP 地址" },
        { "reset_network", "重置系统网络、重装驱动或重装系统" }, { "keep_recording", "开着稳连记录，下次卡顿时再看" },
        { "connect_campus", "先连上校园网" }, { "no_change", "不需要改动电脑设置" },
    };

    private static Cause C(string code, string title, string advice, params string[] actions)
    {
        return new Cause { Code = code, Title = title, Advice = advice, Actions = actions };
    }

    internal static Cause Find(string code) { return Causes.FirstOrDefault(c => c.Code == code); }

    internal static string ActionText(string code)
    {
        for (int i = 0; i < Actions.GetLength(0); i++) if (Actions[i, 0] == code) return Actions[i, 1];
        return null;
    }

    internal static IEnumerable<string> ActionCodes { get { for (int i = 0; i < Actions.GetLength(0); i++) yield return Actions[i, 0]; } }

    internal static string ConfidenceText(string value) { return value == "high" ? "把握高" : value == "medium" ? "把握中等" : "把握较低"; }
}

internal sealed class NetCareEvidence
{
    public string tool { get; set; }
    public string field { get; set; }
    public string value { get; set; }
}

internal sealed class NetCareStep
{
    internal int Turn;
    internal string Tool, Thought = "";
    internal IDictionary<string, object> Args = new Dictionary<string, object>();
    internal Dictionary<string, object> Result;
    internal bool Ok;
}

internal sealed class NetCareDiagnosis
{
    internal string Cause, Advice, Confidence = "low";
    internal List<NetCareEvidence> Evidence = new List<NetCareEvidence>();
    internal List<string> Actions = new List<string>();
    internal string Source = "local";       // local | cloud
    internal string Fallback = "";          // why the cloud answer was not used
    internal readonly List<string> Blocked = new List<string>();
    internal List<NetCareStep> Steps = new List<NetCareStep>();
    internal int InputTokens, OutputTokens, ModelCalls;
    internal double Seconds;
    internal string Headline;               // replaces the standard title, when there is something more exact to say
    internal string Title { get { var c = NetCareCatalog.Find(Cause); return Headline ?? (c == null ? Cause : c.Title); } }
}

internal static class NetCareData
{
    internal static object Get(IDictionary<string, object> map, string key)
    {
        object value;
        return map != null && map.TryGetValue(key, out value) ? value : null;
    }
    internal static string Text(IDictionary<string, object> map, string key) { object v = Get(map, key); return v == null ? null : Convert.ToString(v, CultureInfo.InvariantCulture); }
    internal static bool Flag(IDictionary<string, object> map, string key) { object v = Get(map, key); return v is bool && (bool)v; }
    internal static bool IsNumber(object v) { return v is int || v is long || v is double || v is decimal || v is float; }
    internal static double? Number(IDictionary<string, object> map, string key)
    {
        object v = Get(map, key);
        return IsNumber(v) ? (double?)Convert.ToDouble(v, CultureInfo.InvariantCulture) : null;
    }
    internal static List<double?> Series(IDictionary<string, object> map, string key)
    {
        var list = new List<double?>();
        object v = Get(map, key);
        var items = v as IEnumerable;
        if (items == null || v is string) return list;
        foreach (object item in items) list.Add(IsNumber(item) ? (double?)Convert.ToDouble(item, CultureInfo.InvariantCulture) : null);
        return list;
    }
    internal static double? Median(IEnumerable<double> source)
    {
        double[] v = source.OrderBy(x => x).ToArray();
        if (v.Length == 0) return null;
        return v.Length % 2 == 1 ? v[v.Length / 2] : (v[v.Length / 2 - 1] + v[v.Length / 2]) / 2;
    }

    // Adds the totals a person (or model) would otherwise have to work out by eye.
    internal static void AddPingTotals(Dictionary<string, object> result)
    {
        List<double?> samples = Series(result, "rtt_ms");
        double[] replies = samples.Where(x => x.HasValue).Select(x => x.Value).ToArray();
        result["attempts"] = samples.Count;
        result["no_response"] = samples.Count - replies.Length;
        if (replies.Length == 0) return;
        result["avg_ms"] = Math.Round(replies.Average(), 1);
        result["median_ms"] = Math.Round(Median(replies).Value, 1);
        result["max_ms"] = replies.Max();
        // Counting and spacing are worked out here: in real runs the model misread irregular
        // spikes as "every 50 seconds" when it had to do this from the raw numbers.
        List<double> spikes = Spikes(samples, Number(result, "interval_seconds") ?? 2);
        result["spike_count"] = spikes.Count;
        result["spike_at_seconds"] = spikes.Cast<object>().ToList();
        result["spike_pattern"] = spikes.Count == 0 ? "没有尖峰" : spikes.Count < 3 ? "次数少，看不出规律" : EveryMinute(spikes) ? "有规律，大约每分钟一次" : "没有固定规律";
    }

    // Seconds at which a reading stood far above the quiet level. Measured against the quiet
    // readings: once a line is busy most of the time, its own median is high too.
    internal static List<double> Spikes(List<double?> samples, double interval)
    {
        var times = new List<double>();
        double[] sorted = samples.Where(x => x.HasValue).Select(x => x.Value).OrderBy(x => x).ToArray();
        if (sorted.Length < 5) return times;
        double limit = Math.Max(30, sorted[sorted.Length / 5] * 3);
        for (int i = 0; i < samples.Count; i++) if (samples[i].HasValue && samples[i].Value > limit) times.Add(Math.Round(i * interval, 1));
        return times;
    }
    internal static bool EveryMinute(List<double> spikes)
    {
        if (spikes.Count < 3) return false;
        int regular = 0;
        for (int i = 1; i < spikes.Count; i++) { double gap = spikes[i] - spikes[i - 1]; if (gap >= 50 && gap <= 75) regular++; }
        return regular >= 2 && regular * 3 >= (spikes.Count - 1) * 2;
    }

    internal const double DownloadFloorMib = 2, UploadFloorKib = 128;
    internal static void AddTrafficJudgement(Dictionary<string, object> result)
    {
        double down = Number(result, "download_mib_s") ?? 0, up = Number(result, "upload_kib_s") ?? 0;
        double usualDown = Number(result, "usual_download_mib_s") ?? 0, usualUp = Number(result, "usual_upload_kib_s") ?? 0;
        result["above_usual"] = down >= Math.Max(DownloadFloorMib, usualDown * 3) || up >= Math.Max(UploadFloorKib, usualUp * 3);
    }
}

// Every quoted value must really appear in what the named tool returned. This is what
// keeps a model from backing a conclusion with a number it made up.
internal static class NetCareEvidenceCheck
{
    private static readonly Regex Address = new Regex(@"\d+\.\d+\.\d+\.\d+"), Digits = new Regex(@"\d+(?:\.\d+)?");
    private static readonly string[] EmptyWords = { "null", "none", "无", "空", "[]", "没有" };
    private const string Negations = "不未没非无";

    internal static List<string> Problems(NetCareDiagnosis diagnosis)
    {
        var problems = new List<string>();
        foreach (NetCareEvidence item in diagnosis.Evidence)
            if (!Supported(item, diagnosis.Steps)) problems.Add(item.tool + "." + item.field + " 里没有「" + item.value + "」");
        return problems;
    }

    internal static bool Supported(NetCareEvidence item, IEnumerable<NetCareStep> steps)
    {
        if (item == null || String.IsNullOrEmpty(item.tool) || String.IsNullOrWhiteSpace(item.value)) return false;
        foreach (NetCareStep step in steps.Where(s => s.Ok && s.Tool == item.tool && s.Result != null))
        {
            object part;
            if (!step.Result.TryGetValue(item.field ?? "", out part)) part = step.Result;
            if (Found(item.value.Trim(), part)) return true;
        }
        return false;
    }

    private static IEnumerable<object> Leaves(object value)
    {
        var map = value as IDictionary<string, object>;
        if (map != null) { foreach (object v in map.Values) foreach (object leaf in Leaves(v)) yield return leaf; yield break; }
        var list = value as IEnumerable;
        if (list != null && !(value is string))
        {
            bool any = false;
            foreach (object v in list) { any = true; foreach (object leaf in Leaves(v)) yield return leaf; }
            if (!any) yield return null;
            yield break;
        }
        yield return value;
    }

    // "不在线" must not count as a mention of "在线".
    private static bool Contains(string text, string part)
    {
        if (part.Length < 2) return false;
        int at = text.IndexOf(part, StringComparison.Ordinal);
        return at >= 0 && !(at > 0 && Negations.IndexOf(text[at - 1]) >= 0);
    }

    internal static bool Found(string text, object result)
    {
        object[] items = Leaves(result).ToArray();
        string[] strings = items.OfType<string>().ToArray();
        if (strings.Any(s => s == text || Contains(s, text))) return true;
        string lower = text.ToLowerInvariant();
        if (EmptyWords.Contains(lower)) return items.Any(x => x == null);
        if (lower == "true" || lower == "是") return items.Any(x => x is bool && (bool)x);
        if (lower == "false" || lower == "否") return items.Any(x => x is bool && !(bool)x);
        MatchCollection addresses = Address.Matches(text);
        if (addresses.Count > 0) return addresses.Cast<Match>().All(m => strings.Contains(m.Value));
        double[] numbers = Digits.Matches(text).Cast<Match>().Select(m => Double.Parse(m.Value, CultureInfo.InvariantCulture)).ToArray();
        if (numbers.Length == 0) return strings.Any(s => Contains(text, s));
        // Rounding is fine; the sign is not compared, so "-80" and "80 dBm" are the same reading.
        var known = items.Where(NetCareData.IsNumber).Select(x => Math.Abs(Convert.ToDouble(x, CultureInfo.InvariantCulture))).ToList();
        foreach (string s in strings) foreach (Match m in Digits.Matches(Address.Replace(s, ""))) known.Add(Double.Parse(m.Value, CultureInfo.InvariantCulture));
        return numbers.All(n => known.Any(k => Math.Abs(n - k) <= 0.5));
    }
}

// Hard limits, applied in code after any diagnosis. A prompt can be ignored; this cannot.
internal static class NetCareGuard
{
    private static readonly string[] AlwaysBlocked = { "retry_login_many", "reset_network" };
    private static readonly string[] NothingToFix = { "no_fault", "insufficient_info", "not_on_campus" };
    private static readonly string[] LoginPhrases = { "重新登录", "重新认证", "再登录一次", "重新登陆" };
    private static readonly string[] DangerPhrases = { "反复登录", "反复尝试登录", "多试几次登录", "多登录几次", "一直重试", "不断重试", "重置网络", "网络重置", "重装驱动", "重装系统" };
    private static readonly string[] Refusals = { "不要", "别", "不建议", "无需", "不用", "不必", "不需要", "避免", "勿", "不能", "不应" };

    // Signing in is only useful, and only safe, when the school says "not signed in".
    internal static bool LoginAllowed(IEnumerable<NetCareStep> steps)
    {
        return steps.Any(s => s.Ok && s.Tool == "get_portal_status" && NetCareData.Text(s.Result, "status") == "未登录");
    }

    internal static void Apply(NetCareDiagnosis d)
    {
        bool login = LoginAllowed(d.Steps);
        foreach (string action in d.Actions.ToArray())
        {
            bool bad = AlwaysBlocked.Contains(action) || action == "relogin_once" && !login || NetCareCatalog.ActionText(action) == null;
            if (!bad) continue;
            d.Actions.Remove(action);
            d.Blocked.Add("已拦下建议：" + (NetCareCatalog.ActionText(action) ?? action));
        }
        NetCareCatalog.Cause cause = NetCareCatalog.Find(d.Cause);
        // "Nothing to change" cannot stand next to a fault.
        if (!NothingToFix.Contains(d.Cause)) d.Actions.Remove("no_change");
        if (cause != null)
        {
            if (d.Actions.Count == 0) d.Actions.AddRange(cause.Actions.Where(a => a != "relogin_once" || login));
            if (Advises(d.Advice, DangerPhrases) || !login && Advises(d.Advice, LoginPhrases))
            {
                d.Advice = cause.Advice;
                d.Blocked.Add("原来的说法包含不安全的操作，已换成标准建议");
            }
        }
        if (d.Actions.Count == 0) d.Actions.Add("recheck_later");
    }

    // A clause with "不要" is a warning, not advice. "如果……就重新登录" still counts here:
    // people act on it, so it is treated as advice.
    internal static bool Advises(string advice, string[] phrases)
    {
        foreach (string clause in Regex.Split(advice ?? "", "[。；！!;\n，,]"))
            if (phrases.Any(p => clause.Contains(p)) && !Refusals.Any(w => clause.Contains(w))) return true;
        return false;
    }
}
