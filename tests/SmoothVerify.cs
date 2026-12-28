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

// Scrolling, page switching and idle page building on a real window with isolated
// data. No login, no monitor. Pass "dark" to run the same checks in the dark theme.
internal static class SmoothVerify
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static int passed, failed;
    private static void Check(bool ok, string what) { if (ok) passed++; else { failed++; Console.WriteLine("FAIL " + what); } }
    private static T Field<T>(object owner, string name) { return (T)owner.GetType().GetField(name, Private).GetValue(owner); }
    private static object Call(object owner, string name, params object[] args) { return owner.GetType().GetMethod(name, Private).Invoke(owner, args); }
    private static IEnumerable<Control> All(Control parent) { foreach (Control c in parent.Controls) { yield return c; foreach (Control d in All(c)) yield return d; } }
    private static void Pump(int ms) { var w = Stopwatch.StartNew(); do { Application.DoEvents(); Thread.Sleep(1); } while (w.ElapsedMilliseconds < ms); }
    private static bool Wait(Func<bool> done, int limit) { var w = Stopwatch.StartNew(); while (!done() && w.ElapsedMilliseconds < limit) { Application.DoEvents(); Thread.Sleep(1); } return done(); }
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
    [DllImport("user32.dll")] private static extern bool RedrawWindow(IntPtr hwnd, IntPtr rect, IntPtr region, int flags);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hgt, uint flags);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr h, int m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr h, int m, IntPtr w, IntPtr l);
    [StructLayout(LayoutKind.Sequential)] private struct ScrollInfo { public int Size, Mask, Min, Max, Page, Pos, Track; }
    [DllImport("user32.dll")] private static extern int SetScrollInfo(IntPtr h, int bar, ref ScrollInfo info, bool redraw);
    // What the page is told while the thumb of its scrollbar is held at "position".
    private static void Thumb(Control page, int position)
    {
        var info = new ScrollInfo { Size = 28, Mask = 4, Pos = position }; SetScrollInfo(page.Handle, 1, ref info, true);
        SendMessage(page.Handle, 0x0115, new IntPtr(5), IntPtr.Zero);
        // With "show window contents while dragging" off, a page moves only when the thumb is let go.
        if (!SystemInformation.DragFullWindows) SendMessage(page.Handle, 0x0115, new IntPtr(4), IntPtr.Zero);
    }

    private static Bitmap Shot(Control c)
    {
        var b = new Bitmap(c.Width, c.Height); using (Graphics g = Graphics.FromImage(b)) { IntPtr dc = g.GetHdc(); PrintWindow(c.Handle, dc, 2); g.ReleaseHdc(dc); } return b;
    }
    private static int Different(Bitmap a, Bitmap b)
    {
        int n = 0;
        for (int y = 0; y < a.Height; y += 2) for (int x = 0; x < a.Width; x += 2)
        { Color p = a.GetPixel(x, y), q = b.GetPixel(x, y); if (Math.Abs(p.R - q.R) + Math.Abs(p.G - q.G) + Math.Abs(p.B - q.B) > 12) n++; }
        return n;
    }
    // What is on screen must be exactly what a complete repaint would draw.
    private static void CheckPicture(DashboardWindow w, string when)
    {
        using (Bitmap now = Shot(w)) { RedrawWindow(w.Handle, IntPtr.Zero, IntPtr.Zero, 0x0185); Pump(30); using (Bitmap fresh = Shot(w)) { int n = Different(now, fresh); Check(n == 0, when + "：画面有残影，" + n + " 个像素不同"); } }
    }
    private static Panel Shown(DashboardWindow w, string page) { return page == DashboardWindow.HomePage ? Field<Panel>(w, "home") : Field<Panel>(w, "otherPage"); }

    [STAThread] private static int Main(string[] args)
    {
        string output = Path.GetFullPath(args.Length > 0 ? args[0] : "output"), data = Path.Combine(output, "smooth-verify-data"); Directory.CreateDirectory(data);
        foreach (string name in new[] { "Data", "Secret", "Settings", "Log", "Startup", "RecoveryState", "MonitorStatus", "OutageHistory" })
            typeof(AppPaths).GetField(name).SetValue(null, name == "Data" ? data : Path.Combine(data, name + ".json"));
        SchoolStore.Save(SchoolPresets.Usc());
        AppSettings.Save(new SettingsRecord { autoLogin = false, priorityMode = "Off" });
        Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        UiTheme.Apply(args.Contains("dark")); UiMotion.Configure(false);
        bool moving = UiMotion.Enabled;   // off when Windows itself has animations turned off
        using (var w = new DashboardWindow(false))
        {
            w.StartPosition = FormStartPosition.Manual; w.Location = new Point(60, 60); w.Size = UiScale.Sz(1180, 760);
            w.Show(); SetWindowPos(w.Handle, new IntPtr(1), 0, 0, 0, 0, 0x0013); Pump(500);
            var router = Field<WheelRouter>(w, "wheel"); var cache = Field<System.Collections.IDictionary>(w, "pageCache");

            // Building pages ahead of time must not be noticeable.
            Panel home = Field<Panel>(w, "home"); int before = cache.Count, rounds = 0;
            router.For(home).By(120); Wait(delegate { return !router.For(home).Gliding; }, 1500); int kept = home.AutoScrollPosition.Y;
            using (Bitmap was = Shot(w))
            {
                while (w.WarmNextPage() && rounds++ < 10) { Pump(5); Check(Field<string>(w, "currentPage") == DashboardWindow.HomePage, "预先搭建时当前页变了"); }
                Pump(30);
                using (Bitmap now = Shot(w)) { int n = Different(was, now); Check(n == 0, "预先搭建页面时首页画面变了：" + n); if (n > 0) { was.Save(Path.Combine(output, "warm-before.png")); now.Save(Path.Combine(output, "warm-after.png")); } }
            }
            Check(cache.Count > before && rounds == 5 && Field<object>(w, "speedup") != null, "页面没有全部预先搭好：" + rounds);
            Check(home.AutoScrollPosition.Y == kept && home.Enabled, "预先搭建影响了首页");
            home.AutoScrollPosition = Point.Empty;

            int boxes = 0; string[] pages = DashboardWindow.NavigationPages.Concat(new[] { DashboardWindow.SchoolPage }).ToArray();
            foreach (string page in pages)
            {
                Call(w, "ShowPage", page);
                Check(Wait(delegate { return FrameClock.Clients == 0; }, 2000), page + "：切换后动画没有停下");
                Panel panel = Shown(w, page);
                Check(panel.Left >= 0 && panel.Enabled && IsWindowEnabled(panel.Handle), page + "：页面没有启用");
                Check(page == DashboardWindow.HomePage || !IsWindowEnabled(home.Handle), page + "：离开的首页还能点到");
                Check(All(panel).Where(c => c.IsHandleCreated).All(c => IsWindowEnabled(c.Handle) == c.Enabled), page + "：控件的可用状态不一致");
                CheckPicture(w, page + " 切换后");

                SmoothScroll glide = router.For(panel); int range = glide.Range;
                if (range <= 0) { router.Route(panel, -120); Check(panel.AutoScrollPosition.Y == 0 && !glide.Gliding, page + "：不能滚动的页面动了"); continue; }
                router.Route(panel, -120);
                int want = Math.Min(range, (int)Math.Round(WheelRouter.Notch));
                Check(Math.Abs(glide.Target - want) <= 1, page + "：一格滚动的距离不对 " + glide.Target);
                int last = 0; bool smooth = true, steps = false;
                Wait(delegate { int y = -panel.AutoScrollPosition.Y; if (y < last) smooth = false; if (y > 0 && y < want - 1) steps = true; last = y; return !glide.Gliding; }, 2000);
                Check(smooth && (steps || !moving), page + "：滚动没有平滑过渡"); Check(Math.Abs(last - want) <= 1, page + "：滚动停的位置不对 " + last + " / " + want);
                CheckPicture(w, page + " 滚动一格后");
                for (int i = 0; i < 40; i++) router.Route(panel, -120);
                Wait(delegate { return !glide.Gliding; }, 4000); Check(Math.Abs(-panel.AutoScrollPosition.Y - range) <= 1, page + "：没有停在底部"); CheckPicture(w, page + " 滚到底后");
                for (int i = 0; i < 40; i++) router.Route(panel, 120);
                Wait(delegate { return !glide.Gliding; }, 4000); Check(panel.AutoScrollPosition.Y == 0, page + "：没有回到顶部"); CheckPicture(w, page + " 滚回顶部后");

                // The scrollbar itself: one page and one line, as its trough and arrows send them.
                SendMessage(panel.Handle, 0x0115, new IntPtr(3), IntPtr.Zero); int paged = -panel.AutoScrollPosition.Y; Pump(20);
                Check(paged > 0 && panel.Left >= 0, page + "：点滚动条没有翻页"); CheckPicture(w, page + " 点滚动条翻页后");
                SendMessage(panel.Handle, 0x0115, new IntPtr(0), IntPtr.Zero); Check(-panel.AutoScrollPosition.Y < paged, page + "：点滚动条箭头没有动"); CheckPicture(w, page + " 点滚动条箭头后");
                router.Route(panel, -120); Wait(delegate { return !glide.Gliding; }, 2000); CheckPicture(w, page + " 点完滚动条再用滚轮后"); panel.AutoScrollPosition = Point.Empty; Pump(20);
                for (int i = 1; i <= 6; i++) { Thumb(panel, range * i / 7); Pump(8); }
                Check(Math.Abs(-panel.AutoScrollPosition.Y - range * 6 / 7) <= 1, page + "：拖滚动条位置不对 " + panel.AutoScrollPosition.Y); CheckPicture(w, page + " 拖滚动条后");
                router.Route(panel, 120); Pump(30); Thumb(panel, range / 3); Pump(80); CheckPicture(w, page + " 滚轮没停就拖滚动条后"); panel.AutoScrollPosition = Point.Empty; Pump(20);

                // Text boxes: a caret, typed text and a marked passage while the page glides.
                foreach (Control box in All(panel).Where(c => (c is TextBox || c is AntdUI.Input) && c.Visible && c.Enabled && c.Width > 40).ToArray())
                {
                    string old = box.Text; bool native = box is TextBox; boxes++;
                    if (!box.Focus()) { Check(false, page + "：输入框得不到焦点 " + box.Name); continue; }
                    Pump(40); router.Route(panel, -120); Pump(30);
                    if (native) ((TextBox)box).SelectAll(); else PostMessage(box.Handle, 0x0102, new IntPtr('7'), IntPtr.Zero);
                    Wait(delegate { return !glide.Gliding; }, 2000); Pump(20);
                    if (!native && !((AntdUI.Input)box).ReadOnly) Check(box.Text != old, page + "：滚动时打的字没有收到 " + box.Name);
                    Field<Control>(w, "navigation").Focus(); Pump(60); CheckPicture(w, page + " 边滚边在 " + box.Name + " 打字后");
                    if (box.Text != old) box.Text = old; panel.AutoScrollPosition = Point.Empty; Pump(20);
                }

                // Dragging the scrollbar (or keyboard focus) in the middle of a glide wins.
                if (moving) { router.Route(panel, -120); Pump(20); panel.AutoScrollPosition = new Point(0, 5); Pump(80); Check(!glide.Gliding && panel.AutoScrollPosition.Y == -5, page + "：滚轮和滚动条互相抢"); }
                panel.AutoScrollPosition = Point.Empty;
                Check(FrameClock.Clients == 0, page + "：停下后仍在计时");
            }

            Check(boxes >= 3, "没有找到输入框：" + boxes);

            // The wheel over a drop-down scrolls the page and never changes the setting.
            int combos = 0;
            foreach (string page in pages)
            {
                Call(w, "ShowPage", page); Pump(180); Panel panel = Shown(w, page);
                foreach (ComboBox box in All(panel).OfType<ComboBox>().Where(b => b.Items.Count > 1))
                { combos++; int index = box.SelectedIndex; Check(router.Route(box, -120), page + "：下拉框没有把滚轮交给页面"); Pump(20); Check(box.SelectedIndex == index, page + "：滚轮改了下拉框"); }
                Wait(delegate { return FrameClock.Clients == 0; }, 2000); panel.AutoScrollPosition = Point.Empty;
            }
            Check(combos > 0, "没有找到下拉框");

            // Quick clicking through the pages: the last click counts, nothing is left behind.
            foreach (string page in pages.Concat(pages).Concat(new[] { DashboardWindow.HomePage })) { Call(w, "ShowPage", page); Application.DoEvents(); }
            Check(Wait(delegate { return FrameClock.Clients == 0; }, 2000), "快速切换后动画没有停下");
            Check(Field<string>(w, "currentPage") == DashboardWindow.HomePage && home.Left >= 0 && Field<Panel>(w, "otherPage").Left < 0, "快速切换后页面不对"); CheckPicture(w, "快速切换后");

            // "减少界面动画": same places, no movement.
            SettingsRecord calm = AppSettings.Load(); calm.reduceAnimations = true; AppSettings.Save(calm); UiMotion.Configure(true);
            Call(w, "ShowPage", DashboardWindow.SettingsPage);
            Panel settings = Shown(w, DashboardWindow.SettingsPage); router.Route(settings, -120);
            Check(!router.For(settings).Gliding && settings.AutoScrollPosition.Y < 0, "减少动画时应直接滚到位"); CheckPicture(w, "减少动画时滚动后");
            calm.reduceAnimations = false; AppSettings.Save(calm); UiMotion.Configure(false);

            // Closing in the middle of a movement.
            Call(w, "ShowPage", DashboardWindow.HomePage); router.Route(home, -240); w.Close();
        }
        Pump(200); Check(FrameClock.Clients == 0, "关窗后动画没有停下");
        Console.WriteLine("Smoothness checks: " + passed + " passed, " + failed + " failed");
        return failed == 0 ? 0 : 1;
    }
}
