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

// Uses the window like a person would and looks at every frame that reached the screen.
// A frame may show the picture before, the picture after, or a clean mix of the two.
// Anything else is a flash. Isolated data, no login, no monitor. Needs a real desktop.
// Args: output directory, then any of: dark, large (maximised size), save (keep odd frames),
// live (the numbers of a running program: network speed, Wi-Fi, history; still no monitor),
// cold (every page is opened before it could be put together ahead of time).
internal static class FlickerVerify
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private const int Allowed = 24;      // colour steps that nobody can see in passing
    private static int Enough = 60;      // sampled points before a frame counts as a flash
    private static int scenes, flashes, unseen;
    private static bool save, live; private static string shots;
    private static ScreenRecorder screen; private static byte[] before;
    private static Rectangle answering;   // the control being used: it may change before the rest

    private static T Field<T>(object owner, string name) { return (T)owner.GetType().GetField(name, Private).GetValue(owner); }
    private static object Call(object owner, string name, params object[] args) { return owner.GetType().GetMethod(name, Private).Invoke(owner, args); }
    private static void Pump(int ms) { var w = Stopwatch.StartNew(); do { Application.DoEvents(); Thread.Sleep(1); } while (w.ElapsedMilliseconds < ms); }
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hgt, uint flags);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr h, int m, IntPtr w, IntPtr l);

    private static void Click(Control c, Point p)
    {
        IntPtr at = new IntPtr((p.Y << 16) | (p.X & 0xFFFF));
        PostMessage(c.Handle, 0x0200, IntPtr.Zero, at); PostMessage(c.Handle, 0x0201, new IntPtr(1), at); PostMessage(c.Handle, 0x0202, IntPtr.Zero, at);
    }
    private static Rectangle Row(AnimatedNavigationMenu menu, int i)
    { return (Rectangle)typeof(AntdUI.MenuItem).GetProperty("rect", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).GetValue(menu.Items[i], null); }
    private static void Open(DashboardWindow w, string page)
    {
        if (page == DashboardWindow.SchoolPage) { Control chip = Field<Control>(w, "schoolChip"); Click(chip, new Point(chip.Width / 2, chip.Height / 2)); return; }
        var menu = Field<AnimatedNavigationMenu>(w, "navigation"); int i = Array.IndexOf(DashboardWindow.NavigationPages, page);
        if (i < 0) { Call(w, "ShowPage", page); return; }
        Rectangle row = Row(menu, i); Click(menu, new Point(row.Left + row.Width / 2, row.Top + row.Height / 2));
    }

    // How much of the new picture is visible, and how many points fit neither picture nor the mix.
    private static int Odd(byte[] f, byte[] a, byte[] b, Rectangle part, out double mix)
    {
        double num = 0, den = 0; int width = screen.Width;
        for (int y = part.Top; y < part.Bottom; y++) for (int i = (y * width + part.Left) * 4, e = i + part.Width * 4; i < e; i += 4)
        {
            if (answering.Contains(i / 4 % width, y)) continue;
            for (int c = 0; c < 3; c++) { double d = b[i + c] - a[i + c]; num += d * (f[i + c] - a[i + c]); den += d * d; }
        }
        mix = den == 0 ? 1 : Math.Max(0, Math.Min(1, num / den)); int odd = 0;
        for (int y = part.Top; y < part.Bottom; y++) for (int i = (y * width + part.Left) * 4, e = i + part.Width * 4; i < e; i += 4)
        {
            if (answering.Contains(i / 4 % width, y)) continue;
            for (int c = 0; c < 3; c++) if (Math.Abs(f[i + c] - (a[i + c] + mix * (b[i + c] - a[i + c]))) > Allowed) { odd++; break; }
        }
        return odd;
    }
    // The sidebar: colours may fade from one to the other at their own pace. The moving mark is left out.
    private static int OddSide(byte[] f, byte[] a, byte[] b, Rectangle part, Rectangle mark)
    {
        int odd = 0, width = screen.Width;
        for (int y = part.Top; y < part.Bottom; y++) for (int x = part.Left; x < part.Right; x++)
        {
            if (mark.Contains(x, y)) continue; int i = (y * width + x) * 4;
            for (int c = 0; c < 3; c++) if (f[i + c] < Math.Min(a[i + c], b[i + c]) - Allowed || f[i + c] > Math.Max(a[i + c], b[i + c]) + Allowed) { odd++; break; }
        }
        return odd;
    }

    private static void Scene(DashboardWindow w, string name, int wait, Action action) { Scene(name, wait, action, SidebarOf(w)); }
    private static int SidebarOf(DashboardWindow w) { return (Field<Panel>(w, "content").Left + UiScale.Px(4)) / ScreenRecorder.Step; }
    private static void Scene(string name, int wait, Action action, int left)
    {
        screen.Begin(); long start = Stopwatch.GetTimestamp(); action(); Pump(wait);
        ScreenRecorder.Frame[] frames = screen.End(); scenes++;
        if (frames.Length == 0) { Console.WriteLine("{0}：画面没有变化 {1}", name, screen.Problem); return; }
        byte[] after = frames[frames.Length - 1].Pixels; int bad = 0, worst = 0, side = 0, lost = frames.Skip(1).Sum(f => f.Skipped); double changed = -1, done = -1; var line = new List<string>();
        // The outermost pixel is the frame Windows draws around every window.
        var page = new Rectangle(Math.Max(1, left), 1, screen.Width - Math.Max(1, left) - 1, screen.Height - 2); var bar = new Rectangle(0, 0, left, screen.Height); var mark = new Rectangle(0, 0, UiScale.Px(28) / ScreenRecorder.Step, screen.Height);
        foreach (ScreenRecorder.Frame f in frames)
        {
            double ms = (f.Ticks - start) * 1000.0 / Stopwatch.Frequency, mix; int odd = Odd(f.Pixels, before, after, page, out mix), oddSide = left > 0 ? OddSide(f.Pixels, before, after, bar, mark) : 0;
            if (changed < 0 && (mix > .02 && !Same(before, after) || odd > Enough)) changed = ms;
            if (mix <= .98 || odd > Enough) done = -1; else if (done < 0) done = ms;
            worst = Math.Max(worst, odd); side = Math.Max(side, oddSide);
            if (odd > Enough || oddSide > 12) { bad++; if (save && bad <= 10) screen.Save(f.Pixels, Path.Combine(shots, scenes.ToString("00") + "-" + ms.ToString("0000") + "ms.png")); }
            if (save) line.Add(ms.ToString("0") + ":" + (mix * 100).ToString("0") + "%" + (odd > Enough ? "!" + odd : "") + (oddSide > 12 ? "s" + oddSide : ""));
        }
        if (live) { int back = Back(frames, left); if (back > 12) { bad++; worst = Math.Max(worst, back); } }
        unseen += lost; if (bad > 0) flashes++;
        if (save && bad > 0) { screen.Save(before, Path.Combine(shots, scenes.ToString("00") + "-a-before.png")); screen.Save(after, Path.Combine(shots, scenes.ToString("00") + "-z-after.png")); }
        Console.WriteLine("{0}：{1}开始变 {2:0} ms，变完 {3:0} ms，共 {4} 帧，漏看 {5} 帧", name, bad == 0 ? "" : "闪了 " + bad + " 帧（页面最多 " + worst + " 点，侧栏 " + side + " 点），", changed, done, frames.Length, lost);
        if (save && bad > 0) Console.WriteLine("      " + String.Join(" ", line.ToArray()));
        before = (byte[])after.Clone();
    }
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
    // What the window looks like when it rests at the present scroll position.
    private static byte[] Rest(DashboardWindow w)
    {
        var p = new byte[screen.Width * screen.Height * 4];
        using (var b = new Bitmap(w.Width, w.Height, System.Drawing.Imaging.PixelFormat.Format32bppRgb))
        {
            using (Graphics g = Graphics.FromImage(b)) { IntPtr dc = g.GetHdc(); PrintWindow(w.Handle, dc, 2); g.ReleaseHdc(dc); }
            var d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), System.Drawing.Imaging.ImageLockMode.ReadOnly, b.PixelFormat); var row = new byte[d.Stride]; int at = 0;
            for (int y = 0; y < screen.Height; y++) { Marshal.Copy(new IntPtr(d.Scan0.ToInt64() + (long)y * ScreenRecorder.Step * d.Stride), row, 0, row.Length); for (int x = 0; x < screen.Width; x++) for (int c = 0; c < 4; c++) p[at++] = row[x * ScreenRecorder.Step * 4 + c]; }
            b.UnlockBits(d);
        }
        return p;
    }
    // Every frame of a wheel glide must be the page as it looks at one of the positions it
    // passed at that moment: no strip that is still empty or still shows what was there before.
    [StructLayout(LayoutKind.Sequential)] private struct ScrollInfo { public int Size, Mask, Min, Max, Page, Pos, Track; }
    [DllImport("user32.dll")] private static extern int SetScrollInfo(IntPtr h, int bar, ref ScrollInfo info, bool redraw);
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr h, int m, IntPtr w, IntPtr l);
    private static void Wheel(DashboardWindow w, string page) { Travel(w, page, false); }
    // What the page is told while the thumb of its scrollbar is dragged. The real pointer
    // is left alone.
    private static void Drag(DashboardWindow w, string page) { Travel(w, page, true); }
    private static void Travel(DashboardWindow w, string page, bool drag)
    {
        Panel panel = page == DashboardWindow.HomePage ? Field<Panel>(w, "home") : Field<Panel>(w, "otherPage"); var router = Field<WheelRouter>(w, "wheel"); SmoothScroll glide = router.For(panel);
        if (glide.Range <= 0) return;
        var steps = new List<KeyValuePair<long, int>>(); int last = 0; steps.Add(new KeyValuePair<long, int>(0, 0));
        Action note = delegate { int y = -panel.AutoScrollPosition.Y; if (y != last) { last = y; steps.Add(new KeyValuePair<long, int>(Stopwatch.GetTimestamp(), y)); } };
        screen.Begin();
        if (drag)
        {
            for (int i = 1; i <= 40; i++)
            {
                var info = new ScrollInfo { Size = 28, Mask = 4, Pos = Math.Min(glide.Range, i * UiScale.Px(7)) }; SetScrollInfo(panel.Handle, 1, ref info, true);
                SendMessage(panel.Handle, 0x0115, new IntPtr(5), IntPtr.Zero); note(); Pump(8);
            }
        }
        else { router.Route(panel, -120); FrameClock.Start(note); Pump(60); router.Route(panel, -120); Pump(60); router.Route(panel, -120); Pump(330); FrameClock.Stop(note); }
        ScreenRecorder.Frame[] frames = screen.End().Take(70).ToArray(); int left = SidebarOf(w), bad = 0, worst = 0, split = 0; string where = "";
        var truth = new Dictionary<int, byte[]>(); long tick = Stopwatch.Frequency / 1000; scenes++;
        foreach (ScreenRecorder.Frame f in frames)
        {
            int best = Int32.MaxValue; string at = ""; byte[] marked = null; int[] fewest = null;
            foreach (int y in steps.Where((s, i) => s.Key <= f.Ticks + 3 * tick && (i + 1 >= steps.Count || steps[i + 1].Key >= f.Ticks - 14 * tick)).Select(s => s.Value).Distinct())
            {
                byte[] t; if (!truth.TryGetValue(y, out t)) { panel.AutoScrollPosition = new Point(0, y); UiPaintBatch.FlushPending(panel); truth[y] = t = Rest(w); }
                int odd = 0, top = screen.Height, bottom = 0; var rows = new int[screen.Height]; byte[] m = save ? (byte[])f.Pixels.Clone() : null;
                for (int r = 1; r < screen.Height - 1; r++) for (int x = left; x < screen.Width - (drag ? 2 + SystemInformation.VerticalScrollBarWidth / ScreenRecorder.Step : 1); x++) { int i = (r * screen.Width + x) * 4; if (Math.Abs(f.Pixels[i] - t[i]) > Allowed || Math.Abs(f.Pixels[i + 1] - t[i + 1]) > Allowed || Math.Abs(f.Pixels[i + 2] - t[i + 2]) > Allowed) { odd++; rows[r]++; top = Math.Min(top, r); bottom = Math.Max(bottom, r); if (m != null) { m[i] = 0; m[i + 1] = 0; m[i + 2] = 255; } } }
                fewest = fewest == null ? rows : fewest.Select((n, r) => Math.Min(n, rows[r])).ToArray();
                if (odd < best) { best = odd; marked = m; at = "行 " + top * ScreenRecorder.Step + "–" + bottom * ScreenRecorder.Step; }
            }
            if (best == Int32.MaxValue) continue;
            // The display took its picture while the copy was under way: the upper part is one
            // step ahead of the lower. Both parts are complete; it lasts a single frame.
            if (best > Enough && fewest.Sum() <= Enough) { split++; continue; }
            if (best > worst) { worst = best; where = at; }
            if (best > Enough) { bad++; if (save && bad <= 6) screen.Save(marked, Path.Combine(shots, scenes.ToString("00") + "-wheel" + bad + ".png")); }
        }
        panel.AutoScrollPosition = Point.Empty;
        // While the bar is dragged Windows moves the page itself; a late edge is known there.
        if (drag) { scenes--; Console.WriteLine("拖动滚动条 " + page + "：共 " + frames.Length + " 帧，" + bad + " 帧边缘晚画，最多 " + worst + " 点" + (worst > 0 ? "（" + where + "）" : "")); return; }
        if (bad > 0) flashes++;
        Console.WriteLine("滚动 " + page + "：" + (bad == 0 ? "" : "有问题 " + bad + " 帧，") + "共 " + frames.Length + " 帧，最多 " + worst + " 点" + (worst > 0 ? "（" + where + "）" : "") + (split > 0 ? "，另有 " + split + " 帧上下两半差一步" : ""));
    }
    // Nobody touches anything: numbers may change, but nothing may go away and come back.
    private static void Rests(string name, int ms)
    {
        screen.Begin(); Pump(ms); ScreenRecorder.Frame[] f = screen.End(); int back = Back(f, 0), worst = back; scenes++; if (back > 12) flashes++;
        Console.WriteLine("停在 " + name + "：" + (back > 12 ? "闪了，" : "") + "共 " + f.Length + " 帧，消失又回来的最多 " + worst + " 点");
    }
    private static int Back(ScreenRecorder.Frame[] f, int left)
    {
        int worst = 0;
        for (int i = 1; i + 1 < f.Length; i++) for (int j = i + 1; j < f.Length && f[j].Ticks - f[i].Ticks < Stopwatch.Frequency / 4; j++)
        {
            byte[] a = f[i - 1].Pixels, b = f[i].Pixels, c = f[j].Pixels; int n = 0;
            for (int k = 0; k < a.Length; k += 4) if (k / 4 % screen.Width >= left && (Math.Abs(b[k] - a[k]) > Allowed || Math.Abs(b[k + 1] - a[k + 1]) > Allowed || Math.Abs(b[k + 2] - a[k + 2]) > Allowed) && Math.Abs(c[k] - a[k]) < 6 && Math.Abs(c[k + 1] - a[k + 1]) < 6 && Math.Abs(c[k + 2] - a[k + 2]) < 6) n++;
            if (n > worst) { worst = n; if (save && n > 12) { screen.Save(a, Path.Combine(shots, scenes.ToString("00") + "-back-1.png")); screen.Save(b, Path.Combine(shots, scenes.ToString("00") + "-back-2.png")); screen.Save(c, Path.Combine(shots, scenes.ToString("00") + "-back-3.png")); } }
        }
        return worst;
    }
    // The same updates as in the running program, without its monitor and its signals to
    // other copies: a day of history, a log, and a tick every second.
    private static void Live(DashboardWindow w, bool on)
    {
        typeof(DashboardWindow).GetField("startLiveServices", Private).SetValue(w, on); var timer = Field<System.Windows.Forms.Timer>(w, "liveTimer");
        if (!on) { timer.Stop(); return; }
        var random = new Random(3);
        for (DateTime t = DateTime.UtcNow.AddHours(-24); t < DateTime.UtcNow; t = t.AddSeconds(45)) QualityHistory.Append(AppPaths.Quality, new QualitySample { Ticks = t.Ticks, GatewayMs = 2 + random.Next(6), PortalMs = 120 + random.Next(90), State = QualitySample.Ok });
        File.WriteAllLines(AppPaths.Log, Enumerable.Range(0, 1500).Select(i => DateTime.Now.AddMinutes(i - 1500).ToString("yyyy-MM-dd HH:mm:ss") + " 校园网认证在线").ToArray());
        timer.Start(); Call(w, "LiveTick", w, EventArgs.Empty);
    }
    private static void LiveRound(DashboardWindow w, string[] route)
    {
        Live(w, true); live = true; Enough = 200;   // a number that changes on its own is about 70 points
        try
        {
            Pump(1500); while (w.WarmNextPage()) Pump(25); Pump(300); string from = DashboardWindow.HomePage; var rested = new HashSet<string>();
            foreach (string page in route)
            {
                string to = page; Look(w);
                Scene(w, "数据在刷新，" + from + " → " + page, 450, delegate { Open(w, to); }); from = page;
                if (Array.IndexOf(route, page) == route.ToList().FindIndex(p => p == page) && !rested.Contains(page)) { rested.Add(page); Rests(page, page == DashboardWindow.HomePage ? 12000 : 2300); }   // home reads its history every 10 s
            }
        }
        finally { Live(w, false); }
    }
    private static bool Same(byte[] a, byte[] b) { for (int i = 0; i < a.Length; i += 4) if (Math.Abs(a[i] - b[i]) > Allowed) return false; return true; }
    private static bool Look(DashboardWindow w)
    {
        screen.Begin(); w.Invalidate(true); Pump(250); ScreenRecorder.Frame[] f = screen.End();
        if (f.Length == 0) return false; before = (byte[])f[f.Length - 1].Pixels.Clone(); return true;
    }
    private static DashboardWindow Show(Rectangle place, string page)
    {
        var w = new DashboardWindow(false); if (place.IsEmpty) w.RestorePlacement(); else { w.StartPosition = FormStartPosition.Manual; w.Bounds = place; }
        w.RequestPage(page); w.Show(); SetWindowPos(w.Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0013); return w;
    }

    [STAThread] private static int Main(string[] args)
    {
        string output = Path.GetFullPath(args.Length > 0 ? args[0] : "output"), data = Path.Combine(output, "flicker-data"); shots = Path.Combine(output, "flicker"); Directory.CreateDirectory(data); Directory.CreateDirectory(shots);
        save = args.Contains("save"); if (save) foreach (string old in Directory.GetFiles(shots, "*.png")) File.Delete(old);
        foreach (string name in new[] { "Data", "Secret", "Settings", "Log", "Startup", "RecoveryState", "MonitorStatus", "OutageHistory" })
            typeof(AppPaths).GetField(name).SetValue(null, name == "Data" ? data : Path.Combine(data, name + ".json"));
        SchoolStore.Save(SchoolPresets.Usc()); bool dark = args.Contains("dark"); AppSettings.Save(new SettingsRecord { autoLogin = false, priorityMode = "Off", theme = dark ? "dark" : "light" });
        Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        UiTheme.Apply(dark);
        Rectangle work = Screen.PrimaryScreen.WorkingArea, place = args.Contains("large") ? work : new Rectangle(new Point(60, 60), UiScale.Sz(1280, 820));
        DashboardWindow w = Show(place, null); Pump(700);
        using (screen = new ScreenRecorder(w.Bounds))
        {
            Pump(200);
            // Pages are put together ahead of time while somebody reads a scrolled home page.
            Panel home = Field<Panel>(w, "home"); home.AutoScrollPosition = new Point(0, UiScale.Px(150)); Pump(100);
            if (!Look(w)) { Console.WriteLine("屏幕录制没有画面：" + screen.Problem); return 2; }
            if (args.Contains("cold"))
            {
                home.AutoScrollPosition = Point.Empty; Look(w); string last = DashboardWindow.HomePage;
                foreach (string page in new[] { DashboardWindow.SchoolPage, DashboardWindow.NetCarePage, DashboardWindow.GamePage, DashboardWindow.CheckupPage, DashboardWindow.SettingsPage, DashboardWindow.ToolsPage, DashboardWindow.HomePage })
                { string to = page; Scene(w, "刚打开就点，" + last + " → " + page, 700, delegate { Open(w, to); }); last = page; }
                w.Close(); Console.WriteLine("Flicker check: " + scenes + " scenes, " + flashes + " with a flash, " + unseen + " frames not seen"); return flashes == 0 ? 0 : 1;
            }
            if (args.Contains("live"))
            {
                home.AutoScrollPosition = Point.Empty;
                LiveRound(w, new[] { DashboardWindow.NetCarePage, DashboardWindow.GamePage, DashboardWindow.CheckupPage, DashboardWindow.SettingsPage, DashboardWindow.SchoolPage, DashboardWindow.HomePage, DashboardWindow.CheckupPage, DashboardWindow.HomePage });
                w.Close(); Console.WriteLine("Flicker check: " + scenes + " scenes, " + flashes + " with a flash, " + unseen + " frames not seen"); return flashes == 0 ? 0 : 1;
            }
            Scene(w, "空闲时预先搭建页面", 200, delegate { while (w.WarmNextPage()) Pump(25); });
            home.AutoScrollPosition = Point.Empty; Look(w);

            string from = DashboardWindow.HomePage;
            string[] route = { DashboardWindow.NetCarePage, DashboardWindow.GamePage, DashboardWindow.CheckupPage, DashboardWindow.SettingsPage, DashboardWindow.SchoolPage, DashboardWindow.HomePage,
                DashboardWindow.SchoolPage, DashboardWindow.NetCarePage, DashboardWindow.HomePage, DashboardWindow.GamePage, DashboardWindow.HomePage, DashboardWindow.CheckupPage, DashboardWindow.NetCarePage, DashboardWindow.SettingsPage, DashboardWindow.ToolsPage, DashboardWindow.HomePage };
            foreach (string page in route) { string to = page; Scene(w, from + " → " + page, 330, delegate { Open(w, to); }); from = page; }

            foreach (string page in new[] { DashboardWindow.HomePage, DashboardWindow.CheckupPage, DashboardWindow.SettingsPage, DashboardWindow.SchoolPage })
            { Open(w, page); Pump(350); Wheel(w, page); Pump(80); Drag(w, page); }

            // Layout changes inside one page.
            Open(w, DashboardWindow.SchoolPage); Pump(350); Look(w);
            Control more = Field<Control>(w, "schoolAdvanced"); var system = Field<ComboBox>(w, "schoolSystem");
            Scene(w, "我的学校：展开更多选项", 200, delegate { Click(more, new Point(10, more.Height / 2)); });
            Scene(w, "我的学校：收起更多选项", 200, delegate { Click(more, new Point(10, more.Height / 2)); });
            int kept = system.SelectedIndex; Point corner = system.PointToScreen(Point.Empty);
            answering = new Rectangle((corner.X - w.Left) / ScreenRecorder.Step - 1, (corner.Y - w.Top) / ScreenRecorder.Step - 1, system.Width / ScreenRecorder.Step + 3, system.Height / ScreenRecorder.Step + 3);
            for (int i = 0; i < system.Items.Count; i++) { int index = i; if (i != kept) Scene(w, "我的学校：换成 " + system.Items[i], 200, delegate { system.SelectedIndex = index; }); }
            system.SelectedIndex = kept; Pump(100); answering = Rectangle.Empty;
            Open(w, DashboardWindow.NetCarePage); Pump(350); Look(w);
            var record = new NetCareRecord { id = "t", utc = DateTime.UtcNow.Ticks, question = "昨晚为什么卡", title = "宿舍无线信号弱，昨晚 23 点前后延迟升高", advice = "离路由器近一点，或者换到 5 GHz 的网络再试。", source = "local", confidence = "high", evidence = new List<string> { "无线信号 -78 dBm", "到宿舍网关的延迟最高 240 ms", "23:00–23:40 变慢 6 次" } };
            Scene(w, "AI 诊断：显示结果", 200, delegate { Call(w, "ShowCareRecord", record); });
            Scene(w, "AI 诊断：清掉结果", 200, delegate { Call(w, "ShowCareRecord", new object[] { null }); });

            // The look is changed: the window closes and opens again, as Program.Main does it.
            Open(w, DashboardWindow.SettingsPage); Pump(350); Look(w);
            Scene("切换深色 / 浅色", 900, delegate
            {
                Call(w, "ChangeTheme", dark ? "light" : "dark"); string page = DashboardWindow.TakeReopenPage(); w.Dispose();
                UiTheme.Apply(!dark); w = Show(Rectangle.Empty, page);
            }, 0);
        }
        w.Close();
        Console.WriteLine("Flicker check: " + scenes + " scenes, " + flashes + " with a flash, " + unseen + " frames not seen");
        return flashes == 0 ? 0 : 1;
    }
}
