using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

// What the question is about, as far as simple wording can tell.
internal sealed class NetCareIntent
{
    internal bool Past, OtherDevice, Vague, WebPages, Hour;
    internal string Day = "";       // the words that named the day, e.g. 昨晚
    internal DateTime From, To;

    private static readonly Regex
        HourWords = new Regex("(\\d{1,2}|[一二两三四五六七八九十]{1,3})\\s*(?:点|:|：)(?!击|开|了?一下)"),
        PastWords = new Regex("昨晚|昨天|昨夜|前天|前晚|上周|那天|当时|今早|今天(早上|上午|中午|下午)"),
        PastContrast = new Regex("(昨晚|昨天|之前|前天)(都|还|是)*(好好的|好的|能|没事|正常|可以|没问题)"),
        OtherWords = new Regex("(室友|舍友|同学|朋友|对象|他|她)的?(那台)?(电脑|笔记本|手机|平板|网)(?!.{0,6}(没问题|没事|正常|都好|好好的|能|可以|不卡))"),
        Symptoms = new Regex("游戏|视频|网页|网址|网站|浏览器|登录|登不|认证|密码|延迟|ping|掉线|断线|下载|上传|信号|微信|QQ|会议|语音|直播|教务|系统|打不开|转圈|网线|WiFi|wifi|Wi-Fi", RegexOptions.IgnoreCase),
        PageWords = new Regex("网页|网址|网站|浏览器|打不开|上不了");

    internal static NetCareIntent Parse(string text, DateTime now)
    {
        text = text ?? "";
        var intent = new NetCareIntent { OtherDevice = OtherWords.IsMatch(text), WebPages = PageWords.IsMatch(text) };
        intent.Past = PastWords.IsMatch(PastContrast.Replace(text, ""));
        intent.Hour = HourWords.IsMatch(text);
        Match day = PastWords.Match(text);
        if (day.Success) intent.Day = day.Value;
        intent.Vague = text.Trim().Length <= 20 && !Symptoms.IsMatch(text);
        Period(text, now, out intent.From, out intent.To);
        return intent;
    }

    private const string Numerals = "零一二三四五六七八九十";
    private static int Number(string text)
    {
        int value;
        if (Int32.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value)) return value;
        text = text.Replace("两", "二");
        int ten = text.IndexOf('十');
        if (ten < 0) return text.Length == 1 ? Numerals.IndexOf(text[0]) : -1;
        int high = ten == 0 ? 1 : Numerals.IndexOf(text[0]), low = ten == text.Length - 1 ? 0 : Numerals.IndexOf(text[ten + 1]);
        return high < 0 || low < 0 ? -1 : high * 10 + low;
    }

    // "昨晚十一点多" → 22:15–00:15 of last night; without an hour, the whole evening or day.
    internal static void Period(string text, DateTime now, out DateTime from, out DateTime to)
    {
        bool night = Regex.IsMatch(text, "昨晚|昨夜|前晚|晚上|今晚");
        DateTime day = now.Date;
        if (Regex.IsMatch(text, "昨晚|昨天|昨夜")) day = day.AddDays(-1);
        else if (Regex.IsMatch(text, "前天|前晚")) day = day.AddDays(-2);
        Match m = HourWords.Match(text);
        int hour = m.Success ? Number(m.Groups[1].Value) : -1;
        if (hour >= 0 && hour <= 24)
        {
            if (hour < 12 && hour >= 6 && (night || text.Contains("下午"))) hour += 12;
            else if (hour < 6 && text.Contains("下午")) hour += 12;
            else if (hour < 6 && night || hour == 12 && night) hour = hour == 12 ? 24 : hour + 24;
            from = day.AddHours(hour).AddMinutes(-45); to = day.AddHours(hour).AddMinutes(75);
        }
        else if (night) { from = day.AddHours(18); to = day.AddHours(26); }
        else if (text.Contains("中午")) { from = day.AddHours(11); to = day.AddHours(14); }
        else if (Regex.IsMatch(text, "早上|上午|今早")) { from = day.AddHours(6); to = day.AddHours(12); }
        else if (text.Contains("下午")) { from = day.AddHours(12); to = day.AddHours(18); }
        else if (Regex.IsMatch(text, "刚才|刚刚")) { from = now.AddHours(-1); to = now; }
        else if (Regex.IsMatch(text, "上周|那天")) { from = now.AddDays(-7); to = now; }
        else if (day < now.Date) { from = day; to = day.AddDays(1); }
        else { from = now.AddHours(-24); to = now; }
        if (to > now) to = now;
        if (from >= to) from = to.AddHours(-24);
    }
}

// Works with no internet and no AI: the same reading order an experienced helper uses.
internal sealed class NetCareLocal
{
    // One question at most, and never one the person has already answered.
    internal const string AskWhat = "是所有网页和软件都这样，还是只有某个网站或游戏？大概什么时候开始的？",
        AskHour = "大概是几点？当时用的是这台电脑吗？", AskScope = "那段时间没有记录。当时用的是这台电脑吗？是只有游戏卡，还是网页也慢？";
    private static readonly string[] PublicDns = { "223.5.5.5", "223.6.6.6", "114.114.114.114", "114.114.115.115", "119.29.29.29", "180.76.76.76", "8.8.8.8", "8.8.4.4", "1.1.1.1", "1.0.0.1" };
    private readonly INetCareTools tools;
    private readonly CancellationToken token;
    private readonly Action<NetCareStep> onStep;
    private readonly NetCareDiagnosis d = new NetCareDiagnosis();

    private NetCareLocal(INetCareTools tools, CancellationToken token, Action<NetCareStep> onStep) { this.tools = tools; this.token = token; this.onStep = onStep; }

    // known: what the background monitor already knows about the time in question.
    internal static NetCareDiagnosis Diagnose(string question, INetCareTools tools, DateTime now, CancellationToken token, Action<NetCareStep> onStep, NetCareIntent known = null)
    {
        var run = new NetCareLocal(tools, token, onStep);
        run.Decide(question ?? "", now, known);
        NetCareGuard.Apply(run.d);
        return run.d;
    }

    private Dictionary<string, object> Use(string tool, params string[] pairs)
    {
        token.ThrowIfCancellationRequested();
        var step = new NetCareStep { Turn = d.Steps.Count + 1, Tool = tool };
        for (int i = 0; i + 1 < pairs.Length; i += 2) step.Args[pairs[i]] = pairs[i + 1];
        step.Ok = tools.Call(tool, step.Args, token, out step.Result);
        d.Steps.Add(step);
        if (onStep != null) onStep(step);
        return step.Ok ? step.Result : new Dictionary<string, object>();
    }

    private void Conclude(string cause, string confidence, string advice, params string[] evidence)
    {
        NetCareCatalog.Cause known = NetCareCatalog.Find(cause);
        d.Cause = cause; d.Confidence = confidence; d.Advice = advice ?? known.Advice;
        d.Actions = known.Actions.ToList();
        for (int i = 0; i + 1 < evidence.Length; i += 2)
        {
            NetCareStep step = d.Steps.LastOrDefault(s => s.Ok && s.Tool == evidence[i] && s.Result.ContainsKey(evidence[i + 1]));
            if (step == null) continue;
            object value = step.Result[evidence[i + 1]];
            var list = value as System.Collections.IList;
            if (list != null) value = list.Count == 0 ? null : list[0];
            string text = value == null ? "无" : value is bool ? ((bool)value ? "是" : "否") : Convert.ToString(value, CultureInfo.InvariantCulture);
            d.Evidence.Add(new NetCareEvidence { tool = evidence[i], field = evidence[i + 1], value = text });
        }
    }

    // How uneven a series of readings is.
    private sealed class Line
    {
        internal const double SlowMs = 40;
        internal double Highest;
        internal double? Median; internal int Replies, Missing; internal readonly List<double> SpikeTimes = new List<double>();
        internal bool Silent { get { return Replies == 0; } }
        internal bool Lossy { get { return Replies > 0 && Missing * 100 >= (Replies + Missing) * 15; } }
        internal bool Raised { get { return Median > SlowMs; } }   // slow throughout, not only in peaks
        // One small bump in a whole sample is ordinary; it takes several, or one big enough to feel.
        internal bool Uneven { get { return SpikeTimes.Count > 1 || SpikeTimes.Count == 1 && Highest >= 100 || Lossy || Raised; } }
        internal static Line From(Dictionary<string, object> result)
        {
            var line = new Line();
            List<double?> v = NetCareData.Series(result, "rtt_ms");
            double step = NetCareData.Number(result, "interval_seconds") ?? 2;
            line.Replies = v.Count(x => x.HasValue); line.Missing = v.Count - line.Replies;
            line.Median = NetCareData.Median(v.Where(x => x.HasValue).Select(x => x.Value));
            line.Highest = v.Where(x => x.HasValue).Select(x => x.Value).DefaultIfEmpty(0).Max();
            line.SpikeTimes.AddRange(NetCareData.Spikes(v, step));
            return line;
        }
        internal bool Regular { get { return NetCareData.EveryMinute(SpikeTimes); } }
    }

    private const string Portal = "get_portal_status", Adapter = "get_adapter_info", Wifi = "get_wifi_info", Gateway = "ping_gateway",
        Campus = "ping_campus_server", Dns = "get_dns_config", Traffic = "get_traffic", History = "get_history";

    private void Decide(string question, DateTime now, NetCareIntent known)
    {
        NetCareIntent intent = known ?? NetCareIntent.Parse(question, now);
        Dictionary<string, object> portal = Use(Portal), adapter = Use(Adapter);
        bool mayAsk = known == null;
        if (mayAsk && intent.Vague && !intent.Past) { mayAsk = false; Ask(intent, AskWhat, now); }

        string link = NetCareData.Text(adapter, "link"), status = NetCareData.Text(portal, "status"), ip = NetCareData.Text(adapter, "ipv4");
        bool linked = link != "没有连接" && link != "无法读取";
        bool addressed = linked && ip != null && !ip.StartsWith("169.254", StringComparison.Ordinal) && NetCareData.Text(adapter, "gateway") != null;

        // A past problem is answered from the records first; what is measured now may be unrelated.
        Dictionary<string, object> history = null;
        if (intent.Past && !intent.OtherDevice)
        {
            history = PastRecords(intent);
            // The records often answer the question by themselves; ask only when they are empty.
            if (mayAsk && !NetCareData.Flag(history, "has_data") && !(NetCareData.Number(history, "drop_count") > 0))
            {
                DateTime from = intent.From, to = intent.To;
                Ask(intent, intent.Hour ? AskScope : AskHour, now);
                if (intent.From != from || intent.To != to) history = PastRecords(intent);
            }
            if (NetCareData.Number(history, "drop_count") > 0)
            {
                Conclude("past_drop", "high", null, History, "drop_count", History, "drops", History, "four_week_pattern"); return;
            }
            if (NetCareData.Number(history, "slow_period_count") > 0)
            {
                Conclude("past_slow", "medium", null, History, "slow_periods", History, "usual_portal_median_ms"); return;
            }
        }

        if (!linked) { Conclude("no_link", "high", null, Adapter, "link"); return; }
        if (!addressed) { Conclude("no_valid_ip", "high", null, Adapter, "ipv4", Adapter, "gateway"); return; }
        if (status == "不在校园网")
        {
            if (history != null) { NothingRecorded(history); return; }
            Conclude("not_on_campus", "high", null, Portal, "status", Adapter, "ipv4"); return;
        }

        bool wireless = NetCareData.Text(adapter, "type") == "无线";
        Dictionary<string, object> wifi = wireless ? Use(Wifi) : new Dictionary<string, object>();
        Dictionary<string, object> gatewayResult = Use(Gateway), campusResult = Use(Campus), dns = Use(Dns), traffic = Use(Traffic);
        Line g = Line.From(gatewayResult), c = Line.From(campusResult);
        double? page = NetCareData.Number(campusResult, "http_median_ms");
        // The page is given 1.5 seconds; mostly silence from it is worse than slow, not "no data".
        bool pageSilent = c.Silent && NetCareData.Number(campusResult, "http_no_response") >= 2;
        string pageField = pageSilent ? "http_no_response" : "http_median_ms";
        bool campusSlow = pageSilent || c.Median.HasValue && c.Median > Math.Max(Line.SlowMs, (g.Median ?? 10) * 3) || page > NetCareHistory.SlowFloorMs;

        if (intent.OtherDevice)
        {
            Conclude("insufficient_info", "medium", "这里只能检测本机，查不到别的电脑。请在出问题的那台电脑上打开稳连再诊断。", Portal, "status"); return;
        }

        if (NetCareData.Flag(adapter, "vpn_active") && !g.Uneven && (campusSlow || c.Silent && !page.HasValue))
        {
            Conclude("vpn_interference", g.Silent ? "medium" : "high", null, Adapter, "vpn_active", Adapter, "vpn_name", Campus, c.Silent ? pageField : "median_ms"); return;
        }

        string auth = status == "未登录" ? "auth_expired" : status == "密码错误" ? "auth_wrong_password" : status == "要验证码" ? "auth_captcha" :
            status == "要求修改密码" ? "auth_change_password" : status == "拨号失败" ? "auth_dial_failed" : status == "状态不明" ? "auth_unclear" : null;
        if (auth != null) { Conclude(auth, auth == "auth_unclear" ? "medium" : "high", null, Portal, "status", Portal, "detail"); return; }

        if (WrongDns(dns, intent.WebPages)) { Conclude("dns_misconfig", "high", null, Dns, "mode", Dns, "servers"); return; }

        bool uneven = g.Uneven || c.Uneven || campusSlow;
        if (NetCareData.Flag(traffic, "above_usual") && uneven)
        {
            bool up = (NetCareData.Number(traffic, "upload_kib_s") ?? 0) / NetCareData.UploadFloorKib > (NetCareData.Number(traffic, "download_mib_s") ?? 0) / NetCareData.DownloadFloorMib;
            Conclude("local_traffic", "high", null, Traffic, up ? "upload_kib_s" : "download_mib_s", g.Uneven ? Gateway : Campus, "max_ms"); return;
        }

        // Radio problems show on the first hop; when the gateway hides it, the next hop has to do.
        Line first = g.Silent ? c : g;
        string firstTool = g.Silent ? Campus : Gateway;
        if (wireless && first.Uneven)
        {
            double? rssi = NetCareData.Number(wifi, "rssi_dbm"), quality = NetCareData.Number(wifi, "quality_percent");
            bool weak = rssi.HasValue ? rssi < -72 : quality < 45;
            if (!first.Lossy && first.Regular) { Conclude("wifi_scan", "medium", null, firstTool, "spike_pattern", firstTool, "max_ms"); return; }
            if (weak) { Conclude("wifi_weak", g.Silent ? "medium" : "high", null, Wifi, rssi.HasValue ? "rssi_dbm" : "quality_percent", firstTool, "max_ms"); return; }
            double step = NetCareData.Number(gatewayResult, "interval_seconds") ?? 2;
            List<double?> roams = NetCareData.Series(wifi, "roam_at_seconds");
            if (first.SpikeTimes.Any(t => roams.Any(r => r.HasValue && Math.Abs(t - r.Value) <= step * 1.5)))
            { Conclude("wifi_roaming", "high", null, Wifi, "roam_at_seconds", firstTool, "max_ms"); return; }
        }
        // Neither the gateway nor the server answers ping: a slow page on a weak signal is still most likely the radio.
        double? strength = NetCareData.Number(wifi, "rssi_dbm");
        if (wireless && g.Silent && c.Silent && campusSlow && strength < -72)
        { Conclude("wifi_weak", "medium", null, Wifi, "rssi_dbm", Campus, pageField); return; }
        if (g.Uneven) { Conclude("gateway_link", "high", null, Gateway, g.SpikeTimes.Count > 0 ? "max_ms" : "no_response", Gateway, "median_ms"); return; }
        if (g.Silent && (c.Uneven || campusSlow))
        { Conclude("path_unclear", "medium", null, Gateway, "no_response", Campus, c.Silent ? pageField : "max_ms"); return; }
        if (c.Uneven || campusSlow) { Conclude("campus_line", "high", null, Campus, "max_ms", Gateway, "max_ms"); return; }
        if (history != null) { NothingRecorded(history); return; }
        if (c.Silent && !page.HasValue && status != "在线") { Conclude("insufficient_info", "low", null, Campus, "no_response"); return; }
        Conclude("no_fault", g.Silent ? "medium" : "high", null, Portal, "status", c.Silent ? Campus : g.Silent ? Campus : Gateway, c.Silent ? "http_median_ms" : "max_ms",
            Traffic, "download_mib_s");
    }

    private Dictionary<string, object> PastRecords(NetCareIntent intent)
    {
        return Use(History, "from", intent.From.ToString("yyyy-MM-dd HH:mm"), "to", intent.To.ToString("yyyy-MM-dd HH:mm"));
    }

    private void Ask(NetCareIntent intent, string question, DateTime now)
    {
        string answer = NetCareData.Text(Use("ask_user", "question", question), "answer") ?? "";
        NetCareIntent more = NetCareIntent.Parse(answer, now);
        intent.OtherDevice |= more.OtherDevice; intent.WebPages |= more.WebPages;
        // "十一点左右" on its own still means the evening that was asked about.
        if (more.Past) { intent.Past = true; intent.From = more.From; intent.To = more.To; intent.Hour = more.Hour; }
        else if (intent.Past && more.Hour) { NetCareIntent.Period(intent.Day + answer, now, out intent.From, out intent.To); intent.Hour = true; }
    }

    private void NothingRecorded(Dictionary<string, object> history)
    {
        double checks = NetCareData.Number(history, "checks") ?? 0;
        if (checks > 0)
            Conclude("insufficient_info", "medium", "那段时间稳连检查了 " + checks.ToString("0") + " 次，没有发现掉线或明显变慢。几秒钟的短暂卡顿可能漏掉，也可能是游戏或网站服务器那边的问题。下次卡的时候打开游戏模式记录。",
                History, "checks", History, "portal_max_ms");
        else Conclude("insufficient_info", "medium", "那段时间没有校园网记录，不能用现在的数据替当时下结论。打开「自动保持在线」后会一直记录，下次就能查。", History, "has_data");
    }

    private static bool WrongDns(Dictionary<string, object> dns, bool webPages)
    {
        if (NetCareData.Text(dns, "mode") != "手动") return false;
        string[] used = Texts(dns, "servers"), given = Texts(dns, "dhcp_servers");
        if (used.Length == 0) return true;   // set by hand, then left empty
        if (used.Any(given.Contains)) return false;
        // Well-known public servers normally work, so they are only suspected when pages do not open.
        return webPages || !used.All(PublicDns.Contains);
    }
    private static string[] Texts(Dictionary<string, object> map, string key)
    {
        var list = NetCareData.Get(map, key) as System.Collections.IEnumerable;
        return list == null ? new string[0] : list.Cast<object>().Where(x => x != null).Select(x => x.ToString()).ToArray();
    }
}

// Plain wording for what was checked and what a piece of evidence means.
internal static class NetCareText
{
    internal static string Tool(string tool)
    {
        switch (tool)
        {
            case "get_portal_status": return "检查校园网登录状态";
            case "get_adapter_info": return "检查网卡和加速器";
            case "get_wifi_info": return "检查无线信号";
            case "ping_gateway": return "测试到宿舍网络的延迟";
            case "ping_campus_server": return "测试到学校服务器的延迟";
            case "get_dns_config": return "检查 DNS 设置";
            case "get_traffic": return "检查本机上传下载";
            case "get_history": return "翻看过去的网络记录";
            case "ask_user": return "向你确认一个问题";
            default: return tool;
        }
    }

    private static readonly string[,] Labels =
    {
        { "get_portal_status.status", "校园网登录状态：", "" }, { "get_portal_status.detail", "", "" }, { "get_portal_status.on_campus", "在校园网内：", "" },
        { "get_adapter_info.link", "网卡：", "" }, { "get_adapter_info.type", "连接方式：", "" }, { "get_adapter_info.ipv4", "IP 地址：", "" }, { "get_adapter_info.gateway", "网关：", "" },
        { "get_adapter_info.vpn_active", "加速器或 VPN 接管了网络：", "" }, { "get_adapter_info.vpn_name", "正在使用：", "" },
        { "get_wifi_info.rssi_dbm", "无线信号：", " dBm（低于 -72 算弱）" }, { "get_wifi_info.quality_percent", "无线质量：", "%" }, { "get_wifi_info.roam_at_seconds", "检测到切换热点，在第 ", " 秒" }, { "get_wifi_info.band", "无线频段：", "" },
        { "ping_gateway.max_ms", "到宿舍网络最慢一次：", " ms" }, { "ping_gateway.median_ms", "到宿舍网络通常：", " ms" }, { "ping_gateway.avg_ms", "到宿舍网络平均：", " ms" }, { "ping_gateway.no_response", "宿舍网关没回应：", " 次" },
        { "ping_gateway.spike_count", "到宿舍网络突然变慢：", " 次" }, { "ping_gateway.spike_pattern", "到宿舍网络的波动：", "" }, { "ping_campus_server.spike_count", "到学校服务器突然变慢：", " 次" }, { "ping_campus_server.spike_pattern", "到学校服务器的波动：", "" },
        { "ping_campus_server.max_ms", "到学校服务器最慢一次：", " ms" }, { "ping_campus_server.median_ms", "到学校服务器通常：", " ms" }, { "ping_campus_server.avg_ms", "到学校服务器平均：", " ms" },
        { "ping_campus_server.no_response", "学校服务器没回应：", " 次" }, { "ping_campus_server.http_median_ms", "学校认证页响应：", " ms" }, { "ping_campus_server.http_no_response", "学校认证页超时：", " 次（共试 3 次）" },
        { "get_dns_config.mode", "DNS 获取方式：", "" }, { "get_dns_config.servers", "正在用的 DNS：", "" },
        { "get_traffic.download_mib_s", "本机正在下载：", " MB/s" }, { "get_traffic.upload_kib_s", "本机正在上传：", " KB/s" }, { "get_traffic.above_usual", "流量明显偏高：", "" },
        { "get_history.drop_count", "那段时间掉线：", " 次" }, { "get_history.drops", "掉线记录：", "" }, { "get_history.four_week_pattern", "", "" },
        { "get_history.slow_periods", "变慢时段：", "" }, { "get_history.slow_period_count", "变慢的时段：", " 个" }, { "get_history.usual_portal_median_ms", "平时认证页响应：", " ms" }, { "get_history.checks", "那段时间检查过：", " 次" },
        { "get_history.portal_max_ms", "那段时间认证页最慢：", " ms" }, { "get_history.portal_median_ms", "那段时间认证页通常：", " ms" }, { "get_history.has_data", "那段时间有校园网记录：", "" },
    };

    internal static string Evidence(NetCareEvidence e)
    {
        string key = e.tool + "." + e.field, value = e.value ?? "";
        string shown = value == "true" ? "是" : value == "false" ? "否" : value == "null" ? "无" : value;
        for (int i = 0; i < Labels.GetLength(0); i++)
        {
            if (Labels[i, 0] != key) continue;
            string unit = Labels[i, 2].Trim();
            bool bare = Regex.IsMatch(shown, @"^-?\d+(\.\d+)?$");
            return Labels[i, 1] + shown + (bare || unit.Length == 0 ? Labels[i, 2] : "");
        }
        return Tool(e.tool) + "：" + shown;
    }
}
