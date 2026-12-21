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

// The last 24 hours in quarter-hour slots: green steady, amber slow or lossy,
// red dropped or disconnected, grey no record. Hovering a slot names it.
internal sealed class QualityStrip : Control
{
    private QualitySummary summary;
    private readonly ToolTip tip = new ToolTip { InitialDelay = 200, ReshowDelay = 100 };
    private int hover = -1;
    private Font axisFont;

    public QualityStrip()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Color.White;
        axisFont = new Font(UiFont.Family, 8.5f);
        AccessibleRole = AccessibleRole.Chart;
        AccessibleName = "近 24 小时网络质量";
    }

    internal QualitySummary Summary
    {
        get { return summary; }
        set { summary = value; if (value != null) AccessibleDescription = value.Headline; Invalidate(); }
    }

    private int BarHeight { get { return Math.Max(UiScale.Px(12), Height - UiScale.Px(20)); } }

    internal Rectangle Slot(int index)
    {
        float width = Width / (float)QualitySummary.Buckets;
        int left = (int)Math.Round(index * width), right = (int)Math.Round((index + 1) * width) - Math.Max(1, UiScale.Px(2));
        return new Rectangle(left, 0, Math.Max(1, right - left), BarHeight);
    }

    internal static Color Shade(string level)
    {
        switch (level)
        {
            case "good": return Color.FromArgb(120, 196, 160);
            case "slow": return Color.FromArgb(232, 172, 86);
            case "bad": return Color.FromArgb(214, 92, 80);
            default: return SurfaceColor.Border;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float radius = UiScale.Px(2f);
        for (int i = 0; i < QualitySummary.Buckets; i++)
        {
            QualityBucket bucket = summary == null ? null : summary.Slots[i];
            Rectangle r = Slot(i);
            using (var brush = new SolidBrush(Shade(bucket == null ? "none" : bucket.Level)))
            using (GraphicsPath path = Rounded(r, radius)) g.FillPath(brush, path);
            if (i == hover)
                using (var pen = new Pen(SurfaceColor.Ink, UiScale.Stroke(1.5f))) g.DrawRectangle(pen, r.Left, r.Top, r.Width - 1, r.Height - 1);
        }
        if (summary == null) return;
        var flags = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.Bottom;
        int axisTop = BarHeight + UiScale.Px(2);
        for (int i = 0; i < QualitySummary.Buckets; i += 24)
        {
            string label = summary.StartLocal.AddMinutes(i * QualitySummary.BucketMinutes).ToString("HH:mm");
            TextRenderer.DrawText(g, label, axisFont, new Rectangle(Slot(i).Left, axisTop, UiScale.Px(60), Height - axisTop), SurfaceColor.Faint, flags | TextFormatFlags.Left);
        }
        TextRenderer.DrawText(g, "现在", axisFont, new Rectangle(Width - UiScale.Px(60), axisTop, UiScale.Px(60), Height - axisTop), SurfaceColor.Faint, flags | TextFormatFlags.Right);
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

    internal static string Describe(QualitySummary s, int index)
    {
        QualityBucket b = s.Slots[index];
        DateTime from = s.StartLocal.AddMinutes(index * QualitySummary.BucketMinutes);
        string when = from.ToString("HH:mm") + "–" + from.AddMinutes(QualitySummary.BucketMinutes).ToString("HH:mm");
        if (b.Samples == 0) return when + "　没有记录（后台未运行、锁屏或睡眠）";
        var parts = new System.Collections.Generic.List<string>();
        if (b.Bad > 0) parts.Add("掉线或断网 " + b.Bad + " 次");
        parts.Add(s.GatewaySilent ? "网关不回应 Ping" : "网关 " + (b.GatewayMedian < 0 ? "无响应" : b.GatewayMedian + " ms"));
        if (b.PortalAverage >= 0) parts.Add("认证页 " + b.PortalAverage + " ms");
        if (b.Pings > 0 && !s.GatewaySilent) parts.Add("丢包 " + b.Lost + "/" + b.Pings);
        return when + "　" + String.Join(" · ", parts.ToArray());
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int index = -1;
        for (int i = 0; i < QualitySummary.Buckets; i++)
            if (Slot(i).Contains(e.Location)) { index = i; break; }
        if (index == hover) return;
        hover = index;
        Invalidate();
        if (index < 0 || summary == null) { tip.Hide(this); return; }
        tip.Show(Describe(summary, index), this, e.X + UiScale.Px(12), e.Y + UiScale.Px(16));
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        hover = -1;
        tip.Hide(this);
        Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { tip.Dispose(); if (axisFont != null) { axisFont.Dispose(); axisFont = null; } }
        base.Dispose(disposing);
    }
}