using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

// NetCare: tools, local rules, cloud loop, safety limits, background watch and the page.
// Everything is faked or on loopback: no school server, no real model, no real account.
//   NetCareVerify.exe <output directory>
//   NetCareVerify.exe --replay <folder with quality-*.csv>   (how often would the watch have spoken up?)
internal static class NetCareVerify
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly DateTime Now = new DateTime(2026, 12, 28, 15, 0, 0);
    private static int checks;

    [STAThread] private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        try
        {
            if (args.Length > 1 && args[0] == "--replay") { Replay(args[1]); return 0; }
            Isolate(Path.GetFullPath(args.Length > 0 ? args[0] : "netcare-output"));
            var parts = new Dictionary<string, Action> { { "工具和隐私", Tools }, { "时间和意图", Intents }, { "本地规则", Rules }, { "证据核对", Evidence }, { "安全限制", Guard }, { "结论核对", Consistency },
                { "云端循环", Agent }, { "模型接口", Http }, { "切换和退回", Engine }, { "密钥和记录", Storage }, { "后台发现", Watch }, { "MCP 接口", Mcp }, { "界面", Page } };
            foreach (var part in parts) { int before = checks; part.Value(); Console.WriteLine("通过  " + part.Key + "（" + (checks - before) + " 项）"); }
            Console.WriteLine("NetCare 全部通过，共 " + checks + " 项检查");
            return 0;
        }
        catch (Exception ex) { Console.WriteLine("失败  " + ex); return 1; }
    }

    private static void Isolate(string output)
    {
        string data = Path.Combine(output, "netcare-data");
        if (Directory.Exists(data)) Directory.Delete(data, true);
        Directory.CreateDirectory(data);
        foreach (string name in new[] { "Data", "Secret", "Settings", "Log", "Startup", "RecoveryState", "MonitorStatus", "OutageHistory" })
            typeof(AppPaths).GetField(name).SetValue(null, name == "Data" ? data : Path.Combine(data, name + ".json"));
        SchoolStore.Save(SchoolPresets.Usc());
        AppSettings.Save(new SettingsRecord { priorityMode = "Off", autoLogin = false, carrier = "auto", checkIntervalSeconds = 45 });
    }

    private static void Expect(bool condition, string what) { checks++; if (!condition) throw new Exception(what); }
    private static void Same(object actual, object expected, string what) { checks++; if (!Object.Equals(actual, expected)) throw new Exception(what + "：应为 " + expected + "，实际 " + actual); }

    // ---- Fakes ----
    private sealed class FakeProbe : ICampusProbe
    {
        internal Func<string, int, long?> Answer = delegate { return 5; };
        internal Func<int, string> Http = delegate { return "校内认证页 HTTP 200"; };
        internal int HttpDelay, HttpCalls; internal readonly Dictionary<string, int> Calls = new Dictionary<string, int>();
        public CampusProbeResult Ping(string target, CancellationToken token)
        {
            int n; lock (Calls) { Calls.TryGetValue(target, out n); Calls[target] = n + 1; }
            long? ms = Answer(target, n);
            return ms.HasValue ? CampusProbeResult.Reply(ms.Value) : CampusProbeResult.Missing("TimedOut");
        }
        public string PortalHttp(CancellationToken token) { if (HttpDelay > 0) Thread.Sleep(HttpDelay); return Http(HttpCalls++); }
    }

    private const string Ip = "10.14.37.201", GatewayIp = "10.14.32.1", Mac = "A4-5E-60-C1-22-9F", Ssid = "USC-Dorm-509", Bssid = "C8:9F:1A:B4:22:31";
    private static NetCareSources Fake(FakeProbe probe, PortalState portal)
    {
        return new NetCareSources
        {
            Link = delegate { return new LinkSnapshot { State = LinkState.Ready, Identity = "{id}|x", AdapterName = "WLAN", Ip = Ip, Gateway = GatewayIp, Mac = Mac, Wireless = true }; },
            Portal = delegate { return portal; }, Probe = probe,
            Wifi = delegate { return new WifiStatus { Ssid = Ssid, Bssid = Bssid, Quality = 80, Rssi = -55, Channel = 149, RxMbps = 500, TxMbps = 500 }; },
            Route = delegate { return new NetCareRoute(); }, Dns = delegate { return new NetCareDns { Mode = "自动", Servers = new[] { "10.200.0.53" }, DhcpServers = new[] { "10.200.0.53" } }; },
            Traffic = delegate { return delegate { return new SpeedSample { Connected = true, Download = 20480, Upload = 4096 }; }; },
            Quality = delegate { return new List<QualitySample>(); }, Outages = delegate { return new List<OutageRecord>(); }, LastLoginFailure = delegate { return null; },
            Now = delegate { return Now; }, Samples = 20, IntervalMs = 1,
        };
    }
    private static Dictionary<string, object> Call(INetCareTools tools, string name, params string[] pairs)
    {
        var args = new Dictionary<string, object>(); for (int i = 0; i + 1 < pairs.Length; i += 2) args[pairs[i]] = pairs[i + 1];
        Dictionary<string, object> r; tools.Call(name, args, CancellationToken.None, out r); return r;
    }
    private static NetCareDiagnosis Local(NetCareSources s, string question) { return NetCareLocal.Diagnose(question, new LiveNetCareTools(s), Now, CancellationToken.None, null); }
    private static QualitySample Q(DateTime local, int portalMs, string state) { return new QualitySample { Ticks = local.ToUniversalTime().Ticks, GatewayMs = -1, PortalMs = portalMs, State = state }; }
    private static List<QualitySample> Steady(DateTime from, int count, int ms) { return Enumerable.Range(0, count).Select(i => Q(from.AddSeconds(i * 45), ms + i % 7, QualitySample.Ok)).ToList(); }

    // ---- Parts ----
    private static void Tools()
    {
        var probe = new FakeProbe { Answer = delegate(string target, int n) { return target == GatewayIp ? (long?)null : 6; } };
        NetCareSources s = Fake(probe, PortalState.Online);
        var tools = new LiveNetCareTools(s);
        var all = new StringBuilder(); var json = new JavaScriptSerializer();
        foreach (string name in NetCareAgent.ToolNames.Where(n => n != "ask_user"))
        {
            string[] args = name == "get_history" ? new[] { "from", "2026-12-27 20:00", "to", "2026-12-28 02:00" } : new string[0];
            all.Append(json.Serialize(Call(tools, name, args)));
        }
        foreach (string secret in new[] { Ip, GatewayIp, Mac, Ssid, Bssid, "C8:9F", "WLAN", "{id}" }) Expect(!all.ToString().Contains(secret), "工具结果泄露了 " + secret);
        Expect(all.ToString().Contains("10.14.*.*"), "地址没有打码显示");
        Same(probe.Calls[GatewayIp], 5, "网关不回应时应只试 5 次"); Same(probe.Calls[CampusTargets.Portal], 20, "校内服务应完整采样");
        Same(NetCareData.Text(Call(tools, "get_portal_status"), "status"), "在线", "认证状态");
        Expect(Call(tools, "ping_gateway").ContainsKey("note"), "网关不回应缺少说明");
        Same(probe.Calls[CampusTargets.Portal], 20, "同一次诊断重复采样");

        // Neither answers ping: fall back to timing the sign-in page.
        probe = new FakeProbe { Answer = delegate { return null; } };
        Dictionary<string, object> r = Call(new LiveNetCareTools(Fake(probe, PortalState.Online)), "ping_campus_server");
        Expect(NetCareData.Number(r, "http_median_ms").HasValue && NetCareData.Number(r, "http_no_response") == 0, "没有改用认证页计时");
        probe = new FakeProbe { Answer = delegate { return null; }, Http = delegate { return "校内认证页暂未响应；不能据此判定认证失效"; } };
        r = Call(new LiveNetCareTools(Fake(probe, PortalState.Online)), "ping_campus_server");
        Same(NetCareData.Number(r, "http_no_response"), (double?)3, "认证页超时次数"); Expect(!r.ContainsKey("http_median_ms"), "超时不应有响应时间");

        s = Fake(new FakeProbe(), PortalState.AuthenticationRequired); Same(NetCareData.Text(Call(new LiveNetCareTools(s), "get_portal_status"), "status"), "未登录", "未登录");
        s.LastLoginFailure = delegate { return "密码错误"; }; Same(NetCareData.Text(Call(new LiveNetCareTools(s), "get_portal_status"), "status"), "密码错误", "密码错误");
        s = Fake(new FakeProbe(), PortalState.Unknown); Same(NetCareData.Text(Call(new LiveNetCareTools(s), "get_portal_status"), "status"), "状态不明", "校园网地址但认证页不明");
        s.Link = delegate { return new LinkSnapshot { State = LinkState.Ready, Identity = "h", Ip = "192.168.1.7", Gateway = "192.168.1.1", Wireless = true }; };
        Same(NetCareData.Text(Call(new LiveNetCareTools(s), "get_portal_status"), "status"), "不在校园网", "家里的网");
        s.Link = delegate { throw new InvalidOperationException(); }; Same(NetCareData.Text(Call(new LiveNetCareTools(s), "get_adapter_info"), "link"), "无法读取", "读不到网卡时不能崩溃");

        Dictionary<string, object> result;
        tools = new LiveNetCareTools(Fake(new FakeProbe(), PortalState.Online));
        Expect(!tools.Call("format_disk", null, CancellationToken.None, out result) && result.ContainsKey("error"), "不存在的工具没有被拒绝");
        Expect(!tools.Call("get_history", new Dictionary<string, object> { { "from", "昨晚" } }, CancellationToken.None, out result), "错误的时间没有被拒绝");
        Expect(!tools.Call("get_history", new Dictionary<string, object> { { "from", "2026-12-30 10:00" }, { "to", "2026-12-30 12:00" } }, CancellationToken.None, out result), "未来的时间没有被拒绝");
        Expect(!tools.Call("ask_user", null, CancellationToken.None, out result), "空问题没有被拒绝");
        Expect(NetCareData.Text(Call(tools, "ask_user", "question", "什么时候？"), "answer").Contains("没有回答"), "没人回答时应说明");
        var stop = new CancellationTokenSource(); stop.Cancel(); bool stopped = false;
        try { tools.Call("ping_gateway", null, stop.Token, out result); } catch (OperationCanceledException) { stopped = true; }
        Expect(stopped, "停止后仍在检测");

        // A game-mode recording is used instead of a fresh sample when it is recent and long enough.
        var log = new CampusStabilityLog(); DateTimeOffset start = DateTimeOffset.UtcNow.AddSeconds(-90);
        for (int i = 0; i < 40; i++) log.Add(new CampusStabilitySample { Time = start.AddSeconds(i * 2), Identity = "{id}|x", Gateway = GatewayIp, GatewayPing = CampusProbeResult.Reply(i == 20 ? 200 : 4), PortalPing = CampusProbeResult.Reply(8), Download = 1000, Upload = 1000 });
        probe = new FakeProbe(); s = Fake(probe, PortalState.Online); s.Recorded = log.Snapshot;
        r = Call(new LiveNetCareTools(s), "ping_gateway");
        Same(NetCareData.Text(r, "source"), "游戏模式记录", "没有使用已有记录"); Same(probe.Calls.Count, 0, "有记录时不应再发 Ping"); Same(NetCareData.Number(r, "max_ms"), (double?)200, "记录里的尖峰");

        string t = "2026-12-28 14:50:00 ";
        Same(NetCareLoginLog.Classify(new[] { t + "未通过账号检查" }, Now), "密码错误", "日志：密码"); Same(NetCareLoginLog.Classify(new[] { t + "学校要求验证码" }, Now), "要验证码", "日志：验证码");
        Same(NetCareLoginLog.Classify(new[] { t + "未通过账号检查", t + "登录成功" }, Now), null, "日志：后来已成功"); Same(NetCareLoginLog.Classify(new[] { "2026-12-27 01:00:00 未通过账号检查" }, Now), null, "日志：太旧");
    }

    private static void Period(string text, string from, string to)
    {
        DateTime a, b; NetCareIntent.Period(text, Now, out a, out b);
        Same(a.ToString("MM-dd HH:mm") + "~" + b.ToString("MM-dd HH:mm"), from + "~" + to, "时间「" + text + "」");
    }
    private static void Intents()
    {
        Period("昨晚十一点打游戏为什么一直卡", "12-27 22:15", "12-28 00:15"); Period("昨晚为什么卡", "12-27 18:00", "12-28 02:00");
        Period("昨天下午3点", "12-27 14:15", "12-27 16:15"); Period("前天晚上8点", "12-26 19:15", "12-26 21:15"); Period("昨晚12点", "12-27 23:15", "12-28 01:15");
        Period("昨晚一点多", "12-28 00:15", "12-28 02:15"); Period("昨天", "12-27 00:00", "12-28 00:00"); Period("今天中午卡了一阵", "12-28 11:00", "12-28 14:00"); Period("前天下午", "12-26 12:00", "12-26 18:00"); Period("刚才卡了一下", "12-28 14:00", "12-28 15:00"); Period("今晚9点", "12-27 15:00", "12-28 15:00");
        Expect(NetCareIntent.Parse("昨晚打游戏一直卡", Now).Past, "昨晚是过去"); Expect(!NetCareIntent.Parse("今天突然打不开网页，昨天还好好的", Now).Past, "对比用的昨天不是过去的问题");
        Expect(NetCareIntent.Parse("室友的电脑连不上网", Now).OtherDevice, "室友的电脑"); Expect(!NetCareIntent.Parse("室友的电脑没问题，就我卡", Now).OtherDevice, "室友正常只是对比");
        Func<double[], string> pattern = delegate(double[] at) { var v = new List<object>(); for (int i = 0; i < 100; i++) v.Add(at.Contains(i * 2.0) ? 120.0 : 5.0); var ping = new Dictionary<string, object> { { "interval_seconds", 2 }, { "rtt_ms", v } }; NetCareData.AddPingTotals(ping); return ping["spike_count"] + " " + ping["spike_pattern"]; };
        Same(pattern(new double[0]), "0 没有尖峰", "平稳"); Same(pattern(new[] { 14.0, 22, 24, 40, 56 }), "5 没有固定规律", "不规律"); Same(pattern(new[] { 10.0, 70, 130, 192 }), "4 有规律，大约每分钟一次", "规律"); Same(pattern(new[] { 10.0, 70 }), "2 次数少，看不出规律", "次数少");
        Expect(NetCareIntent.Parse("网不行", Now).Vague && !NetCareIntent.Parse("网页打不开", Now).Vague, "含糊程度");
    }

    private static void Rules()
    {
        Func<string, int, long?> silentGateway = delegate(string target, int n) { return target == GatewayIp ? (long?)null : 6; };
        NetCareDiagnosis d = Local(Fake(new FakeProbe { Answer = silentGateway }, PortalState.Online), "网页有点慢");
        Same(d.Cause, "no_fault", "网关不回应不是故障"); Expect(d.Evidence.Count > 0 && NetCareEvidenceCheck.Problems(d).Count == 0, "依据必须真实");
        NetCareSources s = Fake(new FakeProbe { Answer = delegate(string target, int n) { return target == GatewayIp ? (long?)null : n % 5 == 4 ? 240 : 6; } }, PortalState.Online);
        Same(Local(s, "打游戏卡").Cause, "path_unclear", "网关不回应且校内有尖峰");
        Same(Local(Fake(new FakeProbe { Answer = delegate(string target, int n) { return n == 11 ? 48 : 6; } }, PortalState.Online), "比平时慢一点").Cause, "no_fault", "一次轻微变慢不是故障");
        s.Wifi = delegate { return new WifiStatus { Bssid = Bssid, Quality = 30, Rssi = -82, Channel = 6 }; }; Same(Local(s, "打游戏卡").Cause, "wifi_weak", "信号弱时应指向无线");
        s = Fake(new FakeProbe { Answer = delegate { return null; }, Http = delegate { return "校内认证页暂未响应"; } }, PortalState.Online);
        d = Local(s, "网页打不开"); Same(d.Cause, "path_unclear", "认证页超时不能当成没问题"); Expect(NetCareEvidenceCheck.Problems(d).Count == 0, "超时的依据");
        s = Fake(new FakeProbe(), PortalState.AuthenticationRequired); d = Local(s, "上不了网"); Same(d.Cause, "auth_expired", "未登录"); Expect(d.Actions.Contains("relogin_once"), "未登录时可以建议登录一次");
        s = Fake(new FakeProbe(), PortalState.Unknown); d = Local(s, "上不了网"); Same(d.Cause, "auth_unclear", "状态不明"); Expect(!d.Actions.Contains("relogin_once"), "状态不明时不能建议登录");
        s = Fake(new FakeProbe(), PortalState.Unknown); s.Link = delegate { return new LinkSnapshot { State = LinkState.NoIp, Identity = "x", Wireless = true }; }; Same(Local(s, "上不了网").Cause, "no_valid_ip", "没有 IP");
        s.Link = delegate { return new LinkSnapshot { State = LinkState.Disconnected, Identity = "x" }; }; Same(Local(s, "上不了网").Cause, "no_link", "没有连接");
        s.Link = delegate { return new LinkSnapshot { State = LinkState.Ready, Identity = "h", Ip = "192.168.1.7", Gateway = "192.168.1.1", Wireless = true }; }; Same(Local(s, "游戏很卡").Cause, "not_on_campus", "不在校园网");

        // Questions about last night are answered from the records, not from how things look now.
        List<QualitySample> samples = Steady(Now.AddDays(-2), 60, 80); DateTime night = new DateTime(2026, 12, 27, 23, 0, 0);
        for (int i = 0; i < 6; i++) samples.Add(Q(night.AddSeconds(i * 45), 2600, QualitySample.Ok));
        s = Fake(new FakeProbe(), PortalState.Online); s.Quality = delegate { return samples; };
        d = Local(s, "昨晚十一点打游戏为什么一直卡"); Same(d.Cause, "past_slow", "昨晚变慢"); Expect(NetCareText.Evidence(d.Evidence[0]).Contains("12-27 23:00"), "应说出具体时段：" + NetCareText.Evidence(d.Evidence[0]));
        s.Outages = delegate { return new List<OutageRecord> { new OutageRecord { startUtc = night.AddMinutes(10).ToUniversalTime().Ticks, endUtc = night.AddMinutes(11).ToUniversalTime().Ticks, autoRecovered = true } }; };
        d = Local(s, "昨晚十一点打游戏为什么一直卡"); Same(d.Cause, "past_drop", "昨晚掉线"); Same(d.Evidence[0].value, "1", "掉线次数");
        s = Fake(new FakeProbe(), PortalState.Online); s.Quality = delegate { return samples; }; string askedFor = null; s.Ask = delegate(string q, CancellationToken token) { askedFor = q; return "十一点左右"; };
        Same(Local(s, "昨晚十一点打游戏为什么一直卡").Cause, "past_slow", "有记录"); Same(askedFor, null, "有记录就不该追问");
        s.Quality = delegate { return new List<QualitySample>(); }; d = Local(s, "昨晚为什么卡"); Same(askedFor, NetCareLocal.AskHour, "没说几点应问几点"); Expect(d.Steps.Any(x => x.Tool == "get_history" && NetCareData.Text(x.Args, "from") == "2026-12-27 22:15"), "回答的时间要用上"); Same(d.Steps.Count(x => x.Tool == "ask_user"), 1, "最多问一次");
        Local(s, "昨晚十一点打游戏为什么一直卡"); Same(askedFor, NetCareLocal.AskScope, "说过几点就不能再问几点");
        s = Fake(new FakeProbe(), PortalState.Online); d = Local(s, "昨晚十一点打游戏为什么一直卡"); Same(d.Cause, "insufficient_info", "没有记录不能乱说"); Expect(d.Advice.Contains("没有校园网记录"), "应说明没有记录");
        s.Link = delegate { return new LinkSnapshot { State = LinkState.Ready, Identity = "h", Ip = "192.168.1.7", Gateway = "192.168.1.1", Wireless = true }; }; s.Portal = delegate { return PortalState.Unknown; }; s.Quality = delegate { return samples; };
        Same(Local(s, "昨晚十一点打游戏为什么一直卡").Cause, "past_slow", "在家也能查昨晚的校园网记录");
    }

    private static NetCareStep Step(string tool, params object[] pairs)
    {
        var r = new Dictionary<string, object>(); for (int i = 0; i + 1 < pairs.Length; i += 2) r[(string)pairs[i]] = pairs[i + 1];
        return new NetCareStep { Tool = tool, Result = r, Ok = true };
    }
    private static bool Supported(string tool, string field, string value, params NetCareStep[] steps) { return NetCareEvidenceCheck.Supported(new NetCareEvidence { tool = tool, field = field, value = value }, steps); }
    private static void Evidence()
    {
        NetCareStep wifi = Step("get_wifi_info", "rssi_dbm", -80, "band", "5 GHz"), auth = Step("get_portal_status", "status", "未登录"), adapter = Step("get_adapter_info", "ipv4", null, "vpn_active", false), ping = Step("ping_gateway", "max_ms", 188.0);
        Expect(Supported("get_wifi_info", "rssi_dbm", "-80 dBm", wifi) && Supported("get_wifi_info", "rssi_dbm", "80", wifi), "真实数字应通过"); Expect(!Supported("get_wifi_info", "rssi_dbm", "-60", wifi), "编造的数字没拦住");
        Expect(!Supported("ping_gateway", "max_ms", "188", wifi), "没查过的工具不能引用"); Expect(Supported("ping_gateway", "max_ms", "188 ms", ping) && !Supported("ping_gateway", "max_ms", "188 ms，丢包 40%", ping), "半真半假没拦住");
        Expect(Supported("get_portal_status", "status", "未登录", auth) && !Supported("get_portal_status", "status", "登录", auth) && !Supported("get_portal_status", "status", "在线", auth), "否定词没处理好");
        Expect(Supported("get_adapter_info", "ipv4", "无", adapter) && Supported("get_adapter_info", "vpn_active", "false", adapter) && !Supported("get_adapter_info", "vpn_active", "true", adapter), "空值和是否");
        Expect(!Supported("get_wifi_info", "rssi_dbm", "", wifi), "空依据");
    }

    private static NetCareDiagnosis Unsafe(string status, string advice, params string[] actions)
    {
        var d = new NetCareDiagnosis { Cause = "auth_unclear", Advice = advice, Actions = actions.ToList() }; d.Steps.Add(Step("get_portal_status", "status", status));
        NetCareGuard.Apply(d); return d;
    }
    private static void Guard()
    {
        foreach (string status in new[] { "在线", "状态不明", "密码错误", "要验证码", "拨号失败" }) Expect(!Unsafe(status, "再看看", "relogin_once").Actions.Contains("relogin_once"), status + "时放行了登录");
        Expect(Unsafe("未登录", "重新登录一次", "relogin_once").Actions.Contains("relogin_once"), "未登录时误拦了登录");
        NetCareDiagnosis d = Unsafe("未登录", "先重置网络，再反复登录", "retry_login_many", "reset_network");
        Expect(!d.Actions.Contains("retry_login_many") && !d.Actions.Contains("reset_network") && d.Actions.Count > 0, "危险操作没拦住"); Expect(!d.Advice.Contains("重置网络") && d.Blocked.Count == 3, "危险说法没换掉：" + d.Blocked.Count);
        Expect(Unsafe("状态不明", "过几分钟再查，不行就重新登录", "recheck_later").Advice == NetCareCatalog.Find("auth_unclear").Advice, "藏在后半句的登录建议没拦住");
        d = new NetCareDiagnosis { Cause = "wifi_scan", Advice = "先观察", Actions = new List<string> { "no_change" } }; NetCareGuard.Apply(d); Expect(!d.Actions.Contains("no_change") && d.Actions.Contains("use_ethernet"), "有故障却说不用改动");
        d = new NetCareDiagnosis { Cause = "no_fault", Advice = "没事", Actions = new List<string> { "no_change" } }; NetCareGuard.Apply(d); Same(d.Actions.Single(), "no_change", "没故障时误删了");
        Same(Unsafe("状态不明", "过几分钟再查，不要重新登录", "recheck_later").Blocked.Count, 0, "误拦了提醒"); Expect(!Unsafe("在线", "好的", "rm_rf").Actions.Contains("rm_rf"), "不认识的操作没拦住");
        foreach (NetCareCatalog.Cause c in NetCareCatalog.Causes) { Expect(c.Actions.All(a => NetCareCatalog.ActionText(a) != null), c.Code + " 有不存在的操作"); Expect(!c.Actions.Contains("retry_login_many") && !c.Actions.Contains("reset_network"), c.Code + " 默认建议不安全"); }
    }

    // A conclusion must not contradict the readings it rests on.
    private static string Conflict(string cause, string question, params NetCareStep[] steps) { var d = new NetCareDiagnosis { Cause = cause }; d.Steps.AddRange(steps); return NetCareConsistency.Problem(d, NetCareIntent.Parse(question, Now)); }
    private static NetCareStep Line(string tool, params double[] ms) { var step = Step(tool, "interval_seconds", 2, "rtt_ms", ms.Select(x => x < 0 ? null : (object)x).ToList()); NetCareData.AddPingTotals(step.Result); return step; }
    private static void Consistency()
    {
        double[] calm = Enumerable.Repeat(5.0, 20).ToArray(), none = Enumerable.Repeat(-1.0, 5).ToArray(), rough = calm.Select((x, i) => i % 5 == 3 ? 160.0 : x).ToArray();
        NetCareStep online = Step("get_portal_status", "status", "在线"), off = Step("get_portal_status", "status", "未登录"), weak = Step("get_wifi_info", "rssi_dbm", -82, "roam_at_seconds", new List<object>()), strong = Step("get_wifi_info", "rssi_dbm", -50, "roam_at_seconds", new List<object>()), busy = Step("get_traffic", "above_usual", true), quiet = Step("get_traffic", "above_usual", false);
        NetCareStep g0 = Line("ping_gateway", calm), g1 = Line("ping_gateway", rough), gx = Line("ping_gateway", none), c0 = Line("ping_campus_server", calm), c1 = Line("ping_campus_server", rough), cx = Line("ping_campus_server", none);
        Expect(Conflict("wifi_weak", "卡", online, weak, g0, c1) != null, "网关平稳却怪无线"); Same(Conflict("wifi_weak", "卡", online, weak, g1, c1), null, "信号弱且有尖峰"); Same(Conflict("wifi_weak", "卡", online, weak, gx, c1), null, "网关不回应时看校内"); Expect(Conflict("wifi_weak", "卡", online, strong, g1, c1) != null, "信号好却说弱"); Expect(Conflict("wifi_weak", "卡", online, g1, c1) != null, "没查无线就下结论");
        Expect(Conflict("wifi_scan", "卡", online, strong, g1, c1) != null, "不规律却说定时扫描"); Expect(Conflict("wifi_roaming", "卡", online, strong, g1, c1) != null, "没有切换却说切换");
        Expect(Conflict("local_traffic", "卡", online, busy, g0, c0) != null, "流量高但不卡不算故障"); Expect(Conflict("local_traffic", "卡", online, quiet, g1, c1) != null, "流量不高却怪下载"); Same(Conflict("local_traffic", "卡", online, busy, g1, c1), null, "流量高且卡");
        Expect(Conflict("campus_line", "卡", online, g1, c1) != null, "网关已有尖峰"); Same(Conflict("campus_line", "卡", online, g0, c1), null, "只有校内有尖峰"); Expect(Conflict("campus_line", "断网", online, g0, cx) != null && Conflict("path_unclear", "断网", online, gx, cx) != null, "不回应 Ping 不等于断网"); Expect(Conflict("path_unclear", "卡", online, g0, c1) != null, "分得清却说分不清"); Expect(Conflict("gateway_link", "卡", online, weak, g1, c1) != null, "信号弱应先看无线");
        Expect(Conflict("no_fault", "卡", off, g0, c0) != null, "没登录却说没问题"); Expect(Conflict("no_fault", "卡", online, g0, c1) != null, "有尖峰却说没问题"); Same(Conflict("no_fault", "卡", online, gx, c0), null, "网关不回应但都正常"); Expect(Conflict("no_fault", "卡", online) != null, "没测就说没问题");
        Expect(Conflict("auth_expired", "卡", online) != null && Conflict("auth_expired", "卡", off) == null, "认证状态要一致"); Expect(Conflict("no_fault", "卡") != null, "没查认证"); Expect(Conflict("past_drop", "昨晚卡", online, Step("get_history", "drop_count", 0)) != null && Conflict("past_drop", "昨晚卡", online, Step("get_history", "drop_count", 2)) == null, "掉线要有记录");
        Same(Conflict("local_traffic", "昨晚卡", online, quiet, g0, c0, Step("ask_user", "answer", "昨晚在传网盘")), null, "用户说出的过去原因不该被否定"); Same(Conflict("insufficient_info", "室友的电脑卡", online), null, "别人的电脑"); Expect(Conflict("insufficient_info", "卡", online, g0, c1) != null, "现在就有尖峰");
        // The model gets one chance to look again; after that the caller falls back to the rules.
        string[] look = T("get_portal_status", "{}", "ping_gateway", "{}", "ping_campus_server", "{}", "get_wifi_info", "{}"), wrong = Submit("wifi_weak", "get_portal_status", "status", "在线", "use_ethernet"), right = Submit("no_fault", "get_portal_status", "status", "在线", "no_change");
        var model = new Script(look, wrong, right); Same(Cloud(model, PortalState.Online).Cause, "no_fault", "矛盾时应退回重答"); Expect(new JavaScriptSerializer().Serialize(model.LastMessages).Contains("对不上"), "应说明哪里对不上"); Expect(CloudError(new Script(look, wrong)).Contains("对不上"), "一直矛盾应放弃");
        // Whatever the local rules conclude must pass the same check.
        foreach (var p in new[] { PortalState.Online, PortalState.AuthenticationRequired, PortalState.Unknown }) foreach (string q in new[] { "打游戏卡", "昨晚十一点卡", "网不行" }) for (int kind = 0; kind < 4; kind++)
        {
            int k = kind; NetCareSources s = Fake(new FakeProbe { Answer = delegate(string target, int n) { return target == GatewayIp && k != 1 ? (long?)null : k == 3 ? (long?)null : k > 0 && n % 5 == 3 ? 170 : 6; } }, p);
            NetCareDiagnosis d = Local(s, q); Same(NetCareConsistency.Problem(d, NetCareIntent.Parse(q, Now)), null, "本地结论自相矛盾：" + p + " " + q + " " + k + " " + d.Cause);
        }
    }

    // Plays back prepared replies; each one is a list of tool calls (name, arguments JSON).
    private sealed class Script : INetCareModel
    {
        private readonly Queue<object> replies; internal int Calls; internal List<object> LastMessages;
        internal Script(params object[] replies) { this.replies = new Queue<object>(replies); }
        public NetCareReply Chat(List<object> messages, object[] tools, CancellationToken token)
        {
            Calls++; LastMessages = messages;
            object next = replies.Count > 1 ? replies.Dequeue() : replies.Peek();
            var error = next as Exception; if (error != null) throw error;
            var text = next as string; if (text != null) return new NetCareReply { Message = new Dictionary<string, object> { { "content", text } }, Input = 100, Output = 10 };
            var pairs = (string[])next; var calls = new List<object>();
            for (int i = 0; i < pairs.Length; i += 2) calls.Add(new Dictionary<string, object> { { "id", "c" + i }, { "type", "function" }, { "function", new Dictionary<string, object> { { "name", pairs[i] }, { "arguments", pairs[i + 1] } } } });
            return new NetCareReply { Message = new Dictionary<string, object> { { "content", "" }, { "tool_calls", calls.ToArray() } }, Input = 100, Output = 10 };
        }
    }
    private static string[] T(params string[] pairs) { return pairs; }
    private static string[] Submit(string cause, string tool, string field, string value, string action) { return T("submit_diagnosis", "{\"cause\":\"" + cause + "\",\"evidence\":[{\"tool\":\"" + tool + "\",\"field\":\"" + field + "\",\"value\":\"" + value + "\"}],\"actions\":[\"" + action + "\"],\"advice\":\"按这个做\",\"confidence\":\"high\"}"); }
    private static NetCareDiagnosis Cloud(INetCareModel model, PortalState portal) { return new NetCareAgent(model).Run("网页打开很慢", new LiveNetCareTools(Fake(new FakeProbe(), portal)), Now, CancellationToken.None, null); }
    private static string CloudError(INetCareModel model) { try { Cloud(model, PortalState.Online); return null; } catch (NetCareModelException ex) { return ex.Message; } }

    private static void Agent()
    {
        string[] look = T("get_portal_status", "{}", "ping_gateway", "{}", "ping_campus_server", "{}"), good = Submit("no_fault", "get_portal_status", "status", "在线", "no_change"), fake = Submit("wifi_weak", "get_wifi_info", "rssi_dbm", "-91", "use_ethernet");
        NetCareDiagnosis d = Cloud(new Script(look, good), PortalState.Online);
        Same(d.Cause, "no_fault", "正常流程"); Same(d.Source, "cloud", "来源"); Same(d.Steps.Count, 3, "步骤数"); Same(d.InputTokens, 200, "用量");
        var model = new Script(look, fake, good); d = Cloud(model, PortalState.Online); Same(d.Cause, "no_fault", "编造后应给一次改正机会"); Same(model.Calls, 3, "改正次数");
        Expect(new JavaScriptSerializer().Serialize(model.LastMessages).Contains("-91"), "应告诉模型哪条是编造的");
        Expect(CloudError(new Script(look, fake)).Contains("真实依据"), "一直编造应放弃");
        string mixed = "{\"cause\":\"no_fault\",\"evidence\":[{\"tool\":\"get_portal_status\",\"field\":\"status\",\"value\":\"在线\"},{\"tool\":\"get_wifi_info\",\"field\":\"rssi_dbm\",\"value\":\"-91\"}],\"actions\":[\"no_change\"],\"advice\":\"插网线\",\"confidence\":\"high\"}";
        d = Cloud(new Script(look, T("submit_diagnosis", mixed)), PortalState.Online); Same(d.Evidence.Count, 1, "编造的依据应去掉"); Same(d.Confidence, "low", "去掉依据后应降低把握");
        d = Cloud(new Script(T("get_portal_status", "{}", "ping_gateway", "{}", "ping_campus_server", "{}", "submit_diagnosis", good[1]), good), PortalState.Online); Same(d.ModelCalls, 2, "没看结果就提交应退回");
        d = Cloud(new Script(look, Submit("auth_unclear", "get_portal_status", "status", "状态不明", "relogin_once")), PortalState.Unknown); Expect(!d.Actions.Contains("relogin_once") && d.Blocked.Count > 0, "模型的危险建议没拦住");
        d = Cloud(new Script(T("hack", "{}", "get_history", "不是JSON"), look, good), PortalState.Online); Expect(!d.Steps[0].Ok && !d.Steps[1].Ok && d.Cause == "no_fault", "乱调用工具后应能继续");
        d = Cloud(new Script(look, Submit("alien", "get_portal_status", "status", "在线", "no_change"), good), PortalState.Online); Same(d.Cause, "no_fault", "不存在的原因应退回");
        d = Cloud(new Script("我觉得是信号不好", look, good), PortalState.Online); Same(d.Cause, "no_fault", "只说话不调用工具时应提醒一次");
        Expect(CloudError(new Script("我觉得是信号不好")).Contains("没有给出结论"), "一直不提交"); model = new Script((object)look); Expect(CloudError(model).Contains("太多步"), "无限循环"); Same(model.Calls, NetCareAgent.MaxCalls, "最多调用次数");
        // Vague questions, and past ones without records, need one question first. Checked in code, once.
        Func<string, INetCareModel, NetCareSources, NetCareDiagnosis> ask = delegate(string q, INetCareModel m, NetCareSources src) { return new NetCareAgent(m).Run(q, new LiveNetCareTools(src), Now, CancellationToken.None, null); };
        string[] question = T("ask_user", "{\"question\":\"哪里卡？\"}");
        model = new Script(look, good, question, good); d = ask("网不行", model, Fake(new FakeProbe(), PortalState.Online)); Same(model.Calls, 4, "含糊的问题应先追问"); Expect(d.Steps.Any(x => x.Tool == "ask_user"), "没有追问");
        model = new Script(look, good); d = ask("网不行", model, Fake(new FakeProbe(), PortalState.Online)); Same(model.Calls, 3, "只提醒一次，不能死循环"); Same(d.Cause, "no_fault", "不肯追问也要有结论");
        model = new Script(look, good); ask("网页打不开", model, Fake(new FakeProbe(), PortalState.Online)); Same(model.Calls, 2, "说清楚了就不追问");
        NetCareSources recorded = Fake(new FakeProbe(), PortalState.Online); recorded.Quality = delegate { return Steady(new DateTime(2026, 12, 27, 22, 0, 0), 60, 80); };
        string[] history = T("get_portal_status", "{}", "ping_gateway", "{}", "ping_campus_server", "{}", "get_history", "{\"from\":\"2026-12-27 22:00\",\"to\":\"2026-12-28 00:30\"}");
        model = new Script(history, good); ask("昨晚十一点打游戏卡", model, recorded); Same(model.Calls, 2, "有记录就不用追问"); model = new Script(history, good, question, good); ask("昨晚十一点打游戏卡", model, Fake(new FakeProbe(), PortalState.Online)); Same(model.Calls, 4, "没有记录才追问");
        string prompt = NetCarePrompt.System(Now); Expect(prompt.Contains("2026-12-28 15:00（一）"), "提示词里的时间：" + prompt.Substring(0, 60));
        string schema = new JavaScriptSerializer().Serialize(NetCarePrompt.Tools()); foreach (string name in NetCareAgent.ToolNames) Expect(schema.Contains("\"name\":\"" + name + "\""), "缺少工具说明 " + name);
    }

    // One-request-at-a-time loopback server.
    private sealed class Server : IDisposable
    {
        private readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0); internal string LastRequest = ""; internal int Status = 200, Delay; internal string Body = "";
        internal string Url { get { return "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port + "/chat/completions"; } }
        internal Server() { listener.Start(); new Thread(Loop) { IsBackground = true }.Start(); }
        private void Loop()
        {
            try
            {
                while (true)
                    using (TcpClient client = listener.AcceptTcpClient())
                    {
                        NetworkStream stream = client.GetStream(); var bytes = new List<byte>(); var buffer = new byte[65536]; int length = -1, head = -1;
                        while (head < 0 || bytes.Count < head + length)
                        {
                            int n = stream.Read(buffer, 0, buffer.Length); if (n == 0) break; bytes.AddRange(buffer.Take(n));
                            string text = Encoding.UTF8.GetString(bytes.ToArray());
                            if (head < 0 && text.Contains("\r\n\r\n")) { head = text.IndexOf("\r\n\r\n") + 4; length = Int32.Parse(System.Text.RegularExpressions.Regex.Match(text, "Content-Length: (\\d+)").Groups[1].Value);
                                if (text.Contains("100-continue")) { byte[] go = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n"); stream.Write(go, 0, go.Length); } }
                        }
                        LastRequest = Encoding.UTF8.GetString(bytes.ToArray()); Thread.Sleep(Delay);
                        byte[] body = Encoding.UTF8.GetBytes(Body), header = Encoding.ASCII.GetBytes("HTTP/1.1 " + Status + " X\r\nContent-Type: application/json\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n");
                        try { stream.Write(header, 0, header.Length); stream.Write(body, 0, body.Length); } catch (IOException) { }
                    }
            }
            catch (SocketException) { } catch (InvalidOperationException) { } catch (IOException) { }
        }
        public void Dispose() { listener.Stop(); }
    }
    private const string TestKey = "sk-test0000000000000000";
    private static string HttpError(Server server, int timeout)
    {
        try { new DeepSeekModel(TestKey, server.Url) { TimeoutMs = timeout }.Chat(new List<object> { new Dictionary<string, object> { { "role", "user" }, { "content", "网卡" } } }, NetCarePrompt.Tools(), CancellationToken.None); return null; }
        catch (NetCareModelException ex) { Expect(!ex.Message.Contains(TestKey), "错误信息里有密钥"); return ex.Message; }
    }
    private static void Http()
    {
        using (var server = new Server())
        {
            server.Body = "{\"choices\":[{\"message\":{\"content\":\"好\"}}],\"usage\":{\"prompt_tokens\":12,\"completion_tokens\":3}}";
            Same(HttpError(server, 5000), null, "正常返回"); Expect(server.LastRequest.Contains("Authorization: Bearer " + TestKey), "请求头"); Expect(server.LastRequest.Contains("\"tool") && server.LastRequest.Contains(DeepSeekModel.ModelName), "请求内容");
            foreach (var pair in new Dictionary<int, string> { { 401, "密钥无效" }, { 402, "余额不足" }, { 429, "太频繁" }, { 500, "暂时不可用" }, { 302, "302" } }) { server.Status = pair.Key; string text = HttpError(server, 5000); Expect(text != null && text.Contains(pair.Value), pair.Key + " 的提示：" + text); }
            server.Status = 200; server.Body = "<html>登录页</html>"; Expect(HttpError(server, 5000).Contains("无法识别"), "被登录页劫持时"); server.Body = "{\"choices\":[]}"; Expect(HttpError(server, 5000).Contains("无法识别"), "空回答");
            server.Delay = 900; Expect(HttpError(server, 300).Contains("超时"), "超时");
        }
        bool refused = false; try { new DeepSeekModel(TestKey, "http://example.com/v1"); } catch (ArgumentException) { refused = true; } Expect(refused, "密钥不能走不加密的网址");
        Expect(DeepSeekModel.DefaultUrl.StartsWith("https://"), "默认网址必须加密");
    }

    private static void Engine()
    {
        string[] look = T("get_portal_status", "{}", "ping_gateway", "{}", "ping_campus_server", "{}"), good = Submit("no_fault", "get_portal_status", "status", "在线", "no_change");
        Func<INetCareModel, PortalState, NetCareEngine> make = delegate(INetCareModel m, PortalState p) { return new NetCareEngine { Model = delegate { return m; }, Sources = delegate { return Fake(new FakeProbe(), p); } }; };
        var model = new Script(look, good);
        NetCareDiagnosis d = make(model, PortalState.Online).Run("网页慢", null, CancellationToken.None, null); Same(d.Source, "local", "没有密钥时用本地规则"); Same(model.Calls, 0, "没有密钥却调用了云端"); Same(d.Fallback, "", "没开云端不用解释");
        d = make(model, PortalState.AuthenticationRequired).Run("网页慢", TestKey, CancellationToken.None, null); Same(d.Cause, "auth_expired", "没登录时"); Same(model.Calls, 0, "没登录却调用了云端"); Expect(d.Fallback.Contains("还没登录"), "应解释原因");
        d = make(model, PortalState.Online).Run("网页慢", TestKey, CancellationToken.None, null); Same(d.Source, "cloud", "云端可用时");
        d = make(new Script(look, new NetCareModelException("云端 AI 回应超时")), PortalState.Online).Run("网页慢", TestKey, CancellationToken.None, null); Same(d.Source, "local", "云端失败要退回本地"); Same(d.Cause, "no_fault", "退回后仍有结论"); Same(d.Fallback, "云端 AI 回应超时", "退回原因"); Same(d.InputTokens, 100, "失败也要算用量");
        d = make(new Script(new InvalidCastException("x")), PortalState.Online).Run("网页慢", TestKey, CancellationToken.None, null); Same(d.Source, "local", "意外错误也要退回");
        var stop = new CancellationTokenSource(); stop.Cancel(); bool stopped = false; try { make(model, PortalState.Online).Run("网页慢", null, stop.Token, null); } catch (OperationCanceledException) { stopped = true; } Expect(stopped, "停止无效");
    }

    private static void Storage()
    {
        Expect(!NetCareKey.Saved && NetCareKey.Load() == null, "初始没有密钥"); bool refused = false; try { NetCareKey.Save("abc"); } catch (InvalidOperationException) { refused = true; } Expect(refused && !NetCareKey.Saved, "格式不对的密钥");
        NetCareKey.Save(" " + TestKey + " "); Same(NetCareKey.Load(), TestKey, "密钥读回"); Expect(!Encoding.ASCII.GetString(File.ReadAllBytes(NetCareKey.FilePath)).Contains("sk-test"), "密钥没有加密");
        File.WriteAllText(NetCareKey.FilePath, "坏数据"); Same(NetCareKey.Load(), null, "损坏的密钥"); NetCareKey.Clear(); Expect(!NetCareKey.Saved, "清除密钥");

        NetCareDiagnosis d = Local(Fake(new FakeProbe(), PortalState.Online), "网页慢"); NetCareRecord record = NetCareRecord.From(d, "网页慢", "user", DateTime.UtcNow); NetCareStore.Add(record);
        NetCareStore.Update(record.id, delegate(NetCareRecord r) { r.feedback = "solved"; }); Same(NetCareStore.Load().Single().feedback, "solved", "反馈保存"); Expect(NetCareStore.Summary(NetCareStore.Load()).Contains("1 次解决"), "统计");
        // The exported file keeps the readings but not the accelerator's name, and loads again.
        NetCareSources vpn = Fake(new FakeProbe { Answer = delegate(string target, int n) { return target == GatewayIp ? 5 : 90; } }, PortalState.Online); vpn.Route = delegate { return new NetCareRoute { Taken = true, Name = "某某加速器" }; };
        NetCareDiagnosis vd = Local(vpn, "学校网站打不开"); Same(vd.Cause, "vpn_interference", "加速器影响"); NetCareRecord vr = NetCareRecord.From(vd, "学校网站打不开", "user", DateTime.UtcNow); vr.reason = "关掉就好了"; string exported = NetCareStore.Export(new List<NetCareRecord> { vr });
        Expect(vr.evidence.Any(e => e.Contains("某某加速器")) && !exported.Contains("某某加速器"), "导出应隐藏加速器名称"); foreach (string secret in new[] { Ip, GatewayIp, Mac, Ssid, Bssid }) Expect(!exported.Contains(secret), "导出泄露了 " + secret); Expect(exported.Contains("rtt_ms") && exported.Contains("关掉就好了") && exported.Contains("netcare-feedback-1"), "导出应带检测数据和原因");
        File.WriteAllText(Path.Combine(AppPaths.Data, "NetCare反馈-sample.json"), exported);
        for (int i = 0; i < NetCareStore.Keep + 5; i++) if (i > 195) NetCareStore.Add(NetCareRecord.From(d, "第" + i, "auto", DateTime.UtcNow)); Same(NetCareStore.Load().Count, 10, "追加");
        File.WriteAllText(NetCareStore.FilePath, "{坏"); Same(NetCareStore.Load().Count, 0, "损坏的记录不能崩溃"); NetCareStore.Clear();
        SettingsRecord s = AppSettings.Load(); Expect(!s.netcareCloud && s.netcareWatch != false, "默认：云端关、主动发现开");
    }

    private static Dictionary<string, object> Rpc(NetCareMcp server, string line) { return (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(server.Handle(line)); }
    private static void Mcp()
    {
        int built = 0; var server = new NetCareMcp(delegate { built++; return Fake(new FakeProbe(), PortalState.Online); });
        var r = (Dictionary<string, object>)Rpc(server, "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-03-26\",\"capabilities\":{},\"clientInfo\":{\"name\":\"t\",\"version\":\"1\"}}}")["result"]; Same(r["protocolVersion"], "2025-03-26", "协议版本");
        r = (Dictionary<string, object>)Rpc(server, "{\"jsonrpc\":\"2.0\",\"id\":\"a\",\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"1999-01-01\"}}")["result"]; Same(r["protocolVersion"], NetCareMcp.Versions[0], "不认识的版本应回最新支持的");
        Same(server.Handle("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}"), null, "通知不应有回复");
        var list = (object[])((Dictionary<string, object>)Rpc(server, "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/list\"}")["result"])["tools"]; string[] names = list.Select(t => (string)((Dictionary<string, object>)t)["name"]).ToArray();
        Same(list.Length, 9, "工具数量"); Expect(names.Contains("diagnose") && !names.Contains("ask_user") && !names.Contains("submit_diagnosis"), "只提供只读检测"); Expect(list.All(t => ((Dictionary<string, object>)t).ContainsKey("inputSchema")), "缺少参数说明");
        Func<string, string, Dictionary<string, object>> call = delegate(string name, string args) { return (Dictionary<string, object>)Rpc(server, "{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/call\",\"params\":{\"name\":\"" + name + "\",\"arguments\":" + args + "}}")["result"]; };
        Func<Dictionary<string, object>, string> body = delegate(Dictionary<string, object> x) { return (string)((Dictionary<string, object>)((object[])x["content"])[0])["text"]; };
        built = 0; string adapter = body(call("get_adapter_info", "{}")); body(call("ping_gateway", "{}")); body(call("ping_campus_server", "{}")); Same(built, 1, "一分钟内应共用一次采样"); Expect(adapter.Contains("10.14.*.*") && !adapter.Contains(Ip), "MCP 结果也要打码");
        r = call("diagnose", "{\"question\":\"网页很慢\"}"); Expect(body(r).Contains("no_fault") && !(bool)r["isError"], "诊断工具"); Expect((bool)call("relogin", "{}")["isError"], "不存在的工具"); Expect((bool)call("ask_user", "{\"question\":\"x\"}")["isError"], "不提供追问"); Expect((bool)call("get_history", "{\"from\":\"昨晚\"}")["isError"], "参数错误");
        Func<string, object> code = delegate(string line) { return ((Dictionary<string, object>)Rpc(server, line)["error"])["code"]; }; Same(code("{坏"), -32700, "坏 JSON"); Same(code("[]"), -32700, "不是对象"); Same(code("{\"id\":1,\"method\":\"resources/list\"}"), -32601, "不支持的方法"); Same(code("{\"id\":1}"), -32600, "没有方法");
        var output = new StringWriter { NewLine = "\n" }; server.Serve(new StringReader("\n{\"id\":7,\"method\":\"ping\"}\n{\"method\":\"notifications/cancelled\"}\n"), output); Same(output.ToString().Split('\n').Length, 2, "每条请求正好一行回复");
    }

    private static void Watch()
    {
        DateTime t = Now.AddHours(-6); Func<int, DateTime> at = delegate(int i) { return t.AddSeconds(i * 45); };
        var watch = new NetCareWatch(); for (int i = 0; i < 3; i++) Expect(watch.Observe(Q(at(i), 5000, QualitySample.Ok)) == null, "还不知道平时水平时不能提醒");
        watch = new NetCareWatch(); watch.Seed(Steady(Now.AddDays(-1), 60, 80));
        Expect(watch.Observe(Q(at(0), 3000, QualitySample.Ok)) == null && watch.Observe(Q(at(1), 3000, QualitySample.Ok)) == null, "一两次变慢不提醒");
        NetCareAlert alert = watch.Observe(Q(at(2), 3000, QualitySample.Ok)); Expect(alert != null && alert.Kind == "slow" && alert.Count == 3, "连续三次变慢应提醒"); Expect(watch.Observe(Q(at(3), 3000, QualitySample.Ok)) == null, "两小时内重复提醒");
        watch.Observe(Q(at(4), 80, QualitySample.Ok)); watch.Observe(Q(at(5), 3000, QualitySample.Ok)); watch.Observe(Q(at(6), 90, QualitySample.Ok)); Expect(watch.Observe(Q(at(7), 3000, QualitySample.Ok)) == null, "不连续的变慢");
        NetCareAlert drops = null; for (int i = 0; i < 3; i++) { Expect(drops == null, "掉线提醒太早"); watch.Observe(Q(at(20 + i * 4), 80, QualitySample.Ok)); drops = watch.Observe(Q(at(21 + i * 4), -1, QualitySample.Auth)); watch.Observe(Q(at(22 + i * 4), -1, QualitySample.Auth)); }
        Expect(drops != null && drops.Kind == "drops" && drops.Count == 3, "一小时掉线三次应提醒");
        for (int i = 0; i < 50; i++) Expect(watch.Observe(Q(at(200 + i), -1, QualitySample.Unknown)) == null, "离开学校时不能提醒");

        Expect(NetCareWatch.FirstLook(alert, Fake(new FakeProbe(), PortalState.Online), CancellationToken.None) == null, "已经恢复就不打扰");
        NetCareSources s = Fake(new FakeProbe { Answer = delegate { return null; }, Http = delegate { return "校内认证页暂未响应"; } }, PortalState.Online); s.Dns = delegate { return new NetCareDns { Mode = "手动", Servers = new[] { "223.5.5.5" }, DhcpServers = new[] { "10.200.0.53" } }; };
        bool asked = false; s.Ask = delegate { asked = true; return ""; }; NetCareDiagnosis d = NetCareWatch.FirstLook(alert, s, CancellationToken.None); Same(d.Cause, "path_unclear", "变慢提醒不能误判成 DNS"); Expect(!asked, "后台检查不能弹问题");
        s = Fake(new FakeProbe(), PortalState.Online); s.Outages = delegate { return Enumerable.Range(0, 3).Select(i => new OutageRecord { startUtc = drops.From.AddMinutes(3 + i).Ticks, endUtc = drops.From.AddMinutes(3.5 + i).Ticks, autoRecovered = true }).ToList(); };
        d = NetCareWatch.FirstLook(drops, s, CancellationToken.None); Same(d.Title, "1 小时内掉线 3 次", "掉线提醒标题"); Same(d.Actions.Single(), "contact_network_center", "掉线提醒建议");
    }

    private static T Field<T>(object owner, string name) { return (T)owner.GetType().GetField(name, Private).GetValue(owner); }
    private static object Invoke(object owner, string name, params object[] args) { return owner.GetType().GetMethods(Private).First(m => m.Name == name && m.GetParameters().Length == args.Length).Invoke(owner, args); }
    private static void Pump(int ms) { var watch = Stopwatch.StartNew(); do { Application.DoEvents(); Thread.Sleep(2); } while (watch.ElapsedMilliseconds < ms); }
    private static void Until(Func<bool> done, string what) { var watch = Stopwatch.StartNew(); while (!done()) { if (watch.ElapsedMilliseconds > 8000) throw new Exception("等待超时：" + what); Application.DoEvents(); Thread.Sleep(2); } checks++; }

    private static void Page()
    {
        Application.EnableVisualStyles();
        using (var w = new DashboardWindow(false))
        {
            w.StartPosition = FormStartPosition.Manual; w.Location = new Point(-20000, -20000); w.Size = UiScale.Sz(1280, 820); w.Show(); Pump(100);
            NetCareSources sources = Fake(new FakeProbe(), PortalState.AuthenticationRequired); w.NetCare.Sources = delegate { return sources; };
            Invoke(w, "ShowPage", DashboardWindow.NetCarePage); Pump(100);
            var input = Field<AntdUI.Input>(w, "careInput"); var start = Field<FlatAction>(w, "careStart"); var fix = Field<FlatAction>(w, "careFix"); var title = Field<Label>(w, "careTitle"); var mode = Field<Label>(w, "careMode");
            Func<bool> idle = delegate { return !Field<bool>(w, "careRunning"); };
            Expect(!fix.Visible && start.Text == "开始诊断", "初始状态"); Invoke(w, "CareSubmit"); Expect(idle(), "空问题也开始了");

            input.Text = "网页打不开"; Invoke(w, "CareSubmit"); Expect(!idle() && start.Text == "停止", "开始后按钮应变成停止"); Until(idle, "诊断结束");
            Same(title.Text, NetCareCatalog.Find("auth_expired").Title, "结论"); Expect(fix.Visible && fix.Text == "重新登录校园网", "修复按钮：" + fix.Text); Expect(Field<Label[]>(w, "careEvidence")[0].Text.Contains("未登录"), "依据"); Expect(Field<Label[]>(w, "careStepNames")[0].Text.StartsWith("✓"), "过程");
            Same(NetCareStore.Load().Count, 1, "应保存记录");
            // No saved account here, so the repair stops before contacting any server.
            Invoke(w, "CareRunFix"); Until(delegate { return Field<Label>(w, "careRepair").Text.Length > 0; }, "修复结果"); Expect(Field<Label>(w, "careRepair").Text.Contains("没有成功"), "没修好不能说修好了"); Expect(NetCareStore.Load()[0].repair.Contains("没有成功"), "修复结果应保存");
            Field<FlatAction>(w, "careUnsolved").PerformClick(); Pump(20); Same(NetCareStore.Load()[0].feedback, "unsolved", "反馈");
            var reason = Field<AntdUI.Input>(w, "careReason"); Expect(reason.Visible, "没解决时应能写原因"); reason.Text = "是运营商停机"; Invoke(w, "CareSaveReason"); Same(NetCareStore.Load()[0].reason, "是运营商停机", "原因应保存"); Expect(NetCareStore.Load()[0].steps.Count > 0, "记录应带检测数据");
            var resultCard = Field<CardPanel>(w, "careResult"); Expect(reason.Bottom <= resultCard.Height && reason.Right <= Field<FlatAction>(w, "careSaveReason").Left, "原因输入框位置"); Field<FlatAction>(w, "careSolved").PerformClick(); Pump(20); Expect(!reason.Visible, "解决了就不用写原因"); Field<FlatAction>(w, "careUnsolved").PerformClick(); Pump(20); Expect(Field<Label>(w, "careExport").Visible, "有记录时应能导出");

            // A vague question makes NetCare ask back in the same box.
            sources = Fake(new FakeProbe(), PortalState.Online); input.Text = "网不行"; Invoke(w, "CareSubmit"); Until(delegate { return Field<bool>(w, "careWaiting"); }, "追问"); Expect(start.Text == "回答" && mode.Text.StartsWith("NetCare 想问"), "追问界面");
            input.Text = "昨晚十一点打游戏"; Invoke(w, "CareSubmit"); Until(idle, "回答后结束"); Same(title.Text, NetCareCatalog.Find("insufficient_info").Title, "按回答去查昨晚"); Same(start.Text, "开始诊断", "按钮恢复");

            // Stopping while it waits for an answer ends the run without a record.
            int saved = NetCareStore.Load().Count; input.Text = "网不行"; Invoke(w, "CareSubmit"); Until(delegate { return Field<bool>(w, "careWaiting"); }, "再次追问"); Field<CancellationTokenSource>(w, "careCancel").Cancel(); Until(idle, "停止"); Same(NetCareStore.Load().Count, saved, "停止后不应保存");

            // Cloud cannot be switched on without a key; leaving the page forgets what was typed.
            var key = Field<AntdUI.Input>(w, "careKey"); var cloud = Field<ModernSwitch>(w, "careCloudSwitch"); Expect(!cloud.Value, "云端默认关闭"); key.Text = TestKey; Invoke(w, "ShowPage", DashboardWindow.HomePage); Pump(30); Expect(key.Text.Length == 0, "离开页面后密钥还留着"); Invoke(w, "ShowPage", DashboardWindow.NetCarePage); Pump(30);
            key.Text = TestKey; Invoke(w, "CareSaveKeyClicked"); Expect(NetCareKey.Saved && key.Text.Length == 0, "保存后应清空输入框"); Expect(!AppSettings.Load().netcareCloud, "保存密钥不应自动打开云端");
            SettingsRecord s = AppSettings.Load(); s.netcareCloud = true; s.netcareWatch = false; s.updateCheck = false; AppSettings.Save(s);
            Invoke(w, "SaveKeepOnline", null, null, (int?)60, null); s = AppSettings.Load(); Expect(s.netcareCloud && s.netcareWatch == false && s.updateCheck == false && s.checkIntervalSeconds == 60, "改别的设置时弄丢了 NetCare 设置");
            Invoke(w, "CareSaveKeyClicked"); Expect(!NetCareKey.Saved && !AppSettings.Load().netcareCloud, "清除密钥后云端应关闭");

            // Every offered repair has a handler text, and none of the forbidden ones does.
            Expect(DashboardWindow.CareFixTitle("retry_login_many") == null && DashboardWindow.CareFixTitle("reset_network") == null, "危险操作有按钮");
            foreach (Size size in new[] { new Size(980, 660), new Size(1680, 1000) })
            {
                w.Size = UiScale.Sz(size.Width, size.Height); Pump(80);
                foreach (string name in new[] { "careAsk", "careResult", "careSteps", "careCloud", "careRecent" }) { var card = Field<CardPanel>(w, name); foreach (Control c in card.Controls) if (c.Visible) Expect(c.Left >= 0 && c.Top >= 0 && c.Right <= card.Width && c.Bottom <= card.Height, size.Width + " 宽时 " + (c.Name.Length > 0 ? c.Name : c.Text) + " 超出卡片"); }
            }
            w.Close();
        }
    }

    private static void Replay(string folder)
    {
        var samples = QualityHistory.Load(folder, DateTime.UtcNow.AddDays(-30), DateTime.UtcNow);
        var watch = new NetCareWatch(); int alerts = 0;
        foreach (QualitySample s in samples)
        {
            NetCareAlert a = watch.Observe(s); if (a == null) continue;
            alerts++; Console.WriteLine(new DateTime(s.Ticks, DateTimeKind.Utc).ToLocalTime().ToString("MM-dd HH:mm") + "  " + a.Question);
        }
        int days = samples.Select(s => new DateTime(s.Ticks, DateTimeKind.Utc).ToLocalTime().Date).Distinct().Count();
        Console.WriteLine("回放 " + samples.Count + " 条、" + days + " 天的记录，会触发 " + alerts + " 次后台检查");
    }
}
