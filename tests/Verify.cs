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
        Expect(OutageHeatmap.Shade(0, 3) == SurfaceColor.Pale && OutageHeatmap.Shade(3, 3).ToArgb() == SurfaceColor.Amber.ToArgb(), "Heatmap shading is wrong");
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
        foreach (string field in new[] { "Data", "Secret", "Log", "Settings", "RecoveryState", "MonitorStatus", "Startup" })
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
        File.WriteAllText(Path.Combine(output, "verification.txt"), "PASS: window close keeps the monitor while keep-online is on; outage notices are not repeated.\r\nPASS: outage history (one record per drop, sleep and crash handling, pruning) and its 4-week summary and heatmap.\r\nPASS:12 page/size layouts (4 pages x 3 widths), including scrolling; no horizontal overflow or clipped actions.\r\nPASS: credential reuse guard, original encrypted record preserved.\r\nPASS: Space key toggles switch once.\r\nPASS: fresh manual result overrides stale monitor status.\r\nPASS: bounded UTF-8 log tail and IP literal resolution.\r\nNo login, monitor or startup changes executed.\r\n");
    }
}
