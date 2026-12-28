using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// One palette for every page, in a light and a dark version. Neutral cool greys carry
// the structure; the accent is reserved for actions, selection and live download data.
// Accent* are fills that carry white text; Blue* is the same hue used as text or icon,
// which has to be lighter on a dark card.
internal static class SurfaceColor
{
    internal static bool Dark { get; private set; }
    internal static Color Accent, AccentHover, AccentPressed, Blue, BlueHover, BluePressed, BlueTint, BlueTintPressed;
    internal static Color Green, GreenTint, Amber, AmberTint, Red;
    internal static Color Ink, Muted, Faint, NavText, Canvas, Card, Pale, Hover, Press, Border, Control, ControlHover, Disabled, DisabledText;
    internal static Color QualityGood, QualitySlow, QualityBad, Selection, Shadow;

    static SurfaceColor() { Apply(false); }

    // Colours are read when a control is built, so a change needs a new window.
    internal static void Apply(bool dark)
    {
        Dark = dark;
        Accent = Pick(0x2B5CE6, 0x3B6BF5); AccentHover = Pick(0x224DCB, 0x4F7CF8); AccentPressed = Pick(0x1B3EA6, 0x2D58D6);
        Blue = Pick(0x2B5CE6, 0x8AB0FF); BlueHover = Pick(0x224DCB, 0xA6C3FF); BluePressed = Pick(0x1B3EA6, 0xC3D6FF);
        BlueTint = Pick(0xEAF0FF, 0x1F2D4F); BlueTintPressed = Pick(0xD9E4FD, 0x2A3C68);
        Green = Pick(0x0F7B55, 0x4FCB93); GreenTint = Pick(0xE6F5EE, 0x15332A);
        Amber = Pick(0x9A5F12, 0xF0B45C); AmberTint = Pick(0xFFF4E3, 0x3A2E18); Red = Pick(0xB42318, 0xFF8D7E);
        Ink = Pick(0x141C30, 0xEAEEF7); Muted = Pick(0x586377, 0xA4AEC3); Faint = Pick(0x868FA2, 0x7F899F); NavText = Pick(0x3A465C, 0xC2CADB);
        Canvas = Pick(0xF4F6FA, 0x0F131B); Card = Pick(0xFFFFFF, 0x181E29); Pale = Pick(0xF6F8FC, 0x1F2633); Hover = Pick(0xF1F4F9, 0x232B3A); Press = Pick(0xE7ECF4, 0x2C3548);
        Border = Pick(0xE7EBF2, 0x2A3241); Control = Pick(0xD6DDE8, 0x3A4457); ControlHover = Pick(0xB9C3D4, 0x55627A); Disabled = Pick(0xF2F4F8, 0x1C2330); DisabledText = Pick(0x99A2B3, 0x667086);
        QualityGood = Pick(0x74C49C, 0x3E9E76); QualitySlow = Pick(0xE8AC56, 0xD0963F); QualityBad = Pick(0xD65C50, 0xE0695C);
        Selection = Pick(0xD2E0FB, 0x35508C); Shadow = Pick(0x101C36, 0x000000);
    }

    private static Color Pick(int light, int dark) { return Color.FromArgb(unchecked((int)0xFF000000) | (Dark ? dark : light)); }
    internal static bool IsAccent(Color color) { int v = color.ToArgb(); return v == Accent.ToArgb() || v == Blue.ToArgb(); }
}

internal static class UiTheme
{
    // "auto" follows Windows; anything unknown is treated the same way.
    internal static bool Resolve(string theme)
    {
        if (theme == "dark") return true;
        if (theme == "light") return false;
        try
        {
            object value = Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1);
            return value is int && (int)value == 0;
        }
        catch { return false; }
    }

    internal static void Apply(bool dark)
    {
        SurfaceColor.Apply(dark);
        AppUiTheme.Refresh();
        try { SetPreferredAppMode(dark ? 2 : 0); } catch { /* Windows before 1903: light scrollbars. */ }
    }

    // Native scrollbars follow the page.
    internal static void DarkenScrollbars(Control control)
    {
        if (SurfaceColor.Dark && control.IsHandleCreated) try { SetWindowTheme(control.Handle, "DarkMode_Explorer", null); } catch { }
    }
    [DllImport("uxtheme.dll", EntryPoint = "#135")] private static extern int SetPreferredAppMode(int mode);
    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] private static extern int SetWindowTheme(IntPtr window, string app, string ids);
}

internal static class UiFont
{
    internal const string Family = "Microsoft YaHei UI";
    private static string numeric;
    // Live figures use a squarer, engineered face when Windows has one, so
    // changing digits read like an instrument rather than body text.
    internal static string NumericFamily
    {
        get
        {
            if (numeric != null) return numeric;
            foreach (string candidate in new[] { "Bahnschrift SemiBold", "Segoe UI Semibold" })
            {
                try { using (var probe = new Font(candidate, 10f)) if (String.Equals(probe.Name, candidate, StringComparison.OrdinalIgnoreCase)) return numeric = candidate; }
                catch (ArgumentException) { }
            }
            return numeric = Family;
        }
    }
    internal static Font Numeric(float size)
    {
        string family = NumericFamily;
        return new Font(family, size, family == Family ? FontStyle.Bold : FontStyle.Regular);
    }
    internal static bool IsAscii(string text)
    {
        foreach (char c in text ?? "") if (c > 126 && c != '\u2014') return false;
        return true;
    }
}

internal static class UiSurface
{
    // The opaque colour actually visible behind a control. Cards are drawn
    // transparent, so their Fill (not their BackColor) is what sits behind.
    internal static Color Behind(Control control)
    {
        for (Control parent = control.Parent; parent != null; parent = parent.Parent)
        {
            var card = parent as CardPanel; if (card != null) return card.Fill;
            var surface = parent as SurfacePanel; if (surface != null) return surface.Fill;
            if (parent.BackColor.A == 255) return parent.BackColor;
        }
        return SurfaceColor.Card;
    }

    internal static CardPanel GradientCard(Control control, out Point offset)
    {
        offset = Point.Empty;
        for (Control c = control; c != null && c.Parent != null; c = c.Parent)
        {
            offset.Offset(c.Left, c.Top);
            var card = c.Parent as CardPanel;
            if (card != null) return card.Gradient == null ? null : card;
            if (c.Parent.BackColor.A == 255) return null;
        }
        return null;
    }

    // Fills a control with what is really behind it, including the status card's gradient.
    internal static void PaintBehind(Graphics g, Control control)
    {
        Point offset;
        CardPanel card = GradientCard(control, out offset);
        if (card == null) { using (var brush = new SolidBrush(Behind(control))) g.FillRectangle(brush, control.ClientRectangle); return; }
        var state = g.Save();
        g.TranslateTransform(-offset.X, -offset.Y);
        card.DrawPicture(g, new Rectangle(offset, control.Size));
        g.Restore(state);
    }

    // Soft two-layer elevation, painted by the page beneath each card so the
    // blur can extend past the card's own bounds.
    // The part that is really going to be used. ClipRectangle is the whole control when a
    // page is drawn in memory, although only a narrow strip of it may be wanted.
    internal static Rectangle Needed(PaintEventArgs e)
    {
        Rectangle area = Rectangle.Ceiling(e.Graphics.VisibleClipBounds); area.Inflate(1, 1); area.Intersect(e.ClipRectangle);
        return area;
    }

    internal static void AttachCardShadows(Control host)
    {
        host.Paint += delegate(object sender, PaintEventArgs e)
        {
            var g = e.Graphics; var state = g.Save(); Rectangle needed = Needed(e);
            try
            {
                foreach (Control child in host.Controls)
                {
                    var card = child as CardPanel;
                    if (card == null || !card.Visible || !card.Elevated || card.Width < 8 || card.Height < 8) continue;
                    Rectangle r = card.Bounds;
                    if (!Rectangle.Inflate(r, UiScale.Px(12), UiScale.Px(14)).IntersectsWith(needed)) continue;
                    CardSkin.Get(card.Radius, card.Fill, card.Stroke, host.BackColor.A == 255 ? host.BackColor : SurfaceColor.Canvas).DrawShadow(g, r, needed);
                }
            }
            finally { g.Restore(state); }
        };
    }
    // radius is logical (the card's Radius); the shadow scales with the display.
    internal static void DrawElevation(Graphics g, Rectangle r, int radius)
    {
        radius = UiScale.Px(radius);
        // Ambient: wide, very faint. Key: tight, slightly darker, offset down.
        int[] spread = { UiScale.Px(8), UiScale.Px(5), UiScale.Px(2) }; int[] alpha = { 4, 6, 9 };
        for (int i = 0; i < spread.Length; i++)
        {
            var layer = new Rectangle(r.X - spread[i] / 2, r.Y + spread[i] / 2, r.Width + spread[i] - 1, r.Height + spread[i] / 2 - 1);
            using (var path = CardPanel.MakePath(layer, radius + spread[i] / 2))
            using (var brush = new SolidBrush(Color.FromArgb(SurfaceColor.Dark ? alpha[i] * 4 : alpha[i], SurfaceColor.Shadow))) g.FillPath(brush, path);
        }
        using (var key = CardPanel.MakePath(new Rectangle(r.X, r.Y + 1, r.Width - 1, r.Height - 1), radius))
        using (var brush = new SolidBrush(Color.FromArgb(SurfaceColor.Dark ? 60 : 14, SurfaceColor.Shadow))) g.FillPath(brush, key);
    }
}

internal enum UiSymbol { None, Home, Pulse, User, Cloud, Tools, Settings, Info, Check, Down, Up, Clock, Laptop, Chart, File, Wrench, Play, Link, Globe, Speed, Copy, Stop, Wifi, List, Bulb, Refresh, External, Router, Shield, Game, School, Theme, Spark }

internal static class UiSymbols
{
    internal static Bitmap CreateImage(UiSymbol kind, Color color, int size)
    {
        var image = new Bitmap(size, size);
        using (Graphics g = Graphics.FromImage(image)) Draw(g, kind, new RectangleF(0, 0, size, size), color);
        return image;
    }
    internal static void Draw(Graphics graphics, UiSymbol kind, RectangleF bounds, Color color)
    {
        if (kind == UiSymbol.None || bounds.Width <= 0 || bounds.Height <= 0) return;
        var state = graphics.Save();
        try
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.TranslateTransform(bounds.X, bounds.Y);
            graphics.ScaleTransform(bounds.Width / 24F, bounds.Height / 24F);
            using (var p = new Pen(color, 1.9F) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            using (var b = new SolidBrush(color))
            {
                switch (kind)
                {
                    case UiSymbol.Home:
                        graphics.DrawLines(p, new[] { new PointF(3, 11), new PointF(12, 3), new PointF(21, 11) });
                        graphics.DrawLines(p, new[] { new PointF(5, 10), new PointF(5, 21), new PointF(10, 21), new PointF(10, 14), new PointF(14, 14), new PointF(14, 21), new PointF(19, 21), new PointF(19, 10) }); break;
                    case UiSymbol.Pulse:
                        graphics.DrawLines(p, new[] { new PointF(2, 12), new PointF(6, 12), new PointF(9, 4), new PointF(13, 21), new PointF(16, 9), new PointF(18, 12), new PointF(22, 12) }); break;
                    case UiSymbol.User:
                        graphics.DrawEllipse(p, 8, 3, 8, 8); graphics.DrawArc(p, 4, 13, 16, 13, 180, 180); graphics.DrawLine(p, 4, 19.5F, 20, 19.5F); break;
                    case UiSymbol.Cloud:
                        graphics.DrawArc(p, 3, 10, 10, 10, 90, 180); graphics.DrawArc(p, 7, 4, 12, 13, 180, 190); graphics.DrawArc(p, 15, 10, 7, 10, 270, 180); graphics.DrawLine(p, 7, 20, 18, 20); break;
                    case UiSymbol.Tools:
                        graphics.DrawRectangle(p, 3, 8, 18, 13); graphics.DrawRectangle(p, 8, 4, 8, 4); graphics.DrawLine(p, 3, 13, 21, 13); graphics.DrawLine(p, 10, 13, 14, 13); break;
                    case UiSymbol.Settings:
                        graphics.DrawEllipse(p, 5, 5, 14, 14); graphics.DrawEllipse(p, 9, 9, 6, 6);
                        for (int i = 0; i < 8; i++) { double a = i * Math.PI / 4; graphics.DrawLine(p, 12 + (float)Math.Cos(a) * 8, 12 + (float)Math.Sin(a) * 8, 12 + (float)Math.Cos(a) * 10, 12 + (float)Math.Sin(a) * 10); } break;
                    case UiSymbol.Info:
                        graphics.DrawEllipse(p, 3, 3, 18, 18); graphics.FillEllipse(b, 11, 6, 2, 2); graphics.DrawLine(p, 12, 11, 12, 17); break;
                    case UiSymbol.Check:
                        graphics.DrawLines(p, new[] { new PointF(5, 12), new PointF(10, 17), new PointF(19, 7) }); break;
                    case UiSymbol.Down: case UiSymbol.Up:
                        bool up = kind == UiSymbol.Up; graphics.DrawLine(p, 12, 4, 12, 20);
                        graphics.DrawLines(p, up ? new[] { new PointF(6, 10), new PointF(12, 4), new PointF(18, 10) } : new[] { new PointF(6, 14), new PointF(12, 20), new PointF(18, 14) }); break;
                    case UiSymbol.Clock:
                        graphics.DrawEllipse(p, 3, 3, 18, 18); graphics.DrawLines(p, new[] { new PointF(12, 7), new PointF(12, 12), new PointF(16, 14) }); break;
                    case UiSymbol.Laptop:
                        graphics.DrawRectangle(p, 5, 4, 14, 12); graphics.DrawLines(p, new[] { new PointF(5, 17), new PointF(2, 20), new PointF(22, 20), new PointF(19, 17) }); break;
                    case UiSymbol.Chart:
                        graphics.FillRectangle(b, 3, 12, 4, 9); graphics.FillRectangle(b, 10, 4, 4, 17); graphics.FillRectangle(b, 17, 8, 4, 13); break;
                    case UiSymbol.File:
                        graphics.DrawLines(p, new[] { new PointF(5, 3), new PointF(15, 3), new PointF(20, 8), new PointF(20, 21), new PointF(5, 21), new PointF(5, 3) });
                        graphics.DrawLines(p, new[] { new PointF(15, 3), new PointF(15, 8), new PointF(20, 8) }); graphics.DrawLine(p, 9, 12, 16, 12); graphics.DrawLine(p, 9, 16, 16, 16); break;
                    case UiSymbol.Wrench:
                        graphics.DrawArc(p, 12, 2, 9, 9, 40, 280); graphics.DrawLine(p, 13, 10, 4, 20); graphics.DrawLine(p, 9, 9, 2, 17); graphics.DrawLine(p, 2, 17, 4, 20); break;
                    case UiSymbol.Play: graphics.FillPolygon(b, new[] { new PointF(7, 3), new PointF(21, 12), new PointF(7, 21) }); break;
                    case UiSymbol.Link:
                        graphics.DrawArc(p, 2, 10, 13, 10, 35, 285); graphics.DrawArc(p, 10, 3, 12, 10, 215, 285); graphics.DrawLine(p, 8, 16, 16, 8); break;
                    case UiSymbol.Globe:
                        graphics.DrawEllipse(p, 2, 2, 20, 20); graphics.DrawEllipse(p, 8, 2, 8, 20); graphics.DrawLine(p, 3, 8, 21, 8); graphics.DrawLine(p, 3, 16, 21, 16); break;
                    case UiSymbol.Speed:
                        graphics.DrawArc(p, 3, 3, 18, 18, 140, 260); graphics.DrawLine(p, 12, 13, 17, 7); graphics.FillEllipse(b, 10, 11, 4, 4); graphics.DrawLine(p, 6, 9, 8, 10); break;
                    case UiSymbol.Copy:
                        graphics.DrawRectangle(p, 8, 7, 12, 14); graphics.DrawLines(p, new[] { new PointF(5, 17), new PointF(3, 17), new PointF(3, 3), new PointF(15, 3), new PointF(15, 5) }); break;
                    case UiSymbol.Stop: graphics.FillRectangle(b, 5, 5, 14, 14); break;
                    case UiSymbol.Wifi:
                        graphics.DrawArc(p, 1, 3, 22, 20, 220, 100); graphics.DrawArc(p, 5, 8, 14, 13, 220, 100); graphics.DrawArc(p, 9, 13, 6, 6, 220, 100); graphics.FillEllipse(b, 10, 19, 4, 4); break;
                    case UiSymbol.List:
                        for (int i = 0; i < 3; i++) { graphics.FillEllipse(b, 3, 5 + i * 6, 3, 3); graphics.DrawLine(p, 10, 6.5F + i * 6, 21, 6.5F + i * 6); } break;
                    case UiSymbol.Bulb:
                        graphics.DrawArc(p, 5, 2, 14, 15, 150, 240); graphics.DrawLine(p, 7, 13, 9, 18); graphics.DrawLine(p, 17, 13, 15, 18); graphics.DrawLine(p, 9, 18, 15, 18); graphics.DrawLine(p, 10, 21, 14, 21); break;
                    case UiSymbol.Refresh:
                        graphics.DrawArc(p, 3, 4, 18, 17, 40, 300); graphics.DrawLines(p, new[] { new PointF(17, 2), new PointF(21, 5), new PointF(16, 7) }); break;
                    case UiSymbol.External:
                        graphics.DrawLines(p, new[] { new PointF(11, 4), new PointF(4, 4), new PointF(4, 21), new PointF(21, 21), new PointF(21, 14) }); graphics.DrawLine(p, 11, 13, 21, 3); graphics.DrawLine(p, 15, 3, 21, 3); graphics.DrawLine(p, 21, 3, 21, 9); break;
                    case UiSymbol.Router:
                        graphics.DrawRectangle(p, 3, 13, 18, 7); graphics.DrawLine(p, 7, 12, 5, 3); graphics.DrawLine(p, 17, 12, 19, 3); graphics.FillEllipse(b, 6, 16, 2, 2); graphics.FillEllipse(b, 10, 16, 2, 2); break;
                    case UiSymbol.Game:
                        using (var body = CardPanel.MakePath(new Rectangle(2, 7, 20, 12), 6)) graphics.DrawPath(p, body);
                        graphics.DrawLine(p, 5, 13, 10, 13); graphics.DrawLine(p, 7.5F, 10.5F, 7.5F, 15.5F);
                        graphics.FillEllipse(b, 14.5F, 10.5F, 2.5F, 2.5F); graphics.FillEllipse(b, 17, 13.5F, 2.5F, 2.5F); break;
                    case UiSymbol.School:
                        graphics.DrawPolygon(p, new[] { new PointF(12, 4), new PointF(22.5F, 9.5F), new PointF(12, 15), new PointF(1.5F, 9.5F) });
                        graphics.DrawLines(p, new[] { new PointF(6, 12.5F), new PointF(6, 17.5F), new PointF(12, 20.5F), new PointF(18, 17.5F), new PointF(18, 12.5F) }); graphics.DrawLine(p, 22, 10, 22, 16); break;
                    case UiSymbol.Theme:
                        graphics.DrawEllipse(p, 3, 3, 18, 18); graphics.FillPie(b, 5F, 5F, 14F, 14F, -90, 180); break;
                    case UiSymbol.Spark:
                        graphics.FillPolygon(b, new[] { new PointF(10, 2), new PointF(12.4F, 8.6F), new PointF(19, 11), new PointF(12.4F, 13.4F), new PointF(10, 20), new PointF(7.6F, 13.4F), new PointF(1, 11), new PointF(7.6F, 8.6F) });
                        graphics.FillPolygon(b, new[] { new PointF(19, 14.5F), new PointF(20.1F, 17.4F), new PointF(23, 18.5F), new PointF(20.1F, 19.6F), new PointF(19, 22.5F), new PointF(17.9F, 19.6F), new PointF(15, 18.5F), new PointF(17.9F, 17.4F) }); break;
                    case UiSymbol.Shield:
                        graphics.DrawLines(p, new[] { new PointF(12, 2), new PointF(21, 6), new PointF(19, 16), new PointF(12, 22), new PointF(5, 16), new PointF(3, 6), new PointF(12, 2) }); break;
                }
            }
        }
        finally { graphics.Restore(state); }
    }
}

internal sealed class UiIcon : Control
{
    internal UiSymbol Symbol;
    internal bool Disc = true;
    internal bool Solid;     // the brand mark: a filled tile with a white glyph
    internal Color Tint = SurfaceColor.Blue;
    internal UiIcon() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true); BackColor = Color.Transparent; TabStop = false; }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        // Rounded tile rather than a circle: reads as a deliberate icon plate.
        if (Disc)
            using (var path = CardPanel.MakePath(new Rectangle(0, 0, Width - 1, Height - 1), Math.Max(4, (int)(Width * .28F))))
            using (var brush = new SolidBrush(Color.FromArgb(22, Tint))) e.Graphics.FillPath(brush, path);
        if (Solid)
            using (var path = CardPanel.MakePath(new Rectangle(0, 0, Width - 1, Height - 1), Math.Max(4, (int)(Width * .28F))))
            using (var brush = new LinearGradientBrush(new Rectangle(-1, -1, Width + 2, Height + 2), Color.FromArgb(74, 128, 255), Color.FromArgb(35, 74, 206), 50F)) e.Graphics.FillPath(brush, path);
        float inset = Disc ? Width * .25F : 1;
        UiSymbols.Draw(e.Graphics, Symbol, new RectangleF(inset, inset, Width - 2 * inset, Height - 2 * inset), Solid ? Color.White : Tint);
    }
}

internal sealed class StatusEmblem : Label
{
    private readonly UiTransition pulse;
    private string shown;
    internal StatusEmblem()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
        pulse = new UiTransition(this); pulse.Snap(1);
    }
    // One ring answers each real state change (online → needs login, etc.);
    // nothing loops while the state stays the same.
    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        if (pulse == null) return;
        if (shown != null && shown != Text && IsHandleCreated) { pulse.Snap(0); pulse.To(1, 720); }
        shown = Text;
    }
    protected override void OnPaintBackground(PaintEventArgs e)
    {
        UiSurface.PaintBehind(e.Graphics, this);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        Point offset;
        CardPanel card = UiSurface.GradientCard(this, out offset);
        if (card != null) { PaintOnGradient(e.Graphics, card.Gradient[0]); return; }
        bool good = Text == "✓";
        Color color = good ? SurfaceColor.Green : ForeColor;
        var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
        float size = Math.Min(Width, Height) - 1;
        var outer = new RectangleF((Width - size) / 2F, (Height - size) / 2F, size, size);
        using (var halo = new SolidBrush(Color.FromArgb(24, color))) g.FillEllipse(halo, outer);
        var face = RectangleF.Inflate(outer, -size * .17F, -size * .17F);
        double v = pulse == null ? 1 : pulse.Value;
        if (v < 1)
        {
            float grow = (float)(size * .17F * v);
            using (var ring = new Pen(Color.FromArgb((int)(110 * (1 - v)), color), 2F)) g.DrawEllipse(ring, RectangleF.Inflate(face, grow, grow));
        }
        using (var brush = new SolidBrush(color)) g.FillEllipse(brush, face);
        // A faint inner edge keeps the solid disc from looking stamped-on.
        using (var edge = new Pen(Color.FromArgb(36, Color.Black), 1F)) g.DrawEllipse(edge, RectangleF.Inflate(face, -.5F, -.5F));
        float glyph = face.Width * .5F;
        UiSymbols.Draw(g, good ? UiSymbol.Check : Text == "!" ? UiSymbol.Info : UiSymbol.Refresh,
            new RectangleF(face.X + (face.Width - glyph) / 2F, face.Y + (face.Height - glyph) / 2F, glyph, glyph), Color.White);
    }
    // On the coloured status card the badge is white and the mark takes the card's colour.
    private void PaintOnGradient(Graphics g, Color tone)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float size = Math.Min(Width, Height) - 1;
        var outer = new RectangleF((Width - size) / 2F, (Height - size) / 2F, size, size);
        using (var halo = new SolidBrush(Color.FromArgb(46, Color.White))) g.FillEllipse(halo, outer);
        var face = RectangleF.Inflate(outer, -size * .15F, -size * .15F);
        double v = pulse == null ? 1 : pulse.Value;
        if (v < 1)
            using (var ring = new Pen(Color.FromArgb((int)(150 * (1 - v)), Color.White), 2F)) g.DrawEllipse(ring, RectangleF.Inflate(face, (float)(size * .14F * v), (float)(size * .14F * v)));
        g.FillEllipse(Brushes.White, face);
        float glyph = face.Width * .5F;
        UiSymbols.Draw(g, Text == "✓" ? UiSymbol.Check : Text == "!" ? UiSymbol.Info : UiSymbol.Refresh,
            new RectangleF(face.X + (face.Width - glyph) / 2F, face.Y + (face.Height - glyph) / 2F, glyph, glyph), tone);
    }
    protected override void Dispose(bool disposing) { if (disposing && pulse != null) pulse.Dispose(); base.Dispose(disposing); }
}

internal sealed class SurfacePanel : BufferedPanel
{
    internal Color Fill = SurfaceColor.Pale;
    internal Color Edge = SurfaceColor.Border;
    internal int Radius = 10;
    internal SurfacePanel() { SetStyle(ControlStyles.SupportsTransparentBackColor, true); }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = CardPanel.MakePath(new Rectangle(0, 0, Math.Max(1, Width - 1), Math.Max(1, Height - 1)), UiScale.Px(Radius)))
        using (var b = new SolidBrush(Fill)) using (var p = new Pen(Edge)) { e.Graphics.FillPath(b, path); e.Graphics.DrawPath(p, path); }
        base.OnPaint(e);
    }
}

internal sealed class StatePill : Label
{
    internal Rectangle TextBounds { get { return new Rectangle(UiScale.Px(27), 0, Math.Max(0, Width - UiScale.Px(32)), Height); } }
    internal string DisplayText
    {
        get { using (Graphics graphics = CreateGraphics()) return DisplayValue(graphics); }
    }
    private string DisplayValue(IDeviceContext graphics)
    {
            string value = Text.TrimStart('●', ' ');
            if (Width < UiScale.Px(145)) {
                if (value.Contains("适配器已连接")) value = "已连接";
                else if (value.Contains("连接未就绪")) value = "未就绪";
                else if (value.Contains("读取")) value = "读取中";
            }
            if (value.StartsWith("后台监控") && TextRenderer.MeasureText(graphics, value, Font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width > TextBounds.Width)
                value = value.Substring(4);
            if (value.Contains("待检测") && TextRenderer.MeasureText(graphics, value, Font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width > TextBounds.Width)
                value = "待检测";
            return value;
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = CardPanel.MakePath(new Rectangle(0, 0, Math.Max(1, Width - 1), Math.Max(1, Height - 1)), Height / 2))
        using (var brush = new SolidBrush(Color.FromArgb(18, ForeColor))) e.Graphics.FillPath(brush, path);
        string value = DisplayValue(e.Graphics);
        int d = UiScale.Px(8);
        using (var dot = new SolidBrush(ForeColor)) e.Graphics.FillEllipse(dot, UiScale.Px(12), (Height - d) / 2, d, d);
        TextRenderer.DrawText(e.Graphics, value, Font, TextBounds, ForeColor,
            TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
    }
}

// Which school this copy is set up for; opens the school page.
internal sealed class SchoolChip : Control
{
    private bool hot;
    internal string Title = "", Detail = "";
    internal bool Ready, Compact;
    internal SchoolChip()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        Cursor = Cursors.Hand; TabStop = true; AccessibleRole = AccessibleRole.PushButton;
    }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hot = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hot = false; Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { e.Handled = true; OnClick(EventArgs.Empty); } }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; UiSurface.PaintBehind(g, this); g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = CardPanel.MakePath(new Rectangle(0, 0, Width - 1, Height - 1), UiScale.Px(12)))
        using (var brush = new SolidBrush(hot ? SurfaceColor.Hover : SurfaceColor.Card)) using (var pen = new Pen(Focused && ShowFocusCues ? SurfaceColor.Blue : SurfaceColor.Border)) { g.FillPath(brush, path); g.DrawPath(pen, path); }
        Color tint = Ready ? SurfaceColor.Blue : SurfaceColor.Amber;
        int plate = UiScale.Px(34), left = Compact ? (Width - plate) / 2 : UiScale.Px(11), top = (Height - plate) / 2;
        using (var path = CardPanel.MakePath(new Rectangle(left, top, plate, plate), UiScale.Px(10))) using (var brush = new SolidBrush(Color.FromArgb(26, tint))) g.FillPath(brush, path);
        float icon = UiScale.Px(18F);
        UiSymbols.Draw(g, UiSymbol.School, new RectangleF(left + (plate - icon) / 2F, top + (plate - icon) / 2F, icon, icon), tint);
        if (Compact) return;
        int text = left + plate + UiScale.Px(11), width = Math.Max(1, Width - text - UiScale.Px(24));
        var flags = TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
        using (var bold = new Font(UiFont.Family, 10f, FontStyle.Bold)) using (var small = new Font(UiFont.Family, 8.5f))
        {
            int first = TextRenderer.MeasureText(g, "校", bold, Size.Empty, flags).Height, second = TextRenderer.MeasureText(g, "校", small, Size.Empty, flags).Height;
            int y = (Height - first - second - UiScale.Px(2)) / 2;
            TextRenderer.DrawText(g, Title, bold, new Rectangle(text, y, width, first), SurfaceColor.Ink, flags);
            TextRenderer.DrawText(g, Detail, small, new Rectangle(text, y + first + UiScale.Px(2), width, second), Ready ? SurfaceColor.Muted : SurfaceColor.Amber, flags);
        }
        using (var pen = new Pen(SurfaceColor.Faint, UiScale.Stroke(1.5F)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
        {
            float k = UiScale.Factor, x = Width - UiScale.Px(17F), y = Height / 2F;
            g.DrawLines(pen, new[] { new PointF(x - 2 * k, y - 4 * k), new PointF(x + 2 * k, y), new PointF(x - 2 * k, y + 4 * k) });
        }
    }
}

// A borderless icon button for the window's small chores.
internal sealed class IconButton : Control
{
    private bool hot;
    internal UiSymbol Symbol;
    internal IconButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable, true);
        Cursor = Cursors.Hand; TabStop = true; AccessibleRole = AccessibleRole.PushButton;
    }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hot = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hot = false; Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { e.Handled = true; OnClick(EventArgs.Empty); } }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; UiSurface.PaintBehind(g, this); g.SmoothingMode = SmoothingMode.AntiAlias;
        if (hot || Focused && ShowFocusCues)
            using (var path = CardPanel.MakePath(new Rectangle(0, 0, Width - 1, Height - 1), UiScale.Px(8))) using (var brush = new SolidBrush(SurfaceColor.Press)) g.FillPath(brush, path);
        float size = UiScale.Px(17F);
        UiSymbols.Draw(g, Symbol, new RectangleF((Width - size) / 2F, (Height - size) / 2F, size, size), hot ? SurfaceColor.Ink : SurfaceColor.Muted);
    }
}

internal sealed class TimelineLabel : Label
{
    protected override void OnPaint(PaintEventArgs e)
    {
        if (String.IsNullOrWhiteSpace(Text)) return;
        string value = Text.TrimStart('●', ' ');
        Color dot = value.Contains("成功") || value.Contains("在线") ? SurfaceColor.Green : ForeColor.ToArgb() == UiColor.Ink.ToArgb() ? SurfaceColor.Blue : ForeColor;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        float axis = UiScale.Px(7F), halo = UiScale.Px(12F), core = UiScale.Px(6F);
        using (var p = new Pen(SurfaceColor.Border, UiScale.Stroke(1.5F))) e.Graphics.DrawLine(p, axis, 0, axis, Height);
        using (var brush = new SolidBrush(Color.FromArgb(36, dot))) e.Graphics.FillEllipse(brush, axis - halo / 2, (Height - halo) / 2, halo, halo);
        using (var b = new SolidBrush(dot)) e.Graphics.FillEllipse(b, axis - core / 2, (Height - core) / 2, core, core);
        var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
        int textLeft = UiScale.Px(28);
        if (value.Length > 12 && value[2] == ':' && value[5] == ':')
        {
            // The time column is measured, so it never collides with the message at large scale.
            int timeWidth = TextRenderer.MeasureText(e.Graphics, "00:00:00", Font, Size.Empty, TextFormatFlags.SingleLine).Width;
            int messageLeft = textLeft + timeWidth + UiScale.Px(12);
            TextRenderer.DrawText(e.Graphics, value.Substring(0, 8), Font, new Rectangle(textLeft, 0, timeWidth, Height), SurfaceColor.Muted, flags);
            TextRenderer.DrawText(e.Graphics, value.Substring(8).Trim(), Font, new Rectangle(messageLeft, 0, Math.Max(0, Width - messageLeft), Height), ForeColor, flags);
        }
        else TextRenderer.DrawText(e.Graphics, value, Font, new Rectangle(textLeft, 0, Math.Max(0, Width - textLeft), Height), ForeColor, flags);
    }
}

internal sealed class MetricValueLabel : Label
{
    private Font unitFont, textFont;
    private float unitSize;
    internal Color UnitColor = SurfaceColor.Muted;
    protected override void OnPaint(PaintEventArgs e)
    {
        string value = Text.Replace("延迟", "").TrimStart('↓', '↑', ' ').Trim();
        var flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
        int split = value.LastIndexOf(' ');
        if (!UiFont.IsAscii(value) || split <= 0)
        {
            // Status words such as “不可达” stay in the UI face, a step smaller.
            Font face = Font;
            if (!UiFont.IsAscii(value))
            {
                if (textFont == null || Math.Abs(textFont.Size - Font.Size * .78F) > .1F)
                { if (textFont != null) textFont.Dispose(); textFont = new Font(UiFont.Family, Font.Size * .78F, FontStyle.Bold); }
                face = textFont;
            }
            TextRenderer.DrawText(e.Graphics, value, face, ClientRectangle, ForeColor, flags | TextFormatFlags.EndEllipsis);
            return;
        }
        // Figure large, unit small and quiet: “12 ms”, “3.4 MB/s”.
        string number = value.Substring(0, split), unit = value.Substring(split + 1);
        if (unitFont == null || unitSize != Font.Size)
        { if (unitFont != null) unitFont.Dispose(); unitSize = Font.Size; unitFont = new Font(UiFont.Family, Math.Max(8.5F, Font.Size * .5F)); }
        Size numberSize = TextRenderer.MeasureText(e.Graphics, number, Font, Size.Empty, flags);
        TextRenderer.DrawText(e.Graphics, number, Font, new Rectangle(0, 0, Math.Min(Width, numberSize.Width), Height), ForeColor, flags);
        int baselineShift = (int)Math.Round(Font.Height * .28F);
        int gap = UiScale.Px(4);
        TextRenderer.DrawText(e.Graphics, unit, unitFont, new Rectangle(numberSize.Width + gap, baselineShift, Math.Max(0, Width - numberSize.Width - gap), Height - baselineShift),
            UnitColor, flags | TextFormatFlags.EndEllipsis);
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing) { if (unitFont != null) unitFont.Dispose(); if (textFont != null) textFont.Dispose(); }
        base.Dispose(disposing);
    }
}

internal sealed class QualityValueLabel : Label
{
    internal string Caption;
    internal UiSymbol Symbol;
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = CardPanel.MakePath(new Rectangle(0, 0, Width - 1, Height - 1), UiScale.Px(8)))
        using (var brush = new SolidBrush(SurfaceColor.Pale)) using (var pen = new Pen(SurfaceColor.Border))
        { e.Graphics.FillPath(brush, path); e.Graphics.DrawPath(pen, path); }
        float icon = UiScale.Px(22F);
        UiSymbols.Draw(e.Graphics, Symbol, new RectangleF(UiScale.Px(14F), (Height - icon) / 2F, icon, icon), ForeColor);
        // Caption width is measured: a fixed column let the value run into the caption at 150 %.
        var single = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine;
        int captionLeft = UiScale.Px(48);
        int captionWidth = Math.Max(UiScale.Px(56), TextRenderer.MeasureText(e.Graphics, Caption ?? "", Font, Size.Empty, single).Width);
        TextRenderer.DrawText(e.Graphics, Caption, Font, new Rectangle(captionLeft, 0, captionWidth, Height), SurfaceColor.Ink, single);
        string value = Text.Replace(Caption ?? "", "").Trim();
        int valueLeft = captionLeft + captionWidth + UiScale.Px(16);
        TextRenderer.DrawText(e.Graphics, value, Font, new Rectangle(valueLeft, 0, Math.Max(1, Width - valueLeft - UiScale.Px(12)), Height), SurfaceColor.Muted,
            single | TextFormatFlags.EndEllipsis);
    }
}

internal sealed class ConnectionRoute : Control
{
    internal bool Verified;
    internal ConnectionRoute() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true); BackColor = SurfaceColor.Card; TabStop = false; }
    protected override void OnPaint(PaintEventArgs e)
    {
        int size = Math.Min(UiScale.Px(34), Height - UiScale.Px(4)); float y = (Height - size) / 2F;
        int gap = UiScale.Px(6), ring = UiScale.Px(10);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using (var p = new Pen(Verified ? Color.FromArgb(120, SurfaceColor.Green) : SurfaceColor.ControlHover, UiScale.Stroke(1.6F)) { DashStyle = DashStyle.Dot })
            e.Graphics.DrawLine(p, size + gap, Height / 2, Width - size - gap, Height / 2);
        UiSymbols.Draw(e.Graphics, UiSymbol.Laptop, new RectangleF(0, y, size, size), SurfaceColor.Faint);
        UiSymbols.Draw(e.Graphics, UiSymbol.Globe, new RectangleF(Width - size, y, size, size), SurfaceColor.Faint);
        using (var b = new SolidBrush(Verified ? SurfaceColor.GreenTint : SurfaceColor.BlueTint)) e.Graphics.FillEllipse(b, (Width - size - ring) / 2F, y - ring / 2F, size + ring, size + ring);
        UiSymbols.Draw(e.Graphics, Verified ? UiSymbol.Check : UiSymbol.Link, new RectangleF((Width - size) / 2F + size * .2F, y + size * .2F, size * .6F, size * .6F), Verified ? SurfaceColor.Green : SurfaceColor.Blue);
    }
}

internal sealed class SampleSpark : Control
{
    private readonly List<double> samples = new List<double>();
    internal Color Line = SurfaceColor.Blue;
    internal int SampleCount { get { return samples.Count; } }
    internal SampleSpark() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true); BackColor = SurfaceColor.Pale; }
    internal void Reset() { samples.Clear(); Invalidate(); }
    internal void Add(double rate) { samples.Add(Math.Max(0, rate)); if (samples.Count > 80) samples.RemoveAt(0); Invalidate(); }
    protected override void OnPaint(PaintEventArgs e)
    {
        if (samples.Count < 2) return;
        double max = Math.Max(.001, samples.Max());
        var points = samples.Select((v, i) => new PointF(2 + i * (Width - 4F) / (samples.Count - 1), Height - 3 - (float)(v / max) * (Height - 8))).ToArray();
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using (var fill = new GraphicsPath()) using (var brush = new LinearGradientBrush(ClientRectangle, Color.FromArgb(40, Line), Color.FromArgb(2, Line), 90))
        using (var pen = new Pen(Line, 1.5F))
        {
            fill.AddLines(points); fill.AddLine(points.Last(), new PointF(Width - 2, Height)); fill.AddLine(new PointF(2, Height), points[0]);
            e.Graphics.FillPath(brush, fill); e.Graphics.DrawLines(pen, points);
        }
    }
}

// Native dropdown kept for keyboard, accessibility and the existing API; only
// the closed face and the list rows are drawn to match the rest of the app.
internal sealed class UiCombo : ComboBox
{
    private bool hot;
    internal UiCombo()
    {
        DropDownStyle = ComboBoxStyle.DropDownList; DrawMode = DrawMode.OwnerDrawFixed;
        ItemHeight = UiScale.Px(26); MaxDropDownItems = 10; IntegralHeight = false;
        Font = new Font(UiFont.Family, 10f); ForeColor = SurfaceColor.Ink; BackColor = SurfaceColor.Card;
        Cursor = Cursors.Hand;
    }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hot = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hot = false; Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override void OnDropDown(EventArgs e) { base.OnDropDown(e); Invalidate(); }
    protected override void OnDropDownClosed(EventArgs e) { base.OnDropDownClosed(e); Invalidate(); }
    // The choice shows at once, before anything that follows from it is worked out.
    protected override void OnSelectedIndexChanged(EventArgs e) { Invalidate(); Update(); PagePicture.Forget(); base.OnSelectedIndexChanged(e); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        // Windows asks for the closed face on its own at times, outside of painting.
        // It gets the whole face; half of it would be visible as a blink.
        if ((e.State & DrawItemState.ComboBoxEdit) != 0)
        {
            using (BufferedGraphics buffer = BufferedGraphicsManager.Current.Allocate(e.Graphics, ClientRectangle)) { PaintFace(buffer.Graphics); buffer.Render(e.Graphics); }
            return;
        }
        if (e.Index < 0 || e.Index >= Items.Count) return;
        bool selected = (e.State & DrawItemState.Selected) != 0;
        using (var back = new SolidBrush(selected ? SurfaceColor.BlueTint : SurfaceColor.Card)) e.Graphics.FillRectangle(back, e.Bounds);
        bool current = e.Index == SelectedIndex;
        TextRenderer.DrawText(e.Graphics, GetItemText(Items[e.Index]), Font,
            new Rectangle(e.Bounds.X + UiScale.Px(12), e.Bounds.Y, Math.Max(1, e.Bounds.Width - UiScale.Px(20)), e.Bounds.Height),
            selected || current ? SurfaceColor.BlueHover : SurfaceColor.Ink,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }
    protected override void WndProc(ref Message m)
    {
        const int WM_PAINT = 0x000F, WM_PRINTCLIENT = 0x0318, WM_ERASEBKGND = 0x0014;
        if (m.Msg == WM_ERASEBKGND) { m.Result = new IntPtr(1); return; }
        if (m.Msg == WM_PAINT || m.Msg == WM_PRINTCLIENT)
        {
            if (m.WParam != IntPtr.Zero)
            {
                using (Graphics g = Graphics.FromHdc(m.WParam)) PaintFace(g);
                if (m.Msg == WM_PAINT) ValidateRect(m.HWnd, IntPtr.Zero);
                m.Result = IntPtr.Zero; return;
            }
            PaintStruct ps;
            IntPtr dc = BeginPaint(m.HWnd, out ps);
            try
            {
                using (Graphics target = Graphics.FromHdc(dc))
                using (BufferedGraphics buffer = BufferedGraphicsManager.Current.Allocate(target, ClientRectangle))
                { PaintFace(buffer.Graphics); buffer.Render(target); }
            }
            finally { EndPaint(m.HWnd, ref ps); }
            m.Result = IntPtr.Zero; return;
        }
        base.WndProc(ref m);
    }
    private void PaintFace(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var behind = new SolidBrush(UiSurface.Behind(this))) g.FillRectangle(behind, ClientRectangle);
        var face = new Rectangle(0, 0, Math.Max(1, Width - 1), Math.Max(1, Height - 1));
        bool open = DroppedDown, focus = Focused;
        Color fill = !Enabled ? SurfaceColor.Disabled : hot && !open ? SurfaceColor.Hover : SurfaceColor.Card;
        Color edge = !Enabled ? SurfaceColor.Border : open || focus ? SurfaceColor.Blue : hot ? SurfaceColor.ControlHover : SurfaceColor.Control;
        using (var path = CardPanel.MakePath(face, UiScale.Px(7)))
        using (var brush = new SolidBrush(fill)) using (var pen = new Pen(edge)) { g.FillPath(brush, path); g.DrawPath(pen, path); }
        if ((open || focus) && Enabled)
            using (var ring = CardPanel.MakePath(Rectangle.Inflate(face, -1, -1), UiScale.Px(6)))
            using (var pen = new Pen(Color.FromArgb(70, SurfaceColor.Blue))) g.DrawPath(pen, ring);
        string text = SelectedIndex >= 0 && SelectedIndex < Items.Count ? GetItemText(Items[SelectedIndex]) : "";
        TextRenderer.DrawText(g, text, Font, new Rectangle(UiScale.Px(12), 0, Math.Max(1, Width - UiScale.Px(44)), Height), Enabled ? SurfaceColor.Ink : SurfaceColor.DisabledText,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        float k = UiScale.Factor, cx = Width - UiScale.Px(18F), cy = Height / 2F, d = open ? -1 : 1;
        using (var pen = new Pen(Enabled ? (open || hot ? SurfaceColor.Ink : SurfaceColor.Muted) : SurfaceColor.DisabledText, UiScale.Stroke(1.6F)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            g.DrawLines(pen, new[] { new PointF(cx - 4.5F * k, cy - 2.2F * k * d), new PointF(cx, cy + 2.3F * k * d), new PointF(cx + 4.5F * k, cy - 2.2F * k * d) });
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct PaintStruct
    {
        public IntPtr Hdc; public int Erase; public int Left, Top, Right, Bottom; public int Restore, IncUpdate;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] Reserved;
    }
    [DllImport("user32.dll")] private static extern IntPtr BeginPaint(IntPtr hwnd, out PaintStruct paint);
    [DllImport("user32.dll")] private static extern bool EndPaint(IntPtr hwnd, ref PaintStruct paint);
    [DllImport("user32.dll")] private static extern bool ValidateRect(IntPtr hwnd, IntPtr rect);
}

internal sealed class UiCheck : CheckBox
{
    private readonly UiTransition mark;
    private bool hot;
    internal UiCheck()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        mark = new UiTransition(this);
        Cursor = Cursors.Hand; ForeColor = SurfaceColor.Ink; Font = new Font(UiFont.Family, 10f);
    }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); mark.Snap(Checked ? 1 : 0); }
    protected override void OnCheckedChanged(EventArgs e) { base.OnCheckedChanged(e); if (mark != null) mark.To(Checked ? 1 : 0, 140); }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hot = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hot = false; Invalidate(); }
    public override Size GetPreferredSize(Size proposed)
    {
        Size text = TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        return new Size(text.Width + UiScale.Px(34), Math.Max(UiScale.Px(26), text.Height + UiScale.Px(8)));
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var behind = new SolidBrush(UiSurface.Behind(this))) g.FillRectangle(behind, ClientRectangle);
        double v = mark == null ? (Checked ? 1 : 0) : mark.Value;
        float k = UiScale.Factor;
        int box = UiScale.Px(18); int y = (Height - box) / 2;
        var r = new Rectangle(1, y, box, box);
        Color accent = Enabled ? SurfaceColor.Accent : SurfaceColor.DisabledText;
        Color fill = UiMotion.Mix(Enabled ? SurfaceColor.Card : SurfaceColor.Disabled, accent, v);
        Color edge = v > .5 ? accent : hot && Enabled ? SurfaceColor.Muted : SurfaceColor.ControlHover;
        using (var path = CardPanel.MakePath(r, UiScale.Px(5))) using (var brush = new SolidBrush(fill)) using (var pen = new Pen(edge, UiScale.Stroke(1.2F)))
        { g.FillPath(brush, path); g.DrawPath(pen, path); }
        if (v > .05)
            using (var pen = new Pen(Color.FromArgb((int)(255 * Math.Min(1, v * 1.4)), Color.White), UiScale.Stroke(2F)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                g.DrawLines(pen, new[] { new PointF(r.X + 4.5F * k, r.Y + 9.5F * k), new PointF(r.X + 7.8F * k, r.Y + 12.6F * k), new PointF(r.X + 13.6F * k, r.Y + 5.8F * k) });
        if (Focused && ShowFocusCues)
            using (var ring = CardPanel.MakePath(Rectangle.Inflate(r, UiScale.Px(2), UiScale.Px(2)), UiScale.Px(7))) using (var pen = new Pen(Color.FromArgb(110, SurfaceColor.Blue), UiScale.Stroke(2F))) g.DrawPath(pen, ring);
        int gap = UiScale.Px(10);
        TextRenderer.DrawText(g, Text, Font, new Rectangle(box + gap, 0, Math.Max(1, Width - box - gap), Height), Enabled ? ForeColor : SurfaceColor.DisabledText,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }
    protected override void Dispose(bool disposing) { if (disposing && mark != null) mark.Dispose(); base.Dispose(disposing); }
}

internal sealed class UiProgress : ProgressBar
{
    internal UiProgress()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var behind = new SolidBrush(UiSurface.Behind(this))) g.FillRectangle(behind, ClientRectangle);
        int h = Math.Max(UiScale.Px(4), Math.Min(UiScale.Px(8), Height - 2)); int y = (Height - h) / 2;
        var track = new Rectangle(0, y, Math.Max(1, Width - 1), h);
        using (var path = CardPanel.MakePath(track, h / 2)) using (var brush = new SolidBrush(SurfaceColor.Border)) g.FillPath(brush, path);
        double ratio = Maximum <= Minimum ? 0 : (Value - Minimum) / (double)(Maximum - Minimum);
        int width = (int)Math.Round(track.Width * Math.Max(0, Math.Min(1, ratio)));
        if (width >= h)
            using (var path = CardPanel.MakePath(new Rectangle(track.X, track.Y, width, h), h / 2)) using (var brush = new SolidBrush(SurfaceColor.Accent)) g.FillPath(brush, path);
    }
}

// Window controls drawn as vector glyphs; keeps the Label contract used by tests.
internal sealed class CaptionGlyph : Label
{
    internal CaptionGlyph() { SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Color back = BackColor.A == 255 ? BackColor : UiSurface.Behind(this);
        using (var brush = new SolidBrush(back)) g.FillRectangle(brush, ClientRectangle);
        g.SmoothingMode = SmoothingMode.None;
        int cx = Width / 2, cy = Height / 2;
        // Glyph geometry follows the display scale like the native caption buttons.
        int a = UiScale.Px(5), b = UiScale.Px(3), c = UiScale.Px(8), s = UiScale.Px(10);
        using (var pen = new Pen(ForeColor, (float)Math.Max(1, Math.Round(UiScale.Factor))))
        {
            if (Name == "WindowClose")
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.DrawLine(pen, cx - a, cy - a, cx + a, cy + a); g.DrawLine(pen, cx + a, cy - a, cx - a, cy + a);
            }
            else if (Name == "WindowMaximize")
            {
                Form window = FindForm();
                if (window != null && window.WindowState == FormWindowState.Maximized)
                {
                    g.DrawRectangle(pen, cx - a, cy - b, c, c);
                    g.DrawLines(pen, new[] { new Point(cx - b, cy - b), new Point(cx - b, cy - a), new Point(cx + a, cy - a), new Point(cx + a, cy + b), new Point(cx + b, cy + b) });
                }
                else g.DrawRectangle(pen, cx - a, cy - a, s, s);
            }
            else g.DrawLine(pen, cx - a, cy, cx + a, cy);
        }
    }
}

// A text link that answers the pointer: darker on hover, underline on press.
internal sealed class UiLink : Label
{
    private bool hot, down;
    internal UiLink()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
        Cursor = Cursors.Hand; ForeColor = SurfaceColor.Blue; BackColor = Color.Transparent; TabStop = false;
    }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hot = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hot = down = false; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); down = true; Invalidate(); }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); down = false; Invalidate(); }
    protected override void OnPaint(PaintEventArgs e)
    {
        bool right = TextAlign == ContentAlignment.MiddleRight || TextAlign == ContentAlignment.TopRight || TextAlign == ContentAlignment.BottomRight;
        var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        Size size = TextRenderer.MeasureText(e.Graphics, Text, Font, Size.Empty, flags);
        int inset = UiScale.Px(8);
        int textLeft = right ? Math.Max(0, Width - inset - size.Width) : inset;
        if (hot)
        {
            var pill = new Rectangle(Math.Max(0, textLeft - inset), 1, Math.Min(Width - 1, size.Width + 2 * inset), Math.Max(1, Height - 3));
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = CardPanel.MakePath(pill, UiScale.Px(6)))
            using (var brush = new SolidBrush(down ? SurfaceColor.BlueTintPressed : SurfaceColor.BlueTint)) e.Graphics.FillPath(brush, path);
        }
        TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(textLeft, 0, Math.Max(1, Width - textLeft), Height), hot ? SurfaceColor.BluePressed : ForeColor, flags);
    }
}
