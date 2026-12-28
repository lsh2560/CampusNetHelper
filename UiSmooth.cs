using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

// Everything that moves in the window: one frame clock tied to the display, wheel
// scrolling that glides instead of jumping, and pages that change in a single step.

// Runs callbacks on the window thread once per displayed frame, at most about 120 a
// second. The next frame is only requested after the last one is finished, so input
// and painting always get their turn. No thread runs while nothing moves.
internal static class FrameClock
{
    private const int Beat = 0x8000 + 71;
    private const double ShortestFrame = 6.0;
    private sealed class Pump : NativeWindow
    {
        internal Pump() { CreateHandle(new CreateParams { Caption = "FrameClock", Parent = new IntPtr(-3) }); }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg != Beat) { base.WndProc(ref m); return; }
            try { RunFrame(); } finally { Interlocked.Exchange(ref waiting, 0); }
        }
    }
    private static readonly List<Action> clients = new List<Action>();
    private static readonly ManualResetEvent moving = new ManualResetEvent(false);
    private static Pump pump;
    private static IntPtr target;
    private static int waiting;
    private static Thread thread;
    internal static int Clients { get { return clients.Count; } }

    internal static void Start(Action frame)
    {
        if (clients.Contains(frame)) return;
        clients.Add(frame);
        if (pump == null || !IsWindow(pump.Handle)) { pump = new Pump(); target = pump.Handle; Interlocked.Exchange(ref waiting, 0); }
        if (thread == null) { thread = new Thread(Loop) { IsBackground = true, Name = "FrameClock", Priority = ThreadPriority.AboveNormal }; thread.Start(); }
        moving.Set();
    }
    internal static void Stop(Action frame) { clients.Remove(frame); if (clients.Count == 0) moving.Reset(); }

    private static void RunFrame() { foreach (Action frame in clients.ToArray()) if (clients.Contains(frame)) frame(); }

    private static void Loop()
    {
        var clock = Stopwatch.StartNew(); double last = -100;
        while (true)
        {
            moving.WaitOne();
            double before = clock.Elapsed.TotalMilliseconds;
            bool synced = false;
            try { synced = DwmFlush() == 0; } catch (DllNotFoundException) { } catch (EntryPointNotFoundException) { }
            double now = clock.Elapsed.TotalMilliseconds;
            // Without a compositor (or with it returning at once) fall back to a plain wait.
            if (!synced || now - before < .3) { Thread.Sleep(7); now = clock.Elapsed.TotalMilliseconds; }
            if (now - last < ShortestFrame) continue;
            if (Interlocked.CompareExchange(ref waiting, 1, 0) != 0) continue;
            last = now;
            if (!PostMessage(target, Beat, IntPtr.Zero, IntPtr.Zero)) Interlocked.Exchange(ref waiting, 0);
        }
    }
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, int message, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr window);
}

// Glides one scrollable page towards where the wheel wants it.
internal sealed class SmoothScroll
{
    private const double Settle = 62;          // ms for about 63 % of the remaining way
    private readonly ScrollableControl page;
    private readonly Stopwatch clock = new Stopwatch();
    private double position, target;
    private int applied;
    private bool gliding;
    internal bool Gliding { get { return gliding; } }
    internal int Target { get { return (int)Math.Round(target); } }
    internal SmoothScroll(ScrollableControl control) { page = control; page.Disposed += delegate { Stop(); }; }

    internal int Range { get { return Math.Max(0, page.DisplayRectangle.Height - page.ClientSize.Height); } }

    internal void By(double distance)
    {
        int now = -page.AutoScrollPosition.Y;
        // Somebody else (scrollbar, focus, code) moved the page: continue from there.
        if (!gliding || now != applied) { position = target = now; applied = now; }
        target = Math.Max(0, Math.Min(Range, target + distance));
        if (!UiMotion.Enabled) { Stop(); position = target; Apply(); return; }
        if (gliding || Math.Abs(target - position) < .5) return;
        gliding = true; PagePicture.CaretOff(); clock.Restart(); FrameClock.Start(Frame);
    }

    private void Frame()
    {
        if (page.IsDisposed || !page.IsHandleCreated || !page.Enabled || -page.AutoScrollPosition.Y != applied) { Stop(); return; }
        double elapsed = Math.Min(50, clock.Elapsed.TotalMilliseconds); clock.Restart();
        target = Math.Min(target, Range);
        // The last few pixels keep a steady pace; easing alone would creep there one
        // pixel at a time, which looks like dropped frames.
        double left = target - position, step = left * (1 - Math.Exp(-elapsed / Settle)), least = UiScale.Px(.11F) * elapsed;
        position += Math.Abs(step) >= least ? step : Math.Sign(left) * Math.Min(Math.Abs(left), least);
        if (Math.Abs(target - position) < .6) { position = target; Apply(); Stop(); return; }
        Apply();
    }
    private void Apply()
    {
        int y = (int)Math.Round(position);
        if (y == -page.AutoScrollPosition.Y) { applied = y; return; }
        MoveTo(page, y);
        applied = -page.AutoScrollPosition.Y;
    }
    internal static void MoveTo(ScrollableControl page, int y)
    {
        if (PagePicture.Scroll(page, delegate { page.AutoScrollPosition = new Point(0, y); })) return;
        page.AutoScrollPosition = new Point(0, y);
        UiPaintBatch.FlushPending(page);
    }
    internal void Stop() { if (!gliding) return; gliding = false; clock.Stop(); FrameClock.Stop(Frame); PagePicture.CaretOn(); }
}

// Sends the wheel to the page under the pointer. Without this a drop-down under the
// pointer would take the wheel and change its own setting while the user scrolls by.
internal sealed class WheelRouter : IMessageFilter
{
    private readonly Form window;
    private readonly Dictionary<ScrollableControl, SmoothScroll> pages = new Dictionary<ScrollableControl, SmoothScroll>();
    internal WheelRouter(Form owner)
    {
        window = owner; Application.AddMessageFilter(this);
        owner.Disposed += delegate { Application.RemoveMessageFilter(this); foreach (SmoothScroll scroll in pages.Values) scroll.Stop(); pages.Clear(); };
    }
    // One notch moves about a hundred logical pixels, like the browsers people are used to.
    internal static double Notch { get { return UiScale.Px(34F) * Math.Max(1, Math.Min(10, SystemInformation.MouseWheelScrollLines)); } }

    public bool PreFilterMessage(ref Message m)
    {
        if (m.Msg == 0x000F) { PagePicture.Painted(m.HWnd); return false; }
        if (m.Msg != 0x020A) return false;
        long l = m.LParam.ToInt64(), w = m.WParam.ToInt64();
        var point = new Point((short)(l & 0xFFFF), (short)((l >> 16) & 0xFFFF));
        Control hovered = Control.FromChildHandle(WindowFromPoint(point));
        if (hovered == null || hovered.FindForm() != window || (w & 0x0008) != 0) return false;   // Ctrl+wheel is not ours
        return Route(hovered, (short)((w >> 16) & 0xFFFF));
    }

    internal bool Route(Control hovered, int delta)
    {
        for (Control c = hovered; c != null && c != window; c = c.Parent)
        {
            var box = c as ComboBox; if (box != null && box.DroppedDown) return false;
            var text = c as TextBox; if (text != null && text.Multiline && text.ScrollBars != ScrollBars.None && TextScrolls(text)) return false;
            var page = c as ScrollableControl;
            if (page == null || !page.AutoScroll) continue;
            SmoothScroll scroll = For(page);
            if (scroll.Range <= 0) continue;
            scroll.By(-delta / 120.0 * Notch);
            return true;
        }
        // Nothing to scroll here: still keep drop-downs from changing under the wheel.
        return hovered is ComboBox;
    }
    private static bool TextScrolls(TextBox text) { return text.GetLineFromCharIndex(text.TextLength) * text.Font.Height > text.ClientSize.Height - text.Font.Height; }

    internal SmoothScroll For(ScrollableControl page)
    {
        SmoothScroll scroll;
        if (pages.TryGetValue(page, out scroll)) return scroll;
        pages[page] = scroll = new SmoothScroll(page);
        page.Disposed += delegate { pages.Remove(page); };
        return scroll;
    }
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);
}

// Puts a page on the screen in one step. Windows paints a page one control at a time,
// so for some 20 ms the screen shows pieces of both pages. Here the whole page is drawn
// in memory first and copied over the old one in a single operation. The controls keep
// those pixels: they are marked as painted instead of being drawn a second time.
internal static class PagePicture
{
    private static IntPtr memory, bitmap, previous;
    private static Size size;
    private static bool changing;

    // "page" may still be parked outside the window; "at" is where it will be shown.
    internal static bool Show(Control host, Control page, Point at)
    {
        if (!host.Visible || !Rehearse(host, page)) return false;
        // Right after the display has taken its picture, so that it never takes half of ours.
        try { DwmFlush(); } catch (DllNotFoundException) { } catch (EntryPointNotFoundException) { }
        CaretOff();   // back in Settle
        if (!Copy(host, at)) { CaretOn(); return false; }
        Trust(page); return true;
    }

    // Windows draws the caret of a text box by inverting a few pixels and inverting them
    // back. It has to be away while pixels are copied, or a line stays behind.
    private static bool caretOff;
    internal static void CaretOff() { if (!caretOff) caretOff = HideCaret(IntPtr.Zero); }
    internal static void CaretOn() { if (!caretOff) return; caretOff = false; ShowCaret(IntPtr.Zero); }
    // Without the compositor the pixels of a covered window cannot be read back.
    private static bool Composed()
    {
        try { bool on; return DwmIsCompositionEnabled(out on) == 0 && on; } catch (DllNotFoundException) { return false; } catch (EntryPointNotFoundException) { return false; }
    }

    // ---- Scrolling ----
    // While a page glides, the memory picture is what the screen shows. Reading it back
    // from the screen takes up to 8 ms, so that happens only when a movement begins; on
    // the way, controls that change (a button under the pointer) are drawn again.
    private const double Fresh = 60;       // ms after which the picture is no longer trusted
    private static readonly Stopwatch age = new Stopwatch();
    private static readonly HashSet<IntPtr> touched = new HashSet<IntPtr>();
    private static Control pictured;
    private static bool Trusted(Control page) { return pictured == page && memory != IntPtr.Zero && size == page.Size && age.IsRunning && age.Elapsed.TotalMilliseconds < Fresh; }
    internal static void Forget() { pictured = null; }
    private static void Trust(Control page) { pictured = page; touched.Clear(); age.Restart(); }
    // Told about every paint message on its way to a window.
    internal static void Painted(IntPtr window) { if (pictured != null && age.Elapsed.TotalMilliseconds < Fresh) touched.Add(window); }

    // One step. What stays in view is moved in memory, what comes into view is drawn, and
    // both reach the screen in a single operation; Windows itself moves the old pixels
    // first and leaves the new strip empty until it is painted.
    internal static bool Scroll(ScrollableControl page, Action move)
    {
        Control host = page.Parent;
        if (changing || host == null || page.Dock != DockStyle.None || !page.IsHandleCreated || !host.IsHandleCreated || !page.Visible || !host.Visible || page.Left <= -page.Width) return false;
        bool trusted = Trusted(page);
        if (!trusted && !Composed()) return false;
        Point at = page.Location; int from = page.AutoScrollPosition.Y; bool done = false, caret = !caretOff;
        IntPtr screen = GetDCEx(host.Handle, IntPtr.Zero, 2);
        if (screen == IntPtr.Zero) return false;
        try
        {
            CaretOff();
            if (trusted) { Waiting(page); IntPtr typing = GetFocus(); if (typing != IntPtr.Zero) touched.Add(typing); }   // native text boxes draw typed text without a paint message
            else
            {
                UiPaintBatch.FlushPending(page);
                if (!Prepare(screen, page.Size) || !BitBlt(memory, 0, 0, size.Width, size.Height, screen, at.X, at.Y, 0x00CC0020)) return false;
                Trust(page);
            }
            changing = true; Park(page, new Point(-10000, at.Y));
            try
            {
                move();
                if (page.Size != size) return false;
                int up = from - page.AutoScrollPosition.Y, width = page.ClientSize.Width, height = page.ClientSize.Height, kept = height - Math.Abs(up);
                var view = new Rectangle(0, 0, width, height);
                if (kept <= 0) Draw(page, Point.Empty, view);
                else
                {
                    if (up != 0)
                    {
                        BitBlt(memory, 0, Math.Max(0, -up), width, kept, memory, 0, Math.Max(0, up), 0x00CC0020);
                        Draw(page, Point.Empty, up > 0 ? new Rectangle(0, kept, width, up) : new Rectangle(0, 0, width, -up));
                    }
                    if (touched.Count > 0) DrawTouched(page, view);
                }
                if (size.Width > width) Draw(page, Point.Empty, new Rectangle(width, 0, size.Width - width, size.Height));
                GdiFlush();
                done = BitBlt(screen, at.X, at.Y, size.Width, size.Height, memory, 0, 0, 0x00CC0020); GdiFlush();
            }
            finally
            {
                changing = false; Park(page, at);
                if (done) { Validate(page); Trust(page); } else { pictured = null; page.Invalidate(true); }
            }
            return true;
        }
        finally { ReleaseDC(host.Handle, screen); if (caret) CaretOn(); }
    }

    // Controls that asked to be painted and have not been yet.
    private static void Waiting(Control parent)
    {
        if (GetUpdateRect(parent.Handle, IntPtr.Zero, false)) touched.Add(parent.Handle);
        foreach (Control child in parent.Controls) if (child.IsHandleCreated && child.Visible) Waiting(child);
    }
    private static void DrawTouched(Control page, Rectangle view)
    {
        Edges origin; GetWindowRect(page.Handle, out origin);
        foreach (IntPtr window in touched)
        {
            Control c = Control.FromHandle(window); Edges place;
            if (c == null || c.IsDisposed || !c.Visible || c != page && !page.Contains(c) || !GetWindowRect(window, out place)) continue;
            // Never over the edge of a parent that cuts it off.
            Rectangle clip = view;
            for (Control p = c.Parent; p != null && p != page; p = p.Parent) { Edges e; GetWindowRect(p.Handle, out e); clip.Intersect(new Rectangle(e.Left - origin.Left, e.Top - origin.Top, e.Right - e.Left, e.Bottom - e.Top)); }
            Draw(c, new Point(place.Left - origin.Left, place.Top - origin.Top), clip);
        }
    }

    // NOSIZE | NOZORDER | NOREDRAW | NOACTIVATE | NOOWNERZORDER
    private static void Park(Control page, Point at) { SetWindowPos(page.Handle, IntPtr.Zero, at.X, at.Y, 0, 0, 0x021D); }

    private static bool Copy(Control host, Point at)
    {
        IntPtr screen = GetDCEx(host.Handle, IntPtr.Zero, 2);   // cached DC: covers the child windows too
        if (screen == IntPtr.Zero) return false;
        try { bool shown = BitBlt(screen, at.X, at.Y, size.Width, size.Height, memory, 0, 0, 0x00CC0020); GdiFlush(); return shown; }
        finally { ReleaseDC(host.Handle, screen); }
    }

    // The page being shown changes its layout: controls move and change out of sight,
    // then the finished page appears in one step.
    internal static void Change(Control host, Control page, Action change)
    {
        bool shown = page != null && page.IsHandleCreated && page.Visible && host.IsHandleCreated && page.Left > -page.Width;
        if (!shown || changing) { change(); return; }
        changing = true;
        // Parked outside the window without touching what is on the screen. WM_SETREDRAW
        // would not do: WinForms makes the page visible again when a scrollbar comes or goes.
        Point at = page.Location; Park(page, new Point(-10000, at.Y));
        try { change(); }
        finally
        {
            changing = false;
            if (!page.IsDisposed)
            {
                bool shownAtOnce = Show(host, page, at);
                Park(page, at);
                if (shownAtOnce) Settle(page); else page.Invalidate(true);
            }
        }
    }

    // Draws the page in memory only. Done ahead of time for a page nobody has seen yet,
    // it also gets fonts, card corners and compiled code ready for the first visit.
    internal static bool Rehearse(Control host, Control page)
    {
        pictured = null;
        if (!host.IsHandleCreated || !page.IsHandleCreated || page.Width <= 0 || page.Height <= 0) return false;
        IntPtr screen = GetDCEx(host.Handle, IntPtr.Zero, 2);
        if (screen == IntPtr.Zero) return false;
        try { return Draw(screen, page); } finally { ReleaseDC(host.Handle, screen); }
    }

    // After Show: everything on the page already has its pixels.
    internal static void Settle(Control page) { Validate(page); CaretOn(); }
    // VALIDATE | NOERASE | NOFRAME | ALLCHILDREN
    private static void Validate(Control page) { RedrawWindow(page.Handle, IntPtr.Zero, IntPtr.Zero, 0x08A8); }

    private static bool Draw(IntPtr screen, Control page)
    {
        if (!Prepare(screen, page.Size)) return false;
        using (Graphics g = Graphics.FromHdc(memory)) g.Clear(page.BackColor.A == 255 ? page.BackColor : SurfaceColor.Canvas);
        Draw(page, Point.Empty, new Rectangle(Point.Empty, size));
        GdiFlush();
        return true;
    }

    // Bottom to top, leaving out whatever lies outside the visible part of the page.
    private static void Draw(Control c, Point at, Rectangle clip)
    {
        clip.Intersect(new Rectangle(at, c.Size));
        if (clip.Width <= 0 || clip.Height <= 0) return;
        int state = SaveDC(memory);
        SetViewportOrgEx(memory, at.X, at.Y, IntPtr.Zero);
        IntersectClipRect(memory, clip.Left - at.X, clip.Top - at.Y, clip.Right - at.X, clip.Bottom - at.Y);
        // ERASEBKGND | CLIENT | NONCLIENT, and CHILDREN for the parts of a native control
        SendMessage(c.Handle, 0x0317, memory, new IntPtr(c.Controls.Count == 0 ? 0x1E : 0x0E));
        RestoreDC(memory, state);
        if (c.Controls.Count == 0) return;
        Edges window; GetWindowRect(c.Handle, out window); Point inner = c.PointToScreen(Point.Empty);
        var origin = new Point(at.X + inner.X - window.Left, at.Y + inner.Y - window.Top);
        clip.Intersect(new Rectangle(origin, c.ClientSize));
        for (int i = c.Controls.Count - 1; i >= 0; i--)
        {
            Control child = c.Controls[i];
            if (child.Visible && child.IsHandleCreated) Draw(child, new Point(origin.X + child.Left, origin.Y + child.Top), clip);
        }
    }

    private static bool Prepare(IntPtr screen, Size wanted)
    {
        if (memory != IntPtr.Zero && size == wanted) return true;
        Release();
        memory = CreateCompatibleDC(screen); bitmap = CreateCompatibleBitmap(screen, wanted.Width, wanted.Height);
        if (memory == IntPtr.Zero || bitmap == IntPtr.Zero) { Release(); return false; }
        previous = SelectObject(memory, bitmap); size = wanted;
        return true;
    }
    internal static void Release()
    {
        if (memory != IntPtr.Zero) { if (previous != IntPtr.Zero) SelectObject(memory, previous); DeleteDC(memory); memory = previous = IntPtr.Zero; }
        if (bitmap != IntPtr.Zero) { DeleteObject(bitmap); bitmap = IntPtr.Zero; }
        size = Size.Empty; pictured = null;
    }

    [StructLayout(LayoutKind.Sequential)] private struct Edges { public int Left, Top, Right, Bottom; }
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
    [DllImport("dwmapi.dll")] private static extern int DwmIsCompositionEnabled(out bool enabled);
    [DllImport("user32.dll")] private static extern bool HideCaret(IntPtr window);
    [DllImport("user32.dll")] private static extern bool ShowCaret(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetFocus();
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Edges edges);
    [DllImport("user32.dll")] private static extern bool GetUpdateRect(IntPtr window, IntPtr rect, bool erase);
    [DllImport("user32.dll")] private static extern bool RedrawWindow(IntPtr window, IntPtr rect, IntPtr region, int flags);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("gdi32.dll")] private static extern int SaveDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool RestoreDC(IntPtr dc, int state);
    [DllImport("gdi32.dll")] private static extern bool SetViewportOrgEx(IntPtr dc, int x, int y, IntPtr old);
    [DllImport("gdi32.dll")] private static extern int IntersectClipRect(IntPtr dc, int left, int top, int right, int bottom);
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern IntPtr GetDCEx(IntPtr window, IntPtr region, int flags);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int width, int height);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr item);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr item);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr target, int x, int y, int width, int height, IntPtr source, int sx, int sy, int operation);
}

// Keeps a picture of the window on the screen while the window is closed and opened
// again in other colours; otherwise the desktop shows through for a moment.
internal static class WindowCurtain
{
    private sealed class Sheet : Form
    {
        internal Bitmap Picture;
        internal Sheet()
        {
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; AutoScaleMode = AutoScaleMode.None;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.Opaque, true);
        }
        protected override bool ShowWithoutActivation { get { return true; } }
        // NOACTIVATE | TOOLWINDOW | TOPMOST
        protected override CreateParams CreateParams { get { CreateParams p = base.CreateParams; p.ExStyle |= 0x08000088; return p; } }
        protected override void OnHandleCreated(EventArgs e)
        {
            // Round corners like the window underneath, no border line, no opening animation.
            base.OnHandleCreated(e); int round = 2, none = unchecked((int)0xFFFFFFFE), still = 1;
            try { DwmSetWindowAttribute(Handle, 3, ref still, 4); DwmSetWindowAttribute(Handle, 33, ref round, 4); DwmSetWindowAttribute(Handle, 34, ref none, 4); } catch (DllNotFoundException) { } catch (EntryPointNotFoundException) { }
        }
        protected override void OnPaint(PaintEventArgs e) { e.Graphics.DrawImage(Picture, 0, 0, Picture.Width, Picture.Height); }
        protected override void Dispose(bool disposing) { base.Dispose(disposing); if (disposing && Picture != null) { Picture.Dispose(); Picture = null; } }
    }
    private static volatile Sheet sheet;
    internal static bool Up { get { return sheet != null; } }

    internal static void Raise(Form window)
    {
        if (sheet != null || !window.IsHandleCreated || !window.Visible || window.WindowState == FormWindowState.Minimized) return;
        int still = 1;   // no shrinking away behind the picture
        try { DwmSetWindowAttribute(window.Handle, 3, ref still, 4); } catch (DllNotFoundException) { } catch (EntryPointNotFoundException) { }
        Rectangle bounds = window.Bounds; Bitmap picture = null;
        IntPtr source = GetDCEx(window.Handle, IntPtr.Zero, 3);   // WINDOW | CACHE
        if (source == IntPtr.Zero) return;
        try
        {
            picture = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppRgb);
            using (Graphics g = Graphics.FromImage(picture)) { IntPtr dc = g.GetHdc(); BitBlt(dc, 0, 0, bounds.Width, bounds.Height, source, 0, 0, 0x00CC0020); g.ReleaseHdc(dc); }
        }
        finally { ReleaseDC(window.Handle, source); }
        var ready = new ManualResetEvent(false);
        // Its own thread: the window's thread ends its message loop while this is up.
        var thread = new Thread(delegate()
        {
            try
            {
                using (var s = new Sheet { Picture = picture, Bounds = bounds })
                using (var limit = new System.Windows.Forms.Timer { Interval = 4000 })
                {
                    s.Shown += delegate { s.Refresh(); GdiFlush(); Compose(); Compose(); sheet = s; ready.Set(); limit.Start(); };
                    limit.Tick += delegate { s.Close(); };   // never outlives a window that failed to open
                    Application.Run(s);
                }
            }
            catch (Exception ex) { AppLog.Write("切换外观时没有盖住窗口：" + ex.Message); }
            finally { sheet = null; ready.Set(); }
        }) { IsBackground = true, Name = "WindowCurtain" };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        ready.WaitOne(1500);
    }

    // Called once the new window is completely painted.
    internal static void Drop()
    {
        Sheet s = sheet; if (s == null) return;
        sheet = null; GdiFlush(); Compose(); Compose();
        try { s.BeginInvoke((MethodInvoker)s.Close); } catch (InvalidOperationException) { }
    }
    private static void Compose() { try { DwmFlush(); } catch (DllNotFoundException) { } catch (EntryPointNotFoundException) { } }

    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    [DllImport("user32.dll")] private static extern IntPtr GetDCEx(IntPtr window, IntPtr region, int flags);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr target, int x, int y, int width, int height, IntPtr source, int sx, int sy, int operation);
}

// The four corners and edges of a card, drawn once with its shadow and page colour
// and then copied. Everything between them is one flat colour.
internal sealed class CardSkin
{
    private static readonly Dictionary<string, CardSkin> all = new Dictionary<string, CardSkin>();
    private readonly Bitmap image;
    internal readonly int Corner;
    internal const int Edge = 3;
    // The part of the shadow that lies outside the card, painted by the page.
    private readonly Bitmap halo;
    private readonly int reach;
    private readonly Color[] above, below, before, after;
    private readonly Color[] top = new Color[Edge], bottom = new Color[Edge], left = new Color[Edge], right = new Color[Edge];

    internal static CardSkin Get(int radius, Color fill, Color stroke, Color page)
    {
        string key = radius + "|" + fill.ToArgb() + "|" + stroke.ToArgb() + "|" + page.ToArgb() + "|" + SurfaceColor.Dark + "|" + UiScale.Factor;
        CardSkin skin;
        if (!all.TryGetValue(key, out skin)) all[key] = skin = new CardSkin(radius, fill, stroke, page);
        return skin;
    }

    private CardSkin(int radius, Color fill, Color stroke, Color page)
    {
        Corner = UiScale.Px(radius) + UiScale.Px(4) + 2;
        int size = Corner * 2 + 1;
        image = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
        using (Graphics g = Graphics.FromImage(image))
        {
            g.Clear(page); g.SmoothingMode = SmoothingMode.AntiAlias;
            UiSurface.DrawElevation(g, new Rectangle(0, 0, size, size), radius);
            using (var path = CardPanel.MakePath(new Rectangle(0, 0, size - 1, size - 1), UiScale.Px(radius)))
            using (var brush = new SolidBrush(fill)) using (var pen = new Pen(Color.FromArgb(220, stroke))) { g.FillPath(brush, path); g.DrawPath(pen, path); }
        }
        reach = UiScale.Px(9) + 1;
        int wide = size + 2 * reach;
        halo = new Bitmap(wide, wide, PixelFormat.Format32bppPArgb);
        using (Graphics g = Graphics.FromImage(halo)) { g.Clear(page); g.SmoothingMode = SmoothingMode.AntiAlias; UiSurface.DrawElevation(g, new Rectangle(reach, reach, size, size), radius); }
        above = new Color[reach]; below = new Color[reach]; before = new Color[reach]; after = new Color[reach];
        for (int i = 0; i < reach; i++)
        {
            int middle = wide / 2;
            above[i] = halo.GetPixel(middle, i); below[i] = halo.GetPixel(middle, reach + size + i); before[i] = halo.GetPixel(i, middle); after[i] = halo.GetPixel(reach + size + i, middle);
        }
        for (int i = 0; i < Edge; i++)
        {
            top[i] = image.GetPixel(Corner, i); bottom[i] = image.GetPixel(Corner, size - 1 - i);
            left[i] = image.GetPixel(i, Corner); right[i] = image.GetPixel(size - 1 - i, Corner);
        }
    }

    internal void DrawShadow(Graphics g, Rectangle card, Rectangle clip)
    {
        int c = Corner, m = reach;
        for (int i = 0; i < m; i++)
        {
            Line(g, clip, above[i], card.Left + c, card.Top - m + i, card.Width - 2 * c, 1); Line(g, clip, below[i], card.Left + c, card.Bottom + i, card.Width - 2 * c, 1);
            Line(g, clip, before[i], card.Left - m + i, card.Top + c, 1, card.Height - 2 * c); Line(g, clip, after[i], card.Right + i, card.Top + c, 1, card.Height - 2 * c);
        }
        int side = m + c, far = halo.Width - side;
        Copy(g, clip, halo, side, card.Left - m, card.Top - m, 0, 0); Copy(g, clip, halo, side, card.Right - c, card.Top - m, far, 0);
        Copy(g, clip, halo, side, card.Left - m, card.Bottom - c, 0, far); Copy(g, clip, halo, side, card.Right - c, card.Bottom - c, far, far);
    }

    internal void Draw(Graphics g, Size size, Rectangle clip, Color fill)
    {
        int c = Corner, w = size.Width, h = size.Height;
        using (var brush = new SolidBrush(fill)) g.FillRectangle(brush, clip);
        // Most repaints (a scrolled strip, a label) never touch the outline.
        if (clip.Left >= c && clip.Right <= w - c ? clip.Top >= Edge && clip.Bottom <= h - Edge : clip.Top >= c && clip.Bottom <= h - c && clip.Left >= Edge && clip.Right <= w - Edge) return;
        for (int i = 0; i < Edge; i++)
        {
            Line(g, clip, top[i], c, i, w - 2 * c, 1); Line(g, clip, bottom[i], c, h - 1 - i, w - 2 * c, 1);
            Line(g, clip, left[i], i, c, 1, h - 2 * c); Line(g, clip, right[i], w - 1 - i, c, 1, h - 2 * c);
        }
        int far = image.Width - c;
        Part(g, clip, 0, 0, 0, 0); Part(g, clip, w - c, 0, far, 0); Part(g, clip, 0, h - c, 0, far); Part(g, clip, w - c, h - c, far, far);
    }
    private static void Line(Graphics g, Rectangle clip, Color color, int x, int y, int width, int height)
    {
        var line = new Rectangle(x, y, width, height);
        if (width > 0 && height > 0 && line.IntersectsWith(clip)) using (var brush = new SolidBrush(color)) g.FillRectangle(brush, line);
    }
    private void Part(Graphics g, Rectangle clip, int x, int y, int sx, int sy) { Copy(g, clip, image, Corner, x, y, sx, sy); }
    private static void Copy(Graphics g, Rectangle clip, Bitmap from, int side, int x, int y, int sx, int sy)
    {
        var place = new Rectangle(x, y, side, side);
        if (place.IntersectsWith(clip)) g.DrawImage(from, place, sx, sy, side, side, GraphicsUnit.Pixel);
    }
}

// Told when the page around it becomes the visible one or leaves the screen.
internal interface IPageAware { void PageActive(bool active); }

// A page that can be switched off without every control on it repainting at once,
// which is what the framework does for each child when Enabled changes.
internal class PagePanel : BufferedPanel
{
    // The scrollbar stays with Windows: it follows the pointer in a loop of its own, and the
    // page is better not moved about meanwhile. The new strip is painted right after each step.
    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg == 0x0115 && m.LParam == IntPtr.Zero) { PagePicture.Forget(); UiPaintBatch.FlushPending(this); }   // WM_VSCROLL
    }

    protected override void OnEnabledChanged(EventArgs e) { if (IsHandleCreated) Switch(this, Enabled); else base.OnEnabledChanged(e); }

    internal static void Switch(Control page, bool active)
    {
        EnableWindow(page.Handle, active);
        Tell(page, active);
    }
    private static void Tell(Control parent, bool active)
    {
        foreach (Control child in parent.Controls)
        {
            var aware = child as IPageAware; if (aware != null) aware.PageActive(active);
            // A control changed while its page was away catches up here.
            if (active && child.IsHandleCreated && IsWindowEnabled(child.Handle) != child.Enabled) { EnableWindow(child.Handle, child.Enabled); child.Invalidate(); }
            Tell(child, active);
        }
    }
    [DllImport("user32.dll")] private static extern bool EnableWindow(IntPtr window, bool enable);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr window);
}

internal static class UiIdle
{
    [StructLayout(LayoutKind.Sequential)] private struct LastInput { public uint Size, Time; }
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInput info);
    internal static int Milliseconds
    {
        get { var info = new LastInput { Size = 8 }; return GetLastInputInfo(ref info) ? unchecked((int)((uint)Environment.TickCount - info.Time)) : 0; }
    }
}
