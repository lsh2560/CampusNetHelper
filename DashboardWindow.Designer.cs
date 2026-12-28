using System.Drawing;
using System.Windows.Forms;
using System.Linq;

internal sealed partial class DashboardWindow
{
    private TableLayoutPanel heroMetrics;
    private SurfacePanel heroMetricFrame;
    private Font metricWideFont, metricCompactFont;

    private void ResizeSidebarContent(Label footer)
    {
        bool compact = sidebar.Width < S(160);
        footer.Top = sidebar.Height - S(38);
        themeButton.SetBounds(compact ? (sidebar.Width - S(32)) / 2 : sidebar.Width - S(16 + 32), sidebar.Height - S(43), S(32), S(32));
        schoolChip.SetBounds(S(compact ? 12 : 16), sidebar.Height - S(110), sidebar.Width - S(compact ? 24 : 32), S(58));
        navigation.SetBounds(S(12), S(104), sidebar.Width - S(24), System.Math.Max(S(220), sidebar.Height - S(222)));
        // Menu spacing follows the logical height, so short windows keep every item visible.
        int height = UiScale.Logical(sidebar.Height);
        int gap = height < 700 ? 6 : height < 780 ? 10 : 14;
        if (navigation.Gap != gap) navigation.Gap = gap;
    }

    private static void FitCardContents(CardPanel card)
    {
        int margin = S(24);
        foreach (Control child in card.Controls)
        {
            var label = child as Label;
            if (label != null && !label.AutoSize && label.Right > card.ClientSize.Width - margin)
                label.Width = System.Math.Max(1, card.ClientSize.Width - label.Left - margin);
            if (child is Panel && child.Height == 1)
                child.Width = System.Math.Max(1, card.ClientSize.Width - child.Left - margin);
            var output = child as TextBox;
            if (output != null && output.ReadOnly && output.Multiline)
                output.Width = System.Math.Max(1, card.ClientSize.Width - output.Left - S(26));
        }
    }

    // Home metrics: latency, download speed and Wi-Fi signal, side by side.
    private void InitializeComponent()
    {
        metricWideFont = UiFont.Numeric(19.5f);
        metricCompactFont = UiFont.Numeric(12.5f);
        home.Disposed += delegate { metricWideFont.Dispose(); metricCompactFont.Dispose(); };
        heroMetrics = new TableLayoutPanel();
        heroMetrics.SuspendLayout();

        heroMetrics.Name = "HeroMetrics";
        heroMetrics.BackColor = Color.Transparent;
        heroMetrics.Margin = Padding.Empty;
        heroMetrics.ColumnCount = 3;
        heroMetrics.RowCount = 1;
        heroMetrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.34f));
        heroMetrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
        heroMetrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
        heroMetrics.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        pingText = new MetricValueLabel { Name = "LatencyValue", Text = "— ms", AutoSize = false, UseCompatibleTextRendering = false, TextAlign = ContentAlignment.MiddleLeft };
        heroDown = new MetricValueLabel { Name = "HeroDownloadValue", Text = "— B/s", AutoSize = false, UseCompatibleTextRendering = false, TextAlign = ContentAlignment.MiddleLeft };
        wifiValue = new MetricValueLabel { Name = "WifiSignalValue", Text = "—", AutoSize = false, UseCompatibleTextRendering = false, TextAlign = ContentAlignment.MiddleLeft };
        var values = new[] { pingText, heroDown, wifiValue };
        var captions = new[] { "延迟", "下载速度", "Wi-Fi 信号" };
        var symbols = new[] { UiSymbol.Clock, UiSymbol.Down, UiSymbol.Wifi };
        var tints = new[] { Color.White, Color.White, Color.White };
        for (int i = 0; i < 3; i++)
        {
            var column = new BufferedPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = Color.Transparent };
            var icon = new UiIcon { Symbol = symbols[i], Tint = tints[i], Bounds = R(14, 16, 32, 32) };
            var caption = new Label { Text = captions[i], Font = new Font("Microsoft YaHei UI", 9.5f), ForeColor = HeroSoft, BackColor = Color.Transparent, Bounds = R(56, 12, 160, 24), AutoEllipsis = true };
            if (i == 2) { wifiCaption = caption; caption.Name = "WifiSignalCaption"; }
            values[i].Font = metricWideFont; values[i].ForeColor = Color.White; values[i].BackColor = Color.Transparent; ((MetricValueLabel)values[i]).UnitColor = HeroSoft;
            values[i].Margin = Padding.Empty;
            values[i].Bounds = R(56, 36, 150, 40);
            column.Controls.Add(icon); column.Controls.Add(caption); column.Controls.Add(values[i]);
            Label value = values[i];
            column.Resize += delegate {
                // Narrow columns put the figure under the icon instead of squeezing it beside.
                bool compact = column.Width < S(190);
                int iconSize = S(compact ? 26 : 32);
                icon.SetBounds(S(compact ? 10 : 14), S(compact ? 12 : 16), iconSize, iconSize);
                int left = S(compact ? 44 : 56);
                caption.SetBounds(left, S(12), System.Math.Max(1, column.Width - left - S(6)), S(24));
                int valueLeft = compact ? S(12) : left, valueTop = S(compact ? 42 : 36);
                value.SetBounds(valueLeft, valueTop, System.Math.Max(1, column.Width - valueLeft - S(4)), System.Math.Max(1, column.Height - valueTop - S(2)));
            };
            if (i > 0) column.Controls.Add(new Panel { Bounds = new Rectangle(0, S(20), 1, S(46)), BackColor = Color.FromArgb(60, Color.White) });
            heroMetrics.Controls.Add(column, i, 0);
        }
        heroMetricFrame = new SurfacePanel { Name = "HeroMetricFrame", Fill = Color.FromArgb(30, Color.White), BackColor = Color.Transparent, Edge = Color.FromArgb(38, Color.White), Radius = 14, Padding = UiScale.Pad(6) };
        heroMetricFrame.Controls.Add(heroMetrics); heroMetrics.Dock = DockStyle.Fill; heroMetrics.Padding = Padding.Empty;
        hero.Controls.Add(heroMetricFrame);
        heroMetrics.ResumeLayout(false);
        heroMetrics.PerformLayout();
    }
}
