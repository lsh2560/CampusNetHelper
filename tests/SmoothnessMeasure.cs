using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

// How long a page switch and one scroll frame really take, measured on a real window
// kept behind the others. Isolated data, no login, no monitor.
internal static class SmoothnessMeasure
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static T Field<T>(object owner, string name) { return (T)owner.GetType().GetField(name, Private).GetValue(owner); }
    private static object Call(object owner, string name, params object[] args) { return owner.GetType().GetMethod(name, Private).Invoke(owner, args); }
    private static IEnumerable<Control> All(Control parent) { foreach (Control c in parent.Controls) { yield return c; foreach (Control d in All(c)) yield return d; } }
    private static void Pump(int ms) { var w = Stopwatch.StartNew(); do { Application.DoEvents(); Thread.Sleep(1); } while (w.ElapsedMilliseconds < ms); }
    [DllImport("user32.dll")] private static extern bool RedrawWindow(IntPtr hwnd, IntPtr rect, IntPtr region, int flags);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hgt, uint flags);
    [DllImport("user32.dll")] private static extern bool SetProcessDPIAware();
    private static void Flush(Control c) { RedrawWindow(c.Handle, IntPtr.Zero, IntPtr.Zero, 0x0180); }
    private static double Ms(Stopwatch w) { return w.Elapsed.TotalMilliseconds; }
    private static string Stats(List<double> v) { v.Sort(); return String.Format("median {0,6:0.0}  p95 {1,6:0.0}  max {2,6:0.0} ms", v[v.Count / 2], v[(int)(v.Count * .95)], v[v.Count - 1]); }

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr target, int x, int y, int width, int height, IntPtr source, int sx, int sy, int operation);
    // With CAPTUREBLT, so translucent layers are part of the picture.
    private static void CopyScreen(Bitmap b, Rectangle area)
    {
        IntPtr screen = GetDC(IntPtr.Zero);
        using (Graphics g = Graphics.FromImage(b)) { IntPtr dc = g.GetHdc(); BitBlt(dc, 0, 0, area.Width, area.Height, screen, area.X, area.Y, 0x40CC0020); g.ReleaseHdc(dc); }
        ReleaseDC(IntPtr.Zero, screen);
    }
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
    private static Bitmap Shot(Control c)
    {
        var b = new Bitmap(c.Width, c.Height); using (Graphics g = Graphics.FromImage(b)) { IntPtr dc = g.GetHdc(); PrintWindow(c.Handle, dc, 2); g.ReleaseHdc(dc); } return b;
    }
    private static int Different(Bitmap a, Bitmap b, out Rectangle where)
    {
        int n = 0, l = a.Width, t = a.Height, r = 0, d = 0;
        for (int y = 0; y < a.Height; y += 1) for (int x = 0; x < a.Width; x += 2)
        {
            Color p = a.GetPixel(x, y), q = b.GetPixel(x, y);
            if (Math.Abs(p.R - q.R) + Math.Abs(p.G - q.G) + Math.Abs(p.B - q.B) > 12) { n++; l = Math.Min(l, x); t = Math.Min(t, y); r = Math.Max(r, x); d = Math.Max(d, y); }
        }
        where = n == 0 ? Rectangle.Empty : Rectangle.FromLTRB(l, t, r, d); return n;
    }

    // Real gliding driven by the frame clock, the way the wheel does it.
    private static void Glide(DashboardWindow w, string[] pages, string output)
    {
        var router = Field<WheelRouter>(w, "wheel");
        Console.WriteLine("\nwheel glide on the real frame clock (8 notches down, 8 up)");
        foreach (string page in pages)
        {
            if (page == DashboardWindow.ToolsPage) continue;
            Call(w, "ShowPage", page); Pump(400);
            Panel panel = page == DashboardWindow.HomePage ? Field<Panel>(w, "home") : Field<Panel>(w, "otherPage"); SmoothScroll glide = router.For(panel);
            if (glide.Range <= 0) continue;
            var beats = new List<double>(); double beat = -1; var beatClock = Stopwatch.StartNew();
            // Every frame the clock delivers while the page is moving, whether or not it moved a whole pixel.
            Action tick = delegate { double n = beatClock.Elapsed.TotalMilliseconds; if (beat >= 0 && glide.Gliding) beats.Add(n - beat); beat = glide.Gliding ? n : -1; };
            FrameClock.Start(tick);
            var gaps = new List<double>(); int last = panel.AutoScrollPosition.Y; var clock = Stopwatch.StartNew(); double at = -1;
            for (int notch = 0; notch < 16; notch++)
            {
                router.Route(panel, notch < 8 ? -120 : 120);
                var part = Stopwatch.StartNew();
                while (part.ElapsedMilliseconds < 90)
                {
                    Application.DoEvents();
                    if (panel.AutoScrollPosition.Y != last) { last = panel.AutoScrollPosition.Y; double now = clock.Elapsed.TotalMilliseconds; if (at >= 0) gaps.Add(now - at); at = now; }
                    if (!glide.Gliding) at = -1;   // resting at the end of the page is not a dropped frame
                    Thread.Sleep(0);
                }
                if (notch == 7) { Pump(500); at = -1; }
            }
            Pump(400);
            FrameClock.Stop(tick);
            beats.Sort();
            Console.WriteLine("  {0,-8} {1,5:0} frames/s  p95 {2,5:0.0} ms  worst {3,5:0.0} ms  over 16.7 ms: {4} of {5}   (longest wait for a whole pixel {6:0.0} ms)", page, 1000 / beats.Average(), beats[(int)(beats.Count * .95)], beats[beats.Count - 1], beats.Count(x => x > 16.7), beats.Count, gaps.Max());
            panel.AutoScrollPosition = Point.Empty; Flush(panel); router.Route(panel, -360); Pump(500);
            using (Bitmap moved = Shot(w)) { RedrawWindow(w.Handle, IntPtr.Zero, IntPtr.Zero, 0x0185); Pump(60);
                using (Bitmap fresh = Shot(w)) { Rectangle where; int n = Different(moved, fresh, out where); Console.WriteLine("           after scrolling, pixels that a full repaint would change: {0} {1}", n, n == 0 ? "" : where.ToString()); if (n > 0) { moved.Save(Path.Combine(output, "moved.png")); fresh.Save(Path.Combine(output, "fresh.png")); } } }
            panel.AutoScrollPosition = Point.Empty;
        }
        Call(w, "ShowPage", pages[0]); Pump(400); Call(w, "ShowPage", pages[1]); Pump(45); using (Bitmap b = Shot(w)) b.Save(Path.Combine(output, "fade.png")); Pump(300);
        using (Bitmap b = Shot(w)) b.Save(Path.Combine(output, "faded.png"));
        Console.WriteLine("fade finished, clock idle: " + (FrameClock.Clients == 0));
    }

    [STAThread] private static void Main(string[] args)
    {
        SetProcessDPIAware();
        string output = Path.GetFullPath(args.Length > 0 ? args[0] : "output"); string data = Path.Combine(output, "smooth-data"); Directory.CreateDirectory(data);
        foreach (string name in new[] { "Data", "Secret", "Settings", "Log", "Startup", "RecoveryState", "MonitorStatus", "OutageHistory" })
            typeof(AppPaths).GetField(name).SetValue(null, name == "Data" ? data : Path.Combine(data, name + ".json"));
        SchoolStore.Save(SchoolPresets.Usc());
        AppSettings.Save(new SettingsRecord { autoLogin = false, priorityMode = "Off" });
        Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        UiTheme.Apply(args.Contains("dark"));
        var watch = Stopwatch.StartNew();
        using (var w = new DashboardWindow(false))
        {
            Console.WriteLine("build window     {0,7:0.0} ms", Ms(watch));
            w.StartPosition = FormStartPosition.Manual; w.Location = new Point(60, 60); w.Size = UiScale.Sz(1280, 820);
            watch.Restart(); w.Show(); SetWindowPos(w.Handle, new IntPtr(1), 0, 0, 0, 0, 0x0013); Pump(600);
            string[] pages = DashboardWindow.NavigationPages.Concat(new[] { DashboardWindow.SchoolPage, DashboardWindow.ToolsPage }).ToArray();
            Console.WriteLine("\nfirst visit");
            foreach (string page in pages.Skip(1))
            {
                watch.Restart(); Call(w, "ShowPage", page); double ready = Ms(watch); Flush(w); double painted = Ms(watch); Pump(250);
                Console.WriteLine("  {0,-8} ready {1,6:0.0}  painted {2,6:0.0} ms", page, ready, painted);
            }
            Console.WriteLine("\nrepeat visit");
            foreach (string page in pages)
            {
                var total = new List<double>(); var logic = new List<double>();
                for (int i = 0; i < 6; i++)
                {
                    Call(w, "ShowPage", page == pages[0] ? pages[1] : pages[0]); Flush(w); Pump(30);
                    watch.Restart(); Call(w, "ShowPage", page); logic.Add(Ms(watch)); Flush(w); total.Add(Ms(watch)); Pump(30);
                }
                logic.Sort();
                Console.WriteLine("  {0,-8} logic {1,6:0.0}  shown {2}", page, logic[3], Stats(total));
            }
            Console.WriteLine("\nscroll, one 24 px frame");
            foreach (string page in pages)
            {
                Call(w, "ShowPage", page); Flush(w); Pump(260);
                var scroll = page == DashboardWindow.HomePage ? Field<Panel>(w, "home") : page == DashboardWindow.ToolsPage ? null : Field<Panel>(w, "otherPage");
                if (scroll == null) continue;
                int range = scroll.DisplayRectangle.Height - scroll.ClientSize.Height;
                if (range <= 0) { Console.WriteLine("  {0,-8} does not scroll", page); continue; }
                var frames = new List<double>();
                for (int pass = 0; pass < 2; pass++)
                    for (int y = 0; y <= range; y += 24)
                    {
                        watch.Restart(); SmoothScroll.MoveTo(scroll, pass == 0 ? y : range - y); Flush(scroll); frames.Add(Ms(watch));
                    }
                scroll.AutoScrollPosition = Point.Empty; Flush(scroll);
                Console.WriteLine("  {0,-8} {1}  ({2} controls, range {3})", page, Stats(frames), All(scroll).Count(), range);
            }
            if (args.Contains("types"))
                foreach (string page in new[] { pages[0], pages[1], pages[3] })
                {
                    Call(w, "ShowPage", page); Pump(200); Panel root = page == pages[0] ? Field<Panel>(w, "home") : Field<Panel>(w, "otherPage");
                    Console.WriteLine("\nfull repaint by control on " + page);
                    var cost = new Dictionary<string, List<double>>();
                    foreach (Control c in new[] { (Control)root }.Concat(All(root)).Where(c => c.Visible))
                    {
                        RedrawWindow(c.Handle, IntPtr.Zero, IntPtr.Zero, 0x0145); // warm: this control only
                        watch.Restart(); RedrawWindow(c.Handle, IntPtr.Zero, IntPtr.Zero, 0x0145); double ms = Ms(watch);
                        string key = c.GetType().Name + (c is CardPanel || c is Panel ? "/" + c.Name : ""); List<double> list;
                        if (!cost.TryGetValue(key, out list)) cost[key] = list = new List<double>(); list.Add(ms);
                    }
                    foreach (var item in cost.OrderByDescending(k => k.Value.Sum()).Take(14)) Console.WriteLine("  {0,-34} x{1,-3} total {2,6:0.0} ms", item.Key, item.Value.Count, item.Value.Sum());
                }
            if (args.Contains("fade"))
            {
                // Only the test window's own rectangle is copied from the screen.
                SetWindowPos(w.Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0013); Pump(200);
                Call(w, "ShowPage", pages[1]); Pump(300);
                for (int k = 0; k < 2; k++)
                {
                    var stages = new List<Bitmap>(); var clock = Stopwatch.StartNew(); var at = new List<string>();
                    Call(w, "ShowPage", pages[k == 0 ? 0 : 3]);
                    at.Add("ready " + Ms(clock).ToString("0"));
                    while (Ms(clock) < 260) { Pump(12); at.Add(Ms(clock).ToString("0")); var b = new Bitmap(w.Width, w.Height); CopyScreen(b, w.Bounds); stages.Add(b); }
                    Console.WriteLine("fade " + k + ": " + String.Join(" ", at.ToArray()));
                    for (int i = 0; i < stages.Count; i++) stages[i].Save(Path.Combine(output, "stage-" + k + "-" + i + ".png"));
                }
                SetWindowPos(w.Handle, new IntPtr(-2), 0, 0, 0, 0, 0x0013);
            }
            if (args.Contains("glide")) Glide(w, pages, output);
            if (args.Contains("split"))
            {
                var cover = new List<double>(); var flush = new List<double>(); var whole = new List<double>();
                for (int i = 0; i < 12; i++)
                {
                    Call(w, "ShowPage", pages[i % 2 == 0 ? 3 : 0]); Pump(220);
                    Control host = Field<Panel>(w, "content"), active = i % 2 == 0 ? (Control)Field<Panel>(w, "otherPage") : Field<Panel>(w, "home");
                    watch.Restart(); PagePicture.Show(host, active, active.Location); cover.Add(Ms(watch)); Flush(w);
                    watch.Restart(); active.Invalidate(true); UiPaintBatch.FlushPending(active); flush.Add(Ms(watch));
                    watch.Restart(); Call(w, "ShowPage", pages[i % 2 == 0 ? 0 : 3]); whole.Add(Ms(watch)); Pump(220);
                }
                var wait = new List<double>(); for (int i = 0; i < 40; i++) { Pump(7); watch.Restart(); DwmFlush(); wait.Add(Ms(watch)); }
                Console.WriteLine("\nwait for display  " + Stats(wait));
                Console.WriteLine("\nswitch, whole    " + Stats(whole)); Console.WriteLine("  draw + show    " + Stats(cover)); Console.WriteLine("  paint one page " + Stats(flush));
                var enabled = new List<double>(); var arrange = new List<double>(); var place = new List<double>(); var menu = new List<double>();
                for (int i = 0; i < 10; i++)
                {
                    Call(w, "ShowPage", pages[i % 2 == 0 ? 3 : 0]); Flush(w); Pump(20);
                    Panel page = Field<Panel>(w, "otherPage");
                    watch.Restart(); page.Enabled = !page.Enabled; page.Enabled = !page.Enabled; enabled.Add(Ms(watch) / 2);
                    typeof(DashboardWindow).GetField("arrangedPage", Private).SetValue(w, null);
                    watch.Restart(); Call(w, "ArrangePages"); arrange.Add(Ms(watch));
                    watch.Restart(); Call(w, "PlaceActivePage"); place.Add(Ms(watch));
                    watch.Restart(); Field<AnimatedNavigationMenu>(w, "navigation").SelectIndex(i % 5, false); menu.Add(Ms(watch)); Flush(w); Pump(20);
                }
                Console.WriteLine("\nenable one page  " + Stats(enabled)); Console.WriteLine("arrange          " + Stats(arrange)); Console.WriteLine("place (no change)" + Stats(place)); Console.WriteLine("menu select      " + Stats(menu));
            }
            if (args.Contains("live"))
            {
                Console.WriteLine("\nregular refresh work on the window thread");
                var random = new Random(3);
                for (DateTime t = DateTime.UtcNow.AddHours(-24); t < DateTime.UtcNow; t = t.AddSeconds(45))
                    QualityHistory.Append(AppPaths.Quality, new QualitySample { Ticks = t.Ticks, GatewayMs = 2 + random.Next(6), PortalMs = 120 + random.Next(90), State = QualitySample.Ok });
                File.WriteAllLines(AppPaths.Log, Enumerable.Range(0, 1500).Select(i => DateTime.Now.AddMinutes(i - 1500).ToString("yyyy-MM-dd HH:mm:ss") + " 校园网认证在线").ToArray());
                Call(w, "ShowPage", pages[0]); Pump(200);
                typeof(DashboardWindow).GetField("linkWireless", Private).SetValue(w, true);
                var monitor = new NetworkSpeedMonitor();
                var work = new Dictionary<string, Action> {
                    { "speed (every 1 s)", delegate { monitor.Read(); } }, { "status (every 1 s)", delegate { Call(w, "RefreshStatus"); } },
                    { "Wi-Fi (every 2 s)", delegate { Call(w, "RefreshWifi"); } }, { "network (every 5 s)", delegate { Call(w, "RefreshNetworkDetails"); } },
                    { "events (every 10 s)", delegate { Call(w, "RefreshRecentEvents"); } }, { "quality (10 s, and on every visit home)", delegate { Call(w, "RefreshQualityCard", true); } },
                    { "drops (10 s, and on every visit home)", delegate { Call(w, "RefreshOutageCard", true); } } };
                foreach (var item in work) { var times = new List<double>(); for (int i = 0; i < 8; i++) { watch.Restart(); item.Value(); times.Add(Ms(watch)); Pump(10); } Console.WriteLine("  {0,-42} {1}", item.Key, Stats(times)); }
            }
            w.Close();
        }
    }
}
