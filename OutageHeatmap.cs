using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

// Weekday x hour grid of authentication drops over the last four weeks. Darker
// amber means more drops; hovering a cell names it.
internal sealed class OutageHeatmap : Control
{
    private OutageSummary summary;
    private readonly ToolTip tip = new ToolTip { InitialDelay = 200, ReshowDelay = 100 };
    private int hoverRow = -1, hoverHour = -1;
    private Font axisFont;

    public OutageHeatmap()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Color.White;
        axisFont = new Font(UiFont.Family, 8.5f);
    }

    internal OutageSummary Summary
    {
        get { return summary; }
        set { summary = value; Invalidate(); }
    }

    // Logical layout: day axis on the left, hour axis on top.
    private int AxisWidth { get { return UiScale.Px(40); } }
    private int HeaderHeight { get { return UiScale.Px(20); } }
    private int Gap { get { return UiScale.Px(3); } }

    internal Rectangle Cell(int row, int hour)
    {
        float cellWidth = (Width - AxisWidth) / 24f;
        float cellHeight = (Height - HeaderHeight) / 7f;
        int left = AxisWidth + (int)Math.Round(hour * cellWidth);
        int right = AxisWidth + (int)Math.Round((hour + 1) * cellWidth) - Gap;
        int top = HeaderHeight + (int)Math.Round(row * cellHeight);
        int bottom = HeaderHeight + (int)Math.Round((row + 1) * cellHeight) - Gap;
        return new Rectangle(left, top, Math.Max(1, right - left), Math.Max(1, bottom - top));
    }

    internal static Color Shade(int count, int max)
    {
        if (count <= 0 || max <= 0) return SurfaceColor.Pale;
        // Even one drop must be clearly visible; the busiest cell is full amber.
        double t = 0.3 + 0.7 * Math.Min(1.0, count / (double)max);
        Color a = SurfaceColor.AmberTint, b = SurfaceColor.Amber;
        return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(BackColor);
        var flags = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter;
        for (int hour = 0; hour < 24; hour += 3)
        {
            Rectangle cell = Cell(0, hour);
            TextRenderer.DrawText(g, hour.ToString(), axisFont, new Rectangle(cell.Left, 0, UiScale.Px(40), HeaderHeight - UiScale.Px(4)), SurfaceColor.Faint, flags | TextFormatFlags.Left);
        }
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float radius = UiScale.Px(3f);
        for (int row = 0; row < 7; row++)
        {
            Rectangle first = Cell(row, 0);
            TextRenderer.DrawText(g, OutageSummary.DayNames[row], axisFont, new Rectangle(0, first.Top, AxisWidth - UiScale.Px(6), first.Height), SurfaceColor.Muted, flags | TextFormatFlags.Left);
            for (int hour = 0; hour < 24; hour++)
            {
                int count = summary == null ? 0 : summary.Heat[row, hour];
                Rectangle cell = Cell(row, hour);
                using (GraphicsPath path = Rounded(cell, radius))
                {
                    using (var brush = new SolidBrush(Shade(count, summary == null ? 0 : summary.HeatMax))) g.FillPath(brush, path);
                    if (row == hoverRow && hour == hoverHour)
                        using (var pen = new Pen(SurfaceColor.Ink, UiScale.Stroke(1.5f))) g.DrawPath(pen, path);
                }
            }
        }
    }

    private static GraphicsPath Rounded(Rectangle r, float radius)
    {
        var path = new GraphicsPath();
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        if (d < 1) { path.AddRectangle(r); return path; }
        path.AddArc(r.Left, r.Top, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int row = -1, hour = -1;
        for (int r = 0; r < 7 && row < 0; r++)
            for (int h = 0; h < 24; h++)
                if (Cell(r, h).Contains(e.Location)) { row = r; hour = h; break; }
        if (row == hoverRow && hour == hoverHour) return;
        hoverRow = row; hoverHour = hour;
        Invalidate();
        if (row < 0) { tip.Hide(this); return; }
        int count = summary == null ? 0 : summary.Heat[row, hour];
        tip.Show(OutageSummary.DayNames[row] + " " + hour.ToString("00") + ":00–" + ((hour + 1) % 24).ToString("00") + ":00　" +
            (count == 0 ? "没有掉线" : "掉线 " + count + " 次"), this, e.X + UiScale.Px(12), e.Y + UiScale.Px(16));
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        hoverRow = hoverHour = -1;
        tip.Hide(this);
        Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { tip.Dispose(); if (axisFont != null) { axisFont.Dispose(); axisFont = null; } }
        base.Dispose(disposing);
    }
}
