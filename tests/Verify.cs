using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using System.Linq;

internal static class Verify
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetProcessDPIAware();

    [STAThread]
    private static void Main(string[] args)
    {
        try { Run(args); }
        catch (Exception ex) { Console.WriteLine(ex.GetType().FullName); Console.WriteLine(ex.Message); Console.WriteLine(ex.StackTrace); Environment.ExitCode = 1; }
    }
    private static void Expect(bool condition, string what)
    {
        if (!condition) throw new Exception(what);
    }

    private static void VerifyCloseAndNotices()
    {
        var on = new SettingsRecord { priorityMode = "Smart", autoLogin = true };
        var off = new SettingsRecord { priorityMode = "Off", autoLogin = false };
        Expect(!ConnectionMonitor.StopsWithWindow(false, on), "Closing the window stopped keep-online");
        Expect(!ConnectionMonitor.StopsWithWindow(false, new SettingsRecord { priorityMode = "Preferred" }), "Closing the window stopped keep-online (Preferred)");
        Expect(ConnectionMonitor.StopsWithWindow(false, off), "Monitor outlived the window with keep-online off");
        Expect(ConnectionMonitor.StopsWithWindow(true, on), "Explicit exit left the monitor running");
        Expect(!ConnectionMonitor.StopsWithWindow(false, null), "Unreadable settings stopped the monitor");

        // The marker lives in the data directory, which may be left over from an earlier run.
        File.Delete(Path.Combine(AppPaths.Data, "close-hint-shown"));
        Expect(ConnectionMonitor.FirstCloseNotice() != null, "First close was silent");
        Expect(ConnectionMonitor.FirstCloseNotice() == null, "Close hint repeated");

        var notices = new OutageNotices();
        Expect(notices.Online() == null, "Notice while simply online");
        Expect(notices.Recovery(CampusLogin.Success, false) == null, "Sign-in login was reported as a drop");
        MonitorNotice quick = notices.Recovery(CampusLogin.Success, true);
        Expect(quick != null && !quick.Warning, "Recovered drop was silent");
        Expect(notices.Online() == null, "Recovered drop was reported twice");

        Expect(notices.Recovery(CampusLogin.Failed, true) == null, "Warned after a single failure");
        MonitorNotice failed = notices.Recovery(CampusLogin.Failed, true);
        Expect(failed != null && failed.Warning, "Repeated failure was silent");
        Expect(notices.Recovery(CampusLogin.Failed, true) == null, "Failure warning repeated");
        Expect(notices.Recovery(CampusLogin.RateLimited, true) == null, "Rate limit repeated the warning");
        Expect(notices.Online() != null, "Return after an outage was silent");
        Expect(notices.Online() == null, "Back-online notice repeated");

        Expect(notices.Recovery(CampusLogin.Busy, true) == null, "Busy login raised a notice");
        Expect(notices.Recovery(CampusLogin.RateLimited, true) != null, "Rate limit was silent");
        MonitorNotice blocked = notices.Recovery(CampusLogin.NeedsPerson, true);
        Expect(blocked != null && blocked.Warning, "Pause for the user was hidden behind an earlier warning");
        Expect(notices.Recovery(CampusLogin.NeedsPerson, true) == null, "Pause notice repeated");
        MonitorNotice back = notices.Recovery(CampusLogin.Success, true);
        Expect(back != null && !back.Warning, "Recovery after a pause was silent");
        Expect(notices.Recovery(CampusLogin.NeedsPerson, true) != null, "A new pause was silent");
    }

    private static void VerifyOutageHistory(string output)
    {
        string path = Path.Combine(output, "outage-history-test.json");
        if (File.Exists(path)) File.Delete(path);
        DateTime t0 = DateTime.UtcNow.AddMinutes(-30);
        var history = new OutageHistory(path);
        history.End(t0);
        Expect(history.Records.Count == 0, "Online without a drop was recorded");
        history.Begin(t0);
        history.Begin(t0.AddSeconds(5));
        Expect(history.Records.Count == 1 && history.InOutage, "A second drop opened inside one outage");
        history.MarkAutoRecovery();
        history.End(t0.AddSeconds(42));
        Expect(!history.InOutage, "Drop stayed open after going online");
        List<OutageRecord> saved = OutageHistory.Load(path);
        Expect(saved.Count == 1 && saved[0].autoRecovered && saved[0].endUtc - saved[0].startUtc == TimeSpan.FromSeconds(42).Ticks, "Drop was not saved with its recovery time");

        history.Begin(t0.AddMinutes(10));
        history.Abandon();
        saved = OutageHistory.Load(path);
        Expect(saved.Count == 2 && saved[1].endUnknown, "Sleep during a drop was counted as outage time");

        // A drop left open by a crashed run is closed as "end unknown" on the next start.
        history.Begin(t0.AddMinutes(20));
        var reopened = new OutageHistory(path);
        Expect(!reopened.InOutage && reopened.Records.Count == 3 && reopened.Records[2].endUnknown, "Open drop from an earlier run was not closed");

        File.WriteAllText(path, "{ not json");
        Expect(OutageHistory.Load(path).Count == 0, "Damaged history file was not ignored");
        File.WriteAllText(path, "[{\"startUtc\":-5},null,{\"startUtc\":" + t0.Ticks + ",\"endUtc\":" + t0.AddSeconds(9).Ticks + "}]");
        Expect(OutageHistory.Load(path).Count == 1, "Invalid history entries were kept");

        // Old records are pruned once a new drop is written.
        File.WriteAllText(path, "[{\"startUtc\":" + DateTime.UtcNow.AddDays(-(OutageHistory.KeepDays + 5)).Ticks + ",\"endUtc\":" + DateTime.UtcNow.AddDays(-(OutageHistory.KeepDays + 5)).AddSeconds(3).Ticks + "}]");
        var pruned = new OutageHistory(path);
        pruned.Begin(DateTime.UtcNow);
        Expect(OutageHistory.Load(path).Count == 1, "Records older than the keep window were not pruned");
        File.Delete(path);

        // Summary: counts, recovery times, heatmap and the headline.
        DateTime now = new DateTime(2026, 12, 23, 12, 0, 0, DateTimeKind.Local);  // a Wednesday
        Func<DateTime, int, bool, OutageRecord> drop = delegate(DateTime local, int seconds, bool unknown)
        {
            long start = local.ToUniversalTime().Ticks;
            return new OutageRecord { startUtc = start, endUtc = unknown ? start : start + TimeSpan.FromSeconds(seconds).Ticks, endUnknown = unknown, autoRecovered = !unknown };
        };
        var list = new List<OutageRecord> {
            drop(now.Date.AddHours(9), 20, false),                 // today
            drop(now.Date.AddDays(-1).AddHours(23).AddMinutes(30), 40, false),
            drop(now.Date.AddDays(-8).AddHours(23).AddMinutes(10), 0, true),
            drop(now.Date.AddDays(-15).AddHours(23).AddMinutes(50), 300, false),
            drop(now.Date.AddDays(-40).AddHours(23), 10, false),     // outside the 4-week window
        };
        OutageSummary s = OutageSummary.From(list, now);
        Expect(s.Today == 1 && s.Week == 2 && s.Window == 4, "Outage counts are wrong");
        Expect(Math.Abs(s.AverageSeconds - 120) < 0.01 && Math.Abs(s.LongestSeconds - 300) < 0.01, "Recovery times are wrong");
        Expect(s.Heat[OutageSummary.Row(DayOfWeek.Tuesday), 23] == 3 && s.Heat[OutageSummary.Row(DayOfWeek.Wednesday), 9] == 1 && s.HeatMax == 3, "Heatmap cells are wrong");
        Expect(s.PeakHour == 23 && s.PeakHourCount == 3 && s.Headline.Contains("23:00") && s.Headline.Contains("00:00"), "Recurring drop time was not named: " + s.Headline);
        OutageSummary empty = OutageSummary.From(new List<OutageRecord>(), now);
        Expect(empty.Window == 0 && empty.AverageSeconds < 0 && empty.Headline.Contains("没有"), "Empty history summary is wrong");
        OutageSummary spread = OutageSummary.From(list.Take(2), now);
        Expect(spread.Headline.Contains("没有明显"), "Two drops were presented as a pattern");
        Expect(OutageSummary.Duration(9) == "9 秒" && OutageSummary.Duration(185) == "3 分 05 秒" && OutageSummary.Duration(3720) == "1 小时 02 分" && OutageSummary.Duration(-1) == "—", "Duration text is wrong");
        Expect(OutageHeatmap.Shade(0, 3) == SurfaceColor.Hover && OutageHeatmap.Shade(3, 3).ToArgb() == SurfaceColor.Amber.ToArgb(), "Heatmap shading is wrong");
    }

    private static void VerifyUpdates()
    {
        Expect(UpdateChecker.ParseTag("v0.11.0") == new Version(0, 11, 0) && UpdateChecker.ParseTag("0.12") == new Version(0, 12, 0)
            && UpdateChecker.ParseTag("v1.2.3-beta.1") == new Version(1, 2, 3), "Release tags were not parsed");
        Expect(UpdateChecker.ParseTag("latest") == null && UpdateChecker.ParseTag("") == null && UpdateChecker.ParseTag("v1") == null, "Bad tags were accepted");
        var current = new Version(0, 11, 0, 0);
        Expect(UpdateChecker.IsNewer(new Version(0, 11, 1), current) && UpdateChecker.IsNewer(new Version(1, 0, 0), current), "Newer version was missed");
        Expect(!UpdateChecker.IsNewer(new Version(0, 11, 0), current) && !UpdateChecker.IsNewer(new Version(0, 10, 9), current), "Same or older version was offered");

        ReleaseInfo release = UpdateChecker.Parse("{\"tag_name\":\"v0.12.0\",\"html_url\":\"https://github.com/lsh2560/CampusNetHelper/releases/tag/v0.12.0\",\"draft\":false,\"prerelease\":false}");
        Expect(release != null && release.Version == new Version(0, 12, 0) && release.Url.EndsWith("/tag/v0.12.0"), "Release answer was not read");
        Expect(UpdateChecker.Parse("{\"tag_name\":\"v0.12.0\",\"prerelease\":true}") == null, "Pre-release was offered");
        Expect(UpdateChecker.Parse("{\"tag_name\":\"v0.12.0\",\"draft\":true}") == null, "Draft was offered");
        ReleaseInfo foreign = UpdateChecker.Parse("{\"tag_name\":\"v0.12.0\",\"html_url\":\"https://example.com/fake\"}");
        Expect(foreign != null && foreign.Url == UpdateChecker.ReleasesPage, "A download link outside this project was trusted");

        DateTime now = new DateTime(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc);
        Expect(UpdateChecker.Due(new UpdateCheckRecord(), now), "First check was skipped");
        Expect(!UpdateChecker.Due(new UpdateCheckRecord { checkedUtc = now.AddHours(-3).Ticks }, now), "Checked again within the interval");
        Expect(UpdateChecker.Due(new UpdateCheckRecord { checkedUtc = now.AddHours(-21).Ticks }, now), "Daily check did not come due");
        Expect(UpdateChecker.Due(new UpdateCheckRecord { checkedUtc = now.AddDays(3).Ticks }, now), "A clock set back blocked checking forever");
        Expect(UpdateChecker.HasNewer(new UpdateCheckRecord { latestTag = "v0.11.2" }, current) && !UpdateChecker.HasNewer(new UpdateCheckRecord(), current), "Stored answer was misread");
    }

    private static void VerifyCommandLine()
    {
        Expect(CommandLine.Handles(new[] { "--status" }) && CommandLine.Handles(new[] { "--LOGIN" }) && CommandLine.Handles(new[] { "--check-now" }) && CommandLine.Handles(new[] { "/?" }), "Command-line actions were not recognised");
        Expect(!CommandLine.Handles(new string[0]) && !CommandLine.Handles(new[] { "--background" }) && !CommandLine.Handles(new[] { "--status", "x" }), "Other arguments were taken as command-line actions");
        Expect(CommandLine.PageArgument(new[] { "--page", "checkup" }) == DashboardWindow.CheckupPage && CommandLine.PageArgument(new[] { "--page", "体检" }) == DashboardWindow.CheckupPage, "Page argument was not mapped");
        Expect(CommandLine.PageArgument(new[] { "--page", "tools" }) == DashboardWindow.ToolsPage && CommandLine.PageArgument(new[] { "--page" }) == null && CommandLine.PageArgument(new[] { "--page", "nowhere" }) == null, "Unknown page was accepted");
        Expect(CommandLine.StatusText(CampusPortalClient.StatusOnline) == "在线" && CommandLine.StatusText(CampusPortalClient.StatusLoginRequired) == "需要登录" && CommandLine.StatusText(CampusPortalClient.StatusUnknown) == "无法判断", "Status words are wrong");
        Expect(CommandLine.LoginText(CampusLogin.RateLimited).Contains("3 次") && CommandLine.LoginText(CampusLogin.Success) == "已登录", "Login words are wrong");
        Expect(WindowSignal.TakeRequest() == null, "A stale window request was found");
    }

    private static void VerifyQuality(string output)
    {
        string folder = Path.Combine(output, "quality-test");
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        var sample = new QualitySample { Ticks = new DateTime(2026, 12, 21, 4, 0, 0, DateTimeKind.Utc).Ticks, GatewayMs = 3, PortalMs = 180, State = QualitySample.Ok };
        QualitySample back = QualitySample.Parse(sample.ToLine());
        Expect(back != null && back.Ticks == sample.Ticks && back.GatewayMs == 3 && back.PortalMs == 180 && back.State == "ok", "Quality sample did not round-trip");
        Expect(QualitySample.Parse("1,2,3,weird") == null && QualitySample.Parse("x,1,2,ok") == null && QualitySample.Parse("") == null && QualitySample.Parse("5,1,2") == null, "Damaged quality lines were accepted");

        DateTime now = DateTime.UtcNow;
        QualityHistory.Append(folder, new QualitySample { Ticks = now.AddDays(-9).Ticks, GatewayMs = 1, PortalMs = 1, State = "ok" });
        QualityHistory.Append(folder, new QualitySample { Ticks = now.AddMinutes(-30).Ticks, GatewayMs = 4, PortalMs = 200, State = "ok" });
        QualityHistory.Append(folder, new QualitySample { Ticks = now.AddMinutes(-20).Ticks, GatewayMs = -1, PortalMs = 300, State = "ok" });
        File.AppendAllText(QualityHistory.FileFor(folder, now), "garbage line\n");
        List<QualitySample> loaded = QualityHistory.Load(folder, now.AddHours(-25), now.AddMinutes(1));
        Expect(loaded.Count == 2, "Quality history did not load the last day (" + loaded.Count + ")");
        Expect(!File.Exists(QualityHistory.FileFor(folder, now.AddDays(-9))), "Quality files older than a week were kept");
        Directory.Delete(folder, true);

        DateTime local = new DateTime(2026, 12, 21, 14, 7, 0, DateTimeKind.Local);
        Func<DateTime, int, int, string, QualitySample> at = delegate(DateTime t, int gw, int portal, string state)
        { return new QualitySample { Ticks = t.ToUniversalTime().Ticks, GatewayMs = gw, PortalMs = portal, State = state }; };
        var list = new List<QualitySample> {
            at(local.AddMinutes(-3), 3, 150, "ok"), at(local.AddMinutes(-2), 5, 250, "ok"),            // current slot: good
            at(local.AddHours(-1), 80, 300, "ok"), at(local.AddHours(-1).AddMinutes(1), 90, 300, "ok"), // slow gateway
            at(local.AddHours(-2), -1, -1, "down"),                                                      // disconnected
            at(local.AddHours(-3), 4, 2500, "ok"),                                                       // slow portal
            at(local.AddHours(-30), 4, 100, "ok"),                                                       // too old
        };
        QualitySummary s = QualitySummary.From(list, local);
        Expect(s.Slots[QualitySummary.Buckets - 1].Level == "good", "Current quarter hour is not the last slot");
        Expect(s.Slots[QualitySummary.Buckets - 5].Level == "slow" && s.Slots[QualitySummary.Buckets - 9].Level == "bad" && s.Slots[QualitySummary.Buckets - 13].Level == "slow", "Slot levels are wrong");
        Expect(s.Slots.Count(b => b.Level == "none") == QualitySummary.Buckets - 4, "Empty slots were filled");
        Expect(s.Samples == 6 && Math.Abs(s.OnlineRate - 5 / 6.0) < 1e-9 && s.GatewayMedian == 5 && s.Lost == 0, "Quality totals are wrong");
        Expect(s.Headline.Contains("1 个时段掉线") && s.Headline.Contains("2 个时段变慢"), "Quality headline is wrong: " + s.Headline);
        Expect(QualitySummary.From(new List<QualitySample>(), local).Headline.Contains("还没有记录"), "Empty quality headline is wrong");
        var silent = new List<QualitySample> { at(local.AddMinutes(-3), -1, 150, "ok"), at(local.AddMinutes(-2), -1, 140, "ok"), at(local.AddHours(-1), -1, 3000, "ok") };
        QualitySummary quiet = QualitySummary.From(silent, local);
        Expect(quiet.GatewaySilent && quiet.Slots[QualitySummary.Buckets - 1].Level == "good" && quiet.Slots[QualitySummary.Buckets - 5].Level == "slow", "A gateway that blocks Ping was counted as packet loss");
        Expect(quiet.LossRate < 0 && QualitySummary.Percent(quiet.LossRate) == "—" && quiet.Headline.Contains("不回应 Ping"), "Silent gateway totals are wrong");
        Expect(QualityStrip.Describe(quiet, QualitySummary.Buckets - 1).Contains("网关不回应 Ping") && !QualityStrip.Describe(quiet, QualitySummary.Buckets - 1).Contains("丢包"), "Silent gateway slot text is wrong");
        Expect(!s.GatewaySilent, "A replying gateway was marked silent");
        Expect(QualitySummary.Percent(1) == "100%" && QualitySummary.Percent(0.99961) == "99.9%" && QualitySummary.Percent(0) == "0%" && QualitySummary.Percent(-1) == "—", "Percent text is wrong");
        Expect(QualitySummary.Median(new List<int> { 5, 1, 3 }) == 3 && QualitySummary.Median(new List<int> { 4, 1 }) == 3 && QualitySummary.Median(new List<int>()) == -1, "Median is wrong");
        Expect(QualityStrip.Describe(s, QualitySummary.Buckets - 9).Contains("掉线或断网 1 次") && QualityStrip.Describe(s, 0).Contains("没有记录"), "Slot description is wrong");
    }

    private static DiagnosisSnapshot Diagnosis(params string[] states)
    {
        string[] details = Enumerable.Repeat("", 8).ToArray();
        details[4] = states[4] == "正常" ? "已配置 2 个 DNS" : "没有 DNS";
        return new DiagnosisSnapshot { States = states, Details = details };
    }

    private static void VerifyFixes()
    {
        string ok = "正常";
        Expect(NetworkFixes.Choose(Diagnosis(ok, ok, ok, ok, ok, ok, ok, ok), true, false) == null, "A repair was offered for a healthy network");
        Expect(NetworkFixes.Choose(Diagnosis(ok, "异常", "异常", "未检测", "未检测", "未检测", "未检测", "未检测"), true, false).Kind == NetworkFixes.WifiSettings, "Disconnected Wi-Fi did not point to Wi-Fi settings");
        NetworkFix renew = NetworkFixes.Choose(Diagnosis(ok, ok, "异常", "未检测", "未检测", "未检测", "未检测", "未检测"), true, false);
        Expect(renew.Kind == NetworkFixes.RenewIp && renew.NeedsAdmin, "Missing IP did not offer an elevated renew");
        Expect(NetworkFixes.Choose(Diagnosis(ok, ok, ok, ok, "无法判断", ok, ok, ok), false, false).Kind == NetworkFixes.RenewIp, "Missing DNS did not offer a renew");
        Expect(NetworkFixes.Choose(Diagnosis(ok, ok, ok, ok, ok, "需认证", ok, ok), true, true).Kind == NetworkFixes.Login, "Expired authentication did not offer a login");
        Expect(NetworkFixes.Choose(Diagnosis(ok, ok, ok, ok, ok, "无法判断", ok, ok), true, true).Kind == NetworkFixes.ProxySettings, "Proxy was not suspected");
        Expect(NetworkFixes.Choose(Diagnosis(ok, ok, ok, ok, ok, "无法判断", ok, ok), true, false) == null, "A repair was guessed without a cause");
        Expect(NetworkFixes.Choose(Diagnosis(ok, ok, ok, ok, ok, ok, ok, "需关注"), true, false).Kind == NetworkFixes.Monitor, "Unsteady gateway did not suggest monitoring");
        Expect(NetworkFixes.Choose(null, true, false) == null && NetworkFixes.Choose(new DiagnosisSnapshot { States = new string[3] }, true, false) == null, "Incomplete diagnosis was used");
        Expect(NetworkFixes.ValidAdapterName("WLAN") && NetworkFixes.ValidAdapterName("以太网 2"), "Normal connection names were rejected");
        Expect(!NetworkFixes.ValidAdapterName("a\" & calc") && !NetworkFixes.ValidAdapterName("") && !NetworkFixes.ValidAdapterName("WLAN*") && !NetworkFixes.ValidAdapterName(new string('x', 200)), "Unsafe connection names were accepted");
        Expect(NetworkFixes.RunLocal(new[] { "--fix", "format-disk", "WLAN" }) == 2 && NetworkFixes.RunLocal(new[] { "--fix", "renew-ip", "a\"b" }) == 2 && NetworkFixes.RunLocal(new[] { "--fix" }) == 2, "The elevated copy accepted an unknown action");
        Expect(NetworkFixes.Arguments(NetworkFixes.RenewIp, "WLAN") == "--fix renew-ip \"WLAN\"", "Elevated arguments are wrong");
    }

    private static void VerifyReport()
    {
        DateTime now = new DateTime(2026, 12, 23, 12, 0, 0, DateTimeKind.Local);
        var link = new LinkSnapshot { State = LinkState.Ready, AdapterName = "WLAN", Ip = "10.14.2.3", Gateway = "10.14.0.1", Mac = "AA-BB-CC-DD-EE-FF", Wireless = true };
        var wifi = new WifiStatus { Ssid = "USC-WiFi", Bssid = "c8:9f:1a:b4:19:0c", Quality = 90, Rssi = -50, Channel = 149, RxMbps = 866 };
        var diagnosis = new DiagnosisSnapshot { States = Enumerable.Repeat("正常", 8).ToArray(), Details = Enumerable.Repeat("a|b", 8).ToArray(), Summary = "8 项正常", Latency = "延迟  3 ms（网关）", Loss = "未响应  0/4 次" };
        var samples = new List<QualitySample> { new QualitySample { Ticks = now.AddMinutes(-5).ToUniversalTime().Ticks, GatewayMs = -1, PortalMs = -1, State = "down" } };
        var drops = new List<OutageRecord> { new OutageRecord { startUtc = now.AddHours(-2).ToUniversalTime().Ticks, endUtc = now.AddHours(-2).AddSeconds(40).ToUniversalTime().Ticks, autoRecovered = true } };
        string report = RepairReport.Build(now, "v0.11.0", link, wifi, diagnosis, QualitySummary.From(samples, now), drops);
        Expect(report.Contains("# 校园网问题报告") && report.Contains("10.14.2.3") && report.Contains("USC-WiFi") && report.Contains("5 GHz 信道 149"), "Report is missing the connection");
        Expect(!report.Contains("AA-BB-CC-DD-EE-FF") && !report.Contains("c8:9f:1a:b4:19:0c") && report.Contains("…19:0c"), "Report leaked the MAC address or the full BSSID");
        Expect(report.Contains("| 网络适配器 | 正常 | a/b |"), "Report table is not escaped");
        Expect(report.Contains("掉线或断网 1 次") && report.Contains("约 40 秒后恢复（自动重新认证）"), "Report is missing quality or drops");
        string empty = RepairReport.Build(now, "v0.11.0", null, null, null, null, null);
        Expect(empty.Contains("本次没有运行网络体检") && empty.Contains("没有记录") && empty.Contains("近 4 周没有检测到认证掉线"), "Empty report is wrong");
    }

    private static void Run(string[] args)
    {
        SetProcessDPIAware();
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        string output = Path.GetFullPath(args[0]);
        Directory.CreateDirectory(output);
        string data = Path.Combine(output, "isolated-data");
        Directory.CreateDirectory(data);
        foreach (string field in new[] { "Data", "Secret", "Log", "Settings", "RecoveryState", "MonitorStatus", "OutageHistory", "Startup" })
            typeof(AppPaths).GetField(field).SetValue(null, field == "Data" ? data : Path.Combine(data, field + ".json"));
        CredentialStore.Save("test-account", "test-password");
        string encrypted = File.ReadAllText(AppPaths.Secret);
        CredentialStore.SaveKeepingPassword("test-account");
        bool rejected = false;
        try { CredentialStore.SaveKeepingPassword("different-account"); }
        catch (InvalidOperationException) { rejected = true; }
        if (!rejected || File.ReadAllText(AppPaths.Secret) != encrypted) throw new Exception("Credential preservation failed");
        using (var window = new DashboardWindow(false))
        {
            window.ShowInTaskbar = false;
            window.StartPosition = FormStartPosition.Manual;
            window.Location = new Point(-20000, -20000);
            window.Show();
            Application.DoEvents();
            IntPtr handle = window.Handle;
            var pageMethod = typeof(DashboardWindow).GetMethod("ShowPage", BindingFlags.NonPublic | BindingFlags.Instance);
            string[] names = DashboardWindow.NavigationPages;
            foreach (int width in new[] { 1500, 1120, 1500 })
            {
                window.Size = UiScale.Sz(width, 1000);
                for (int i = 0; i < names.Length; i++)
                {
                    pageMethod.Invoke(window, new object[] { names[i] });
                    window.PerformLayout();
                    Application.DoEvents();
                    Panel panel = (Panel)typeof(DashboardWindow).GetField(i == 0 ? "home" : "otherPage", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(window);
                    if (panel.HorizontalScroll.Visible) throw new Exception("Horizontal overflow: " + names[i] + " " + width);
                    foreach (CardPanel card in panel.Controls.OfType<CardPanel>())
                    {
                        if (card.Right > panel.ClientSize.Width) throw new Exception("Card overflow: " + names[i]);
                        foreach (Control control in card.Controls)
                        {
                            // Labels may intentionally ellipsize, but actions and fields must remain fully reachable.
                            if ((control is Button || control is AntdUI.Button || control is TextBox || control is AntdUI.Input || control is ComboBox || control is ModernSwitch) &&
                                (control.Right > card.Width || control.Bottom > card.Height))
                                throw new Exception("Clipped action: " + names[i] + " " + control.Text + " window=" + width + " control=" + control.Bounds + " card=" + card.Bounds);
                        }
                    }
                    using (var bitmap = new Bitmap(window.Width, window.Height))
                    {
                        window.DrawToBitmap(bitmap, new Rectangle(Point.Empty, window.Size));
                        bitmap.Save(Path.Combine(output, width + "-" + i + ".png"));
                    }
                    if (panel.VerticalScroll.Visible)
                    {
                        panel.AutoScrollPosition = new Point(0, panel.AutoScrollMinSize.Height);
                        Application.DoEvents();
                        using (var bitmap = new Bitmap(window.Width, window.Height))
                        {
                            window.DrawToBitmap(bitmap, new Rectangle(Point.Empty, window.Size));
                            bitmap.Save(Path.Combine(output, width + "-" + i + "-bottom.png"));
                        }
                    }
                }
            }
            pageMethod.Invoke(window, new object[] { DashboardWindow.HomePage });
            AppSettings.Save(new SettingsRecord { priorityMode = "Smart", autoLogin = false });
            MonitorStatusStore.Publish("online", "test", 0);
            typeof(DashboardWindow).GetField("currentLinkState", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(window, LinkState.Ready);
            typeof(DashboardWindow).GetField("localPortal", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(window, PortalState.AuthenticationRequired);
            typeof(DashboardWindow).GetField("localObservedAt", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(window, DateTime.Now.AddMilliseconds(1));
            typeof(DashboardWindow).GetMethod("RefreshStatus", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(window, null);
            Label heading = (Label)typeof(DashboardWindow).GetField("statusTitle", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(window);
            if (heading.Text != "需要重新认证") throw new Exception("Fresh manual result was overridden by stale monitor status");
        }
        string tailPath = Path.Combine(data, "tail.log");
        File.WriteAllText(tailPath, new string('x', 100000) + "\r\n完整的中文行\r\n最后一行\r\n", System.Text.Encoding.UTF8);
        string[] tail = AppLog.ReadTail(tailPath, 64);
        if (tail.Length != 2 || tail[0] != "完整的中文行" || tail[1] != "最后一行") throw new Exception("Bounded UTF-8 log tail failed");
        if (!PortalProbe.ResolveHost("127.0.0.1").Any(x => x.Equals(System.Net.IPAddress.Loopback))) throw new Exception("IP literal resolution failed");
        using (var toggle = new ModernSwitch())
        {
            int count = 0;
            toggle.Changed += delegate { count++; };
            typeof(ModernSwitch).GetMethod("OnKeyDown", BindingFlags.NonPublic | BindingFlags.Instance)
                .Invoke(toggle, new object[] { new KeyEventArgs(Keys.Space) });
            if (!toggle.Value || count != 1) throw new Exception("Keyboard switch failed");
        }
        VerifyCloseAndNotices();
        VerifyOutageHistory(output);
        VerifyUpdates();
        VerifyCommandLine();
        VerifyQuality(output);
        VerifyFixes();
        VerifyReport();
        File.WriteAllText(Path.Combine(output, "verification.txt"), "PASS: window close keeps the monitor while keep-online is on; outage notices are not repeated.\r\nPASS: repair report (connection, checkup table, quality, drops; no MAC, BSSID tail only).\r\nPASS: one-click repair choice (Wi-Fi, renew IP elevated, login, proxy, monitoring; safe connection names only).\r\nPASS: network quality history (daily files, week retention, damaged lines) and its 24-hour slots and totals.\r\nPASS: command line (actions, page argument, status and login wording).\r\nPASS: update check (tag parsing, newer-only, no drafts or pre-releases, own release pages only, daily interval).\r\nPASS: outage history (one record per drop, sleep and crash handling, pruning) and its 4-week summary and heatmap.\r\nPASS:15 page/size layouts (5 pages x 3 widths), including scrolling; no horizontal overflow or clipped actions.\r\nPASS: credential reuse guard, original encrypted record preserved.\r\nPASS: Space key toggles switch once.\r\nPASS: fresh manual result overrides stale monitor status.\r\nPASS: bounded UTF-8 log tail and IP literal resolution.\r\nNo login, monitor or startup changes executed.\r\n");
    }
}
