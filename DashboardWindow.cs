using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Text;
using System.Threading;
using System.Windows.Forms;

// Legacy name kept for existing pages and tests; every value now comes from
// the single SurfaceColor palette so all pages share one material.
internal static class UiColor
{
    public static Color Ink { get { return SurfaceColor.Ink; } }
    public static Color Muted { get { return SurfaceColor.Muted; } }
    public static Color Blue { get { return SurfaceColor.Blue; } }
    public static Color Green { get { return SurfaceColor.Green; } }
    public static Color Purple { get { return SurfaceColor.Muted; } }
    public static Color Canvas { get { return SurfaceColor.Canvas; } }
    public static Color Pale { get { return SurfaceColor.Pale; } }
}

internal sealed class DiagnosisSnapshot
{
    internal string[] States, Details;
    internal string Summary, Latency, Loss, Advice;
}

internal sealed class CardPanel : Panel
{
    public int Radius = 16;
    private Color fill = SurfaceColor.Card;
    public Color Fill { get { return fill; } set { fill = value; BackColor = Elevated ? value : Color.Transparent; } }
    // The status card on the home page: two colours that say how the network is doing.
    private Color[] gradient;
    internal Color[] Gradient { get { return gradient; } set { gradient = value; DropPicture(); } }
    public Color Stroke = SurfaceColor.Border;
    internal bool Refined;
    // Top-level page cards float on a soft shadow painted by the page; inner
    // wells (Fill != White) stay flat.
    internal bool Elevated { get { return Fill.ToArgb() == SurfaceColor.Card.ToArgb(); } }
    private Rectangle lastPlace;
    private Bitmap picture;

    public CardPanel()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor | ControlStyles.ResizeRedraw, true);
        // Opaque: a transparent card is repainted from its page every time it moves,
        // which is every frame while scrolling.
        BackColor = fill;
    }

    protected override void OnPaintBackground(PaintEventArgs e) { if (!Elevated) base.OnPaintBackground(e); }
    protected override void OnPaint(PaintEventArgs e)
    {
        if (Gradient != null) DrawPicture(e.Graphics, UiSurface.Needed(e));
        else if (Elevated) CardSkin.Get(Radius, Fill, Stroke, PageColor).Draw(e.Graphics, Size, UiSurface.Needed(e), Fill);
        else
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath path = MakePath(new Rectangle(0, 0, Math.Max(1, Width - 1), Math.Max(1, Height - 1)), UiScale.Px(Radius)))
            using (Brush brush = new SolidBrush(Fill)) using (Pen pen = new Pen(Stroke)) { e.Graphics.FillPath(brush, path); e.Graphics.DrawPath(pen, path); }
        }
        base.OnPaint(e);
    }
    private Color PageColor { get { return Parent != null && Parent.BackColor.A == 255 ? Parent.BackColor : SurfaceColor.Canvas; } }

    // The coloured card is drawn once per size and colour, then copied; its labels and
    // buttons copy their own piece of the same picture.
    internal void DrawPicture(Graphics g, Rectangle area)
    {
        if (picture == null || picture.Size != Size)
        {
            DropPicture();
            picture = new Bitmap(Math.Max(1, Width), Math.Max(1, Height), System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using (Graphics p = Graphics.FromImage(picture))
            using (GraphicsPath path = MakePath(new Rectangle(0, 0, Math.Max(1, Width - 1), Math.Max(1, Height - 1)), UiScale.Px(Radius)))
            {
                p.Clear(PageColor); p.SmoothingMode = SmoothingMode.AntiAlias;
                UiSurface.DrawElevation(p, new Rectangle(0, 0, Width, Height), Radius);
                PaintGradient(p, path);
            }
        }
        area.Intersect(new Rectangle(Point.Empty, Size));
        if (area.Width > 0 && area.Height > 0) g.DrawImage(picture, area, area.X, area.Y, area.Width, area.Height, GraphicsUnit.Pixel);
    }
    private void DropPicture() { if (picture != null) { picture.Dispose(); picture = null; } }
    protected override void Dispose(bool disposing) { if (disposing) DropPicture(); base.Dispose(disposing); }

    // The colour wash with soft rings at the right edge, like a signal spreading from the card.
    private void PaintGradient(Graphics g, GraphicsPath path)
    {
        using (var brush = new LinearGradientBrush(new Rectangle(-1, -1, Math.Max(2, Width + 2), Math.Max(2, Height + 2)), Gradient[0], Gradient[1], 18F))
        { g.FillPath(brush, path); using (var pen = new Pen(brush)) g.DrawPath(pen, path); g.SetClip(path, CombineMode.Intersect); }
        for (int i = 0; i < 3; i++)
        {
            float r = UiScale.Px(110F + i * 74F);
            using (var pen = new Pen(Color.FromArgb(20 - i * 5, Color.White), UiScale.Px(26F))) g.DrawEllipse(pen, Width - UiScale.Px(70F) - r, UiScale.Px(10F) - r, 2 * r, 2 * r);
        }
    }

    // The shadow lives on the parent, outside these bounds; refresh both the old and new
    // footprint whenever the card is laid out again. Scrolling moves the page's pixels,
    // shadow included, so a card that kept its place on the page needs nothing.
    protected override void OnLocationChanged(EventArgs e) { base.OnLocationChanged(e); RefreshShadow(); }
    protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); RefreshShadow(); }
    private void RefreshShadow()
    {
        var scroller = Parent as ScrollableControl;
        Point scrolled = scroller == null ? Point.Empty : scroller.AutoScrollPosition;
        var place = new Rectangle(Left - scrolled.X, Top - scrolled.Y, Width, Height);
        if (place == lastPlace) return;
        if (Parent != null && Elevated)
        {
            int dx = UiScale.Px(10), dy = UiScale.Px(12);
            Rectangle old = lastPlace; old.Offset(scrolled);
            if (!lastPlace.IsEmpty) Parent.Invalidate(Rectangle.Inflate(old, dx, dy), false);
            Parent.Invalidate(Rectangle.Inflate(Bounds, dx, dy), false);
        }
        lastPlace = place;
    }

    public static GraphicsPath MakePath(Rectangle r, int radius)
    {
        int d = Math.Max(2, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
        var path = new GraphicsPath();
        path.AddArc(r.Left, r.Top, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}


internal sealed partial class DashboardWindow : Form
{
    internal const string HomePage = "首页", GamePage = "游戏模式", CheckupPage = "体检与报告", SettingsPage = "设置", NetCarePage = "AI 诊断";
    // Reached from Settings; it keeps the Settings item selected in the sidebar.
    internal const string ToolsPage = "高级工具", SchoolPage = "我的学校";
    internal static readonly string[] NavigationPages = { HomePage, NetCarePage, GamePage, CheckupPage, SettingsPage };
    internal const string AppName = "稳连";
    internal static string VersionText { get { return "v" + typeof(DashboardWindow).Assembly.GetName().Version.ToString(3); } }

    private readonly WheelRouter wheel;
    private readonly Panel sidebar = new BufferedPanel();
    private readonly Panel content = new BufferedPanel();
    private readonly Panel home = new PagePanel();
    private Panel otherPage = new PagePanel();
    private sealed class PageSurface
    {
        internal Panel Panel;
        internal Label Title, Body;
    }
    private readonly Dictionary<string, PageSurface> pageCache = new Dictionary<string, PageSurface>();
    private Size arrangedSize;
    private string arrangedPage;
    private Size homeArranged;
    private bool building = true;
    private readonly bool startLiveServices;
    private bool waitingForPresentation, presentationQueued, liveServicesStarted;
    private bool firstPresentationComplete;
    private bool windowLayoutParked;
    private bool nativeRestoreDispatch;
    private Size nativeRestoreSize;
    private bool restoredPaintQueued;
    private SpeedSample lastSpeedSample;
    private WifiStatus lastWifi;
    private bool linkWireless;
    private int wifiRoamCount;
    private string wifiLastBssid;
    private WindowCaptionPanel captionBar;
    // Layout values below are logical pixels (100 % scaling); S()/R() convert them.
    private const int ResizeBorder = 8, TitleBarHeight = 40, SidebarWidth = 232, CompactSidebarWidth = 80, PageMaxWidth = 1360;
    // Below this logical window width the sidebar folds to icons, giving the page the room.
    private const int CompactBelow = 1100;
    private bool sidebarCompact;
    private UiIcon brandMark;
    private Label[] sidebarTexts = new Label[0];
    private static int S(int logical) { return UiScale.Px(logical); }
    private static Rectangle R(int x, int y, int width, int height) { return UiScale.Rect(x, y, width, height); }
    private static int Caption { get { return S(TitleBarHeight); } }
    // Content column of the non-home pages: centred and capped, so a maximised
    // window gets calm margins instead of very long lines.
    private void PageFrame(out int left, out int width)
    {
        // The scrollbar gets its own strip, so cards never touch it.
        int visible = content.Width - SystemInformation.VerticalScrollBarWidth;
        width = Math.Min(Math.Max(1, visible - S(32)), S(PageMaxWidth));
        left = Math.Max(S(18), (visible - width) / 2);
    }
    private SpeedupView speedup;
    internal Func<CampusStabilityMonitor> StabilityFactory = delegate { return new CampusStabilityMonitor(); };
    private AnimatedNavigationMenu navigation;
    private readonly List<Image> navigationImages = new List<Image>();
    private bool selectingNavigation;
    private readonly NetworkSpeedMonitor speedMonitor = new NetworkSpeedMonitor();
    private readonly System.Windows.Forms.Timer liveTimer = new System.Windows.Forms.Timer();
    private readonly Stopwatch refreshClock = Stopwatch.StartNew();
    private CardPanel hero, gameCard, eventsCard, outageCard, qualityCard;
    private QualityStrip qualityStrip;
    private Label[] qualityValues;
    private Label qualityHeadline;
    private DateTime qualityStamp = DateTime.MaxValue;
    private string qualitySlot = "";
    private OutageHeatmap outageHeatmap;
    private Label[] outageValues;
    private Label outageHeadline;
    private DateTime outageStamp = DateTime.MaxValue, outageDay;
    private Label statusIcon, statusTitle, statusDetail;
    private Label pingText, heroDown, wifiValue, wifiCaption;
    private Label pageTitle, pageBody;
    private Label diagnosisSummary, diagnosisLatency, diagnosisLoss, diagnosisAdvice;
    private Label[] diagnosisStates, diagnosisDetails;
    private FlatAction diagnosisRun, diagnosisRetry;
    private DiagnosisSnapshot lastDiagnosis;
    private Label[] recentLines;
    private FlatAction loginButton, repairButton, gameButton;
    private string currentPage = HomePage;
    private bool updatingSettings;
    private NotifyIcon trayIcon;
    private bool exitingFromTray;
    private bool probing;
    private bool authenticating;
    private bool diagnosing;
    private bool diagnosisNetworkPending;
    private bool arranging;
    private long lastProbeMs = -60000, lastDetailsMs = -5000, lastLogMs = -10000, lastPingMs = -60000, lastWifiMs = -2000;
    private PortalState localPortal = PortalState.Unknown;
    private DateTime localObservedAt = DateTime.MinValue;
    private LinkState currentLinkState = LinkState.Disconnected;
    private string currentLinkIdentity = "";

    public DashboardWindow() : this(true) { }

    internal DashboardWindow(bool startServices)
    {
        startLiveServices = startServices;
        SuspendLayout();
        content.SuspendLayout(); sidebar.SuspendLayout(); home.SuspendLayout();
        AppUiTheme.Initialize();
        // Keep one screen-sized paint buffer instead of allocating one per repaint.
        BufferedGraphicsManager.Current.MaximumBuffer = new Size(SystemInformation.VirtualScreen.Width + 1, SystemInformation.VirtualScreen.Height + 1);
        wheel = new WheelRouter(this);
        Opacity = 0; waitingForPresentation = true;
        try { UiMotion.Configure(AppSettings.Load().reduceAnimations); } catch { UiMotion.Configure(false); }
        Text = AppName + " · 校园网助手";
        AutoScaleMode = AutoScaleMode.None;
        Font = new Font("Microsoft YaHei UI", 10.5f);
        BackColor = SurfaceColor.Canvas;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        Rectangle work = Screen.PrimaryScreen.WorkingArea;
        // Logical 960x620 minimum and 1280x820 default, scaled to the display and
        // kept inside the work area on small or highly scaled screens.
        MinimumSize = new Size(Math.Min(S(960), work.Width), Math.Min(S(620), work.Height));
        MaximizedBounds = work;
        Size = new Size(Math.Max(MinimumSize.Width, Math.Min(S(1280), (int)(work.Width * .92))),
            Math.Max(MinimumSize.Height, Math.Min(S(820), (int)(work.Height * .92))));
        if (File.Exists(AppPaths.IconFile)) Icon = new Icon(AppPaths.IconFile);
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Padding = new Padding(S(ResizeBorder));

        sidebar.Dock = DockStyle.Left;
        sidebar.Width = S(SidebarWidth);
        sidebar.BackColor = SurfaceColor.Canvas;
        sidebar.Paint += PaintSidebar;
        Controls.Add(sidebar);
        BuildSidebar();

        content.Dock = DockStyle.Fill;
        content.BackColor = SurfaceColor.Canvas;
        Controls.Add(content);
        content.BringToFront();
        BuildTitleBar();
        home.BackColor = UiColor.Canvas;
        home.AutoScroll = true;
        UiSurface.AttachCardShadows(home);
        content.Controls.Add(home);
        BuildHome();
        otherPage.BackColor = UiColor.Canvas;
        otherPage.AutoScroll = true;
        otherPage.Visible = false;
        UiSurface.AttachCardShadows(otherPage);
        content.Controls.Add(otherPage);
        BuildOtherPage();

        content.Resize += delegate { ArrangePages(); if (!building && !arranging) PlaceActivePage(); };
        Resize += delegate
        {
            if (building) return;
            // Keep the existing opaque surface and styles while Windows performs
            // its native taskbar minimize/restore animation.
            if (WindowState == FormWindowState.Minimized) return;
            Padding next = WindowState == FormWindowState.Normal ? new Padding(S(ResizeBorder)) : Padding.Empty;
            if (Padding != next) Padding = next;
            UpdateSidebarMode();
            ArrangePages();
            PlaceActivePage();
            if (waitingForPresentation) QueuePresentation();
        };
        UpdateTrayIcon();
        FormClosing += DashboardFormClosing;
        FormClosed += delegate { if (startLiveServices && reopenPage == null) ConnectionMonitor.OnWindowClosed(exitingFromTray); liveTimer.Stop(); if (trayIcon != null) trayIcon.Dispose(); if (stabilityView != null) stabilityView.Stop(); foreach (Image image in navigationImages) image.Dispose(); };
        liveTimer.Interval = 1000;
        liveTimer.Tick += LiveTick;
        UpdateSidebarMode();
        building = false;
        home.ResumeLayout(false); sidebar.ResumeLayout(false); content.ResumeLayout(false); ResumeLayout(true);
        ShowPage(HomePage);
    }

    protected override void OnShown(EventArgs e)
    {
        // Create/lay out the complete first surface before starting live work.
        using (new UiPaintBatch(this)) { ArrangePages(); base.OnShown(e); }
        QueuePresentation();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        WindowBehavior.PaintClassBackground(this, SurfaceColor.Canvas);
    }

    protected override void SetVisibleCore(bool value)
    {
        if (value && !IsDisposed && !firstPresentationComplete) { waitingForPresentation = true; Opacity = 0; }
        base.SetVisibleCore(value);
        if (value && !building && IsHandleCreated && !firstPresentationComplete) QueuePresentation();
    }

    private void QueuePresentation()
    {
        if (presentationQueued || !IsHandleCreated || IsDisposed) return;
        presentationQueued = true;
        BeginInvoke((MethodInvoker)delegate {
            presentationQueued = false;
            if (IsDisposed || !Visible || WindowState == FormWindowState.Minimized) return;
            // Opened for a certain page: go there before anything can be seen.
            if (requestedPage != null) { string page = requestedPage; requestedPage = null; ShowPage(page); }
            ArrangePages(); PlaceActivePage();
            // Paint the complete, already-created child tree while the window is
            // fully transparent, then expose it at full opacity in one step.
            // This is a readiness gate, never a fade or a timed entrance effect.
            UiPaintBatch.Render(this);
            Opacity = 1; waitingForPresentation = false; firstPresentationComplete = true;
            WindowCurtain.Drop();
            if (startLiveServices && !liveServicesStarted)
            {
                liveServicesStarted = true;
                BeginInvoke((MethodInvoker)delegate {
                    if (IsDisposed) return;
                    TryStartMonitor(); liveTimer.Start(); LiveTick(this, EventArgs.Empty);
                    ListenForOpenRequests();
                    WarmPagesWhenIdle();
                });
            }
        });
    }

    // x, y, width and height are logical pixels. The height never drops below
    // one rendered line, so a larger font cannot clip its own text.
    private static Label Label(string text, int size, bool bold, Color color, int x, int y, int width, int height)
    {
        Font font = new Font("Microsoft YaHei UI", Math.Max(9.5f, size), bold ? FontStyle.Bold : FontStyle.Regular);
        int lineHeight = TextRenderer.MeasureText("校园网", font).Height + S(2);
        return new Label { Text = text, Font = font,
            ForeColor = color, BackColor = Color.Transparent, Location = UiScale.Pt(x, y), Size = new Size(S(width), Math.Max(S(height), lineHeight)),
            AutoEllipsis = true, UseCompatibleTextRendering = false };
    }

    private static FlatAction Button(string text, Color fill, Color color, int x, int y, int width, int height)
    {
        bool primary = SurfaceColor.IsAccent(fill);
        return new FlatAction { Text = text, BackColor = primary ? SurfaceColor.Accent : SurfaceColor.Card, ForeColor = primary ? Color.White : UiColor.Ink, Location = UiScale.Pt(x, y), Size = UiScale.Sz(width, height),
            Refined = true, Radius = 10 };
    }

    private static CardPanel Card(Panel parent)
    {
        var card = new CardPanel { Refined = true, Radius = 16, Stroke = SurfaceColor.Border };
        parent.Controls.Add(card);
        return card;
    }

    // Card heading: a small tinted icon plate followed by the title.
    private static Label Heading(CardPanel card, UiSymbol symbol, string title)
    {
        card.Controls.Add(new UiIcon { Symbol = symbol, Bounds = R(20, 18, 36, 36) });
        Label label = Label(title, 13, true, SurfaceColor.Ink, 68, 23, 300, 30);
        card.Controls.Add(label);
        return label;
    }

    private void PaintSidebar(object sender, PaintEventArgs e)
    {
        using (var brush = new SolidBrush(sidebar.BackColor))
            e.Graphics.FillRectangle(brush, sidebar.ClientRectangle);
    }

    private void BuildSidebar()
    {
        // Brand block: mark, name and a quieter subtitle, each on its own line height.
        brandMark = new UiIcon { Name = "BrandMark", Symbol = UiSymbol.Wifi, Solid = true, Bounds = R(22, 26, 44, 44) };
        sidebar.Controls.Add(brandMark);
        Label brand = Label(AppName, 16, true, UiColor.Ink, 78, 20, SidebarWidth - 90, 32);
        brand.Name = "BrandName"; sidebar.Controls.Add(brand);
        Label brandLine = Label("校园网助手 · " + VersionText, 9, false, SurfaceColor.Muted, 79, 52, SidebarWidth - 90, 22);
        brandLine.Name = "BrandSubtitle"; sidebar.Controls.Add(brandLine);
        navigation = new AnimatedNavigationMenu {
            Bounds = R(12, 112, SidebarWidth - 24, 300), Font = new Font("Microsoft YaHei UI", 11.5f),
            BackColor = sidebar.BackColor, ForeColor = SurfaceColor.NavText, ForeActive = SurfaceColor.BlueHover,
            BackHover = SurfaceColor.Press, BackActive = SurfaceColor.Card,
            Radius = 10, Gap = 18, itemMargin = 6, InlineIndent = 16, MouseRightCtrl = false
        };
        UiSymbol[] menuSymbols = { UiSymbol.Home, UiSymbol.Spark, UiSymbol.Game, UiSymbol.Pulse, UiSymbol.Settings };
        for (int i = 0; i < NavigationPages.Length; i++)
        {
            // Rendered at the display size so the menu glyphs stay sharp instead of being stretched.
            Image icon = UiSymbols.CreateImage(menuSymbols[i], SurfaceColor.Muted, S(24));
            Image selected = UiSymbols.CreateImage(menuSymbols[i], SurfaceColor.Blue, S(24));
            navigationImages.Add(icon); navigationImages.Add(selected);
            navigation.Items.Add(new AntdUI.MenuItem { Text = NavigationPages[i], ID = NavigationPages[i], Tag = NavigationPages[i], Icon = icon, IconActive = selected });
        }
        navigation.ItemClick += delegate(object sender, AntdUI.MenuItemEventArgs e) { if (!selectingNavigation) ShowPage(e.Item.Text); };
        sidebar.Controls.Add(navigation);
        schoolChip = new SchoolChip { Name = "SidebarSchool", AccessibleName = "我的学校", Bounds = R(16, 0, SidebarWidth - 32, 58) };
        schoolChip.Click += delegate { ShowPage(SchoolPage); };
        sidebar.Controls.Add(schoolChip);
        Label footer = Label("非官方 · 默认只存本机", 9, false, SurfaceColor.Faint, 20, 0, SidebarWidth - 72, 22);
        footer.Name = "SidebarFooter";
        sidebar.Controls.Add(footer);
        themeButton = new IconButton { Name = "SidebarTheme", Symbol = UiSymbol.Theme, AccessibleName = "切换浅色或深色", Size = UiScale.Sz(32, 32) };
        themeButton.Click += delegate { ChangeTheme(SurfaceColor.Dark ? "light" : "dark"); };
        sidebar.Controls.Add(themeButton);
        sidebarTexts = new[] { brand, brandLine, footer };
        RefreshSchoolChip();
        navigation.TooltipConfig = new AntdUI.TooltipConfig { Font = new Font(UiFont.Family, 10f) };
        sidebar.Resize += delegate { ResizeSidebarContent(footer); };
        ResizeSidebarContent(footer);
    }

    // Full sidebar on wide windows; on narrow ones only the icons remain (with tooltips),
    // so the page keeps a readable width instead of squeezing into one column early.
    private void UpdateSidebarMode()
    {
        if (navigation == null || WindowState == FormWindowState.Minimized) return;
        bool compact = UiScale.Logical(Width) < CompactBelow;
        int width = S(compact ? CompactSidebarWidth : SidebarWidth);
        if (compact == sidebarCompact && sidebar.Width == width) return;
        sidebarCompact = compact;
        foreach (Label text in sidebarTexts) text.Visible = !compact;
        schoolChip.Compact = compact; schoolChip.Invalidate();
        brandMark.Bounds = compact ? R((CompactSidebarWidth - 44) / 2, 26, 44, 44) : R(22, 26, 44, 44);
        navigation.Collapsed = compact;
        sidebar.Width = width;
        sidebar.Invalidate();
    }

    private void BuildTitleBar()
    {
        var bar = captionBar = new WindowCaptionPanel { Name = "WindowTitleBar", Dock = DockStyle.Top, Height = Caption, BackColor = SurfaceColor.Canvas };
        content.Controls.Add(bar);
        bar.BringToFront();
        Label close = new CaptionGlyph { Text = "×", ForeColor = UiColor.Ink, BackColor = Color.Transparent, Size = UiScale.Sz(46, 38) };
        Label max = new CaptionGlyph { Text = "□", ForeColor = UiColor.Ink, BackColor = Color.Transparent, Size = UiScale.Sz(46, 38) };
        Label min = new CaptionGlyph { Text = "−", ForeColor = UiColor.Ink, BackColor = Color.Transparent, Size = UiScale.Sz(46, 38) };
        close.Name = "WindowClose"; close.AccessibleName = "关闭窗口";
        max.Name = "WindowMaximize"; max.AccessibleName = "最大化或还原窗口";
        min.Name = "WindowMinimize"; min.AccessibleName = "最小化窗口";
        foreach (Label item in new[] { min, max, close })
        {
            item.TextAlign = ContentAlignment.MiddleCenter;
            item.Cursor = Cursors.Hand;
            bar.Controls.Add(item);
        }
        bar.Resize += delegate
        {
            close.Left = bar.Width - S(50); max.Left = bar.Width - S(100); min.Left = bar.Width - S(150);
        };
        close.Click += delegate { Close(); };
        max.Click += delegate { WindowBehavior.ToggleMaximize(this); };
        min.Click += delegate { WindowBehavior.Minimize(this); };
        foreach (Label item in new[] { min, max, close })
        {
            Label caption = item;
            caption.MouseEnter += delegate { caption.BackColor = caption == close ? Color.FromArgb(196, 43, 28) : SurfaceColor.Press; caption.ForeColor = caption == close ? Color.White : UiColor.Ink; };
            caption.MouseLeave += delegate { caption.BackColor = Color.Transparent; caption.ForeColor = UiColor.Ink; };
            caption.MouseDown += delegate { if (caption.BackColor.A == 255) caption.BackColor = caption == close ? Color.FromArgb(160, 34, 22) : SurfaceColor.Control; };
            caption.MouseUp += delegate { if (caption.BackColor.A == 255) caption.BackColor = caption == close ? Color.FromArgb(196, 43, 28) : SurfaceColor.Press; };
        }
    }

    private void UpdateWindowRegion()
    {
        Region = null;
    }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams parameters = WindowBehavior.ApplyStyles(base.CreateParams);
            // Buffer the painted containers locally. Persistent whole-window
            // descendant buffering did not eliminate the observed DWM flash.
            return parameters;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x001A) UiMotion.Configure(UiMotion.Reduced); // WM_SETTINGCHANGE
        if (m.Msg == 0x0005 && (m.WParam.ToInt64() == 0 || m.WParam.ToInt64() == 2) && (windowLayoutParked || nativeRestoreDispatch))
        {
            // A state-only WINDOWPOS notification can precede the actual
            // restored rectangle. Do not lay out the legacy iconic bounds.
            if (windowLayoutParked && nativeRestoreSize.IsEmpty) { DefWndProc(ref m); return; }
            base.WndProc(ref m);
            if (windowLayoutParked) { windowLayoutParked = false; ResumeLayout(true); }
            ArrangePages(); PlaceActivePage();
            // Windows can capture the animation source as soon as WM_SIZE
            // returns. Finish the child tree here, inside that boundary.
            UiPaintBatch.PresentRestored(this);
            return;
        }
        if (m.Msg == WindowBehavior.SystemCommand && !building && firstPresentationComplete &&
            (((m.WParam.ToInt64() & 0xFFF0) == WindowBehavior.RestoreCommand && (IsIconic(Handle) || WindowState == FormWindowState.Maximized)) ||
             ((m.WParam.ToInt64() & 0xFFF0) == WindowBehavior.MaximizeCommand && WindowState != FormWindowState.Maximized)))
        {
            nativeRestoreDispatch = true;
            try { base.WndProc(ref m); }
            finally { nativeRestoreDispatch = false; }
            if (WindowState != FormWindowState.Minimized) FinishRestoredPaint();
            return;
        }
        // WM_WINDOWPOSCHANGED reaches Control before it updates managed bounds
        // and dispatches WM_SIZE. IsIconic already reflects the native state.
        // Keep the ready child tree at its last real size while minimized, so
        // dock/anchor layout cannot collapse it and rebuild it during restore.
        if (m.Msg == 0x0047 && !building && firstPresentationComplete)
        {
            bool iconic = IsIconic(Handle);
            if (iconic && !windowLayoutParked)
            {
                SuspendLayout(); windowLayoutParked = true;
            }
            // Unmaximizing uses the same saved-client-size path in WinForms.
            // Batch its one necessary reflow at the actual restored HWND size.
            if (!iconic && !IsZoomed(Handle) && WindowState == FormWindowState.Maximized && !windowLayoutParked)
            {
                SuspendLayout(); windowLayoutParked = true;
            }
            bool restoring = windowLayoutParked && !iconic;
            if (restoring)
            {
                var position = (NativeWindowPosition)System.Runtime.InteropServices.Marshal.PtrToStructure(m.LParam, typeof(NativeWindowPosition));
                if ((position.Flags & 0x0001) != 0 && WindowState == FormWindowState.Minimized)
                {
                    // Keep WinForms from applying MinimumSize to the temporary
                    // 160x28 native rectangle before the real resize arrives.
                    DefWndProc(ref m); return;
                }
                if ((position.Flags & 0x0001) == 0 && position.Width > 0 && position.Height > 0)
                    nativeRestoreSize = new Size(position.Width, position.Height);
                else
                {
                    NativeWindowRect native;
                    if (GetWindowRect(Handle, out native)) nativeRestoreSize = new Size(native.Right - native.Left, native.Bottom - native.Top);
                }
            }
            base.WndProc(ref m);
            if (restoring)
            {
                if (windowLayoutParked) { windowLayoutParked = false; ResumeLayout(true); }
                nativeRestoreSize = Size.Empty;
                ArrangePages(); PlaceActivePage();
                // Finish dirty child surfaces synchronously in this restore
                // dispatch, instead of leaving independent paints for later.
                if (!nativeRestoreDispatch) FinishRestoredPaint();
            }
            return;
        }
        if (WindowBehavior.HandleMessage(ref m)) return;
        if (m.Msg == 0x84)
        {
            long point = m.LParam.ToInt64();
            Point screen = new Point((short)(point & 0xffff), (short)((point >> 16) & 0xffff));
            Point p = PointToClient(screen);
            if (WindowState == FormWindowState.Normal)
            {
                int edge = S(ResizeBorder);
                bool left = p.X >= 0 && p.X < edge, right = p.X >= Width - edge && p.X < Width;
                bool top = p.Y >= 0 && p.Y < edge, bottom = p.Y >= Height - edge && p.Y < Height;
                int hit = top ? (left ? 13 : right ? 14 : 12) : bottom ? (left ? 16 : right ? 17 : 15) : left ? 10 : right ? 11 : 0;
                if (hit != 0) { m.Result = new IntPtr(hit); return; }
            }
            // Native caption fallback for top-level hit tests. The child caption
            // panel handles clicks and waits for actual movement before dragging.
            if (captionBar != null && captionBar.RectangleToScreen(captionBar.ClientRectangle).Contains(screen))
            { m.Result = new IntPtr(2); return; }
        }
        base.WndProc(ref m);
    }

    protected override void SetBoundsCore(int x, int y, int width, int height, BoundsSpecified specified)
    {
        // Framework 4.8 can add caption/frame metrics to its saved client size
        // inside restore. Our WM_NCCALCSIZE makes the whole HWND client space.
        // Preserve the size Windows has just restored instead of growing and
        // reflowing the window a second time during that same dispatch.
        if (!nativeRestoreSize.IsEmpty && (specified & BoundsSpecified.Size) != 0)
        {
            width = nativeRestoreSize.Width; height = nativeRestoreSize.Height;
        }
        base.SetBoundsCore(x, y, width, height, specified);
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        if (windowLayoutParked) { windowLayoutParked = false; ResumeLayout(false); }
        nativeRestoreSize = Size.Empty; restoredPaintQueued = false;
        base.OnHandleDestroyed(e);
    }

    private void FinishRestoredPaint()
    {
        // The complete surface was already painted inside WM_SIZE. Respect
        // any new focus/hover invalidations without erasing that surface again.
        UiPaintBatch.FlushPending(this);
        if (restoredPaintQueued || IsDisposed || !IsHandleCreated) return;
        restoredPaintQueued = true;
        // User32 can invalidate redirected child surfaces after the nested
        // restore messages return. Complete one coalesced paint after that
        // native call unwinds; there is no fade, timer or delayed page reveal.
        BeginInvoke((MethodInvoker)delegate {
            restoredPaintQueued = false;
            if (IsDisposed || !Visible || WindowState == FormWindowState.Minimized) return;
            UiPaintBatch.FlushPending(this);
        });
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr window);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr window);
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NativeWindowRect { internal int Left, Top, Right, Bottom; }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NativeWindowPosition
    {
        internal IntPtr Window, InsertAfter;
        internal int X, Y, Width, Height, Flags;
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr window, out NativeWindowRect bounds);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ReleaseCapture();
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr handle, int message, int wparam, int lparam);

    private void BuildHome()
    {
        hero = Card(home);
        BuildAskCard();
        gameCard = Card(home);
        eventsCard = Card(home);

        statusIcon = new StatusEmblem { Name = "HomeStatusIcon", Text = "↻", ForeColor = SurfaceColor.Blue, BackColor = Color.Transparent, TextAlign = ContentAlignment.MiddleCenter };
        hero.Gradient = HeroColors("checking");
        hero.Controls.Add(statusIcon);
        statusTitle = Label("正在检查网络", 21, true, Color.White, 104, 26, 400, 40);
        statusTitle.Name = "HomeStatusTitle";
        statusDetail = Label("正在读取校园网状态…", 10, false, HeroSoft, 106, 66, 400, 26);
        statusDetail.Name = "HomeStatusDetail";
        hero.Controls.Add(statusTitle); hero.Controls.Add(statusDetail);
        loginButton = Button("立即检测", SurfaceColor.Blue, Color.White, 0, 34, 136, 42);
        loginButton.Name = "HomeDetect"; loginButton.Symbol = UiSymbol.Refresh;
        repairButton = Button("重新认证", SurfaceColor.Card, SurfaceColor.Ink, 0, 34, 124, 42);
        repairButton.Name = "HomeRepair"; repairButton.Symbol = UiSymbol.Wrench; repairButton.Visible = false;
        loginButton.Click += delegate { if (SchoolStore.Configured) RunDetection(); else ShowPage(SchoolPage); };
        repairButton.Click += delegate { if (SchoolStore.Current.CanLogin) RunLogin(true); else OpenPortal(); };
        loginButton.Hero = FlatAction.HeroTone.Solid; repairButton.Hero = FlatAction.HeroTone.Glass;
        hero.Controls.Add(loginButton); hero.Controls.Add(repairButton);
        InitializeComponent();

        gameCard.Controls.Add(new UiIcon { Symbol = UiSymbol.Game, Bounds = R(20, 20, 44, 44) });
        Label gameTitle = Label("要打游戏？", 12, true, SurfaceColor.Ink, 78, 16, 400, 28);
        Label gameBody = Label("开启游戏模式，记录卡顿是无线、校园网还是你自己的下载造成的", 10, false, SurfaceColor.Muted, 79, 46, 500, 24);
        gameTitle.Name = "HomeGameTitle"; gameBody.Name = "HomeGameBody";
        gameCard.Controls.Add(gameTitle); gameCard.Controls.Add(gameBody);
        gameButton = Button("开启游戏模式", SurfaceColor.Card, SurfaceColor.Blue, 0, 22, 156, 40);
        gameButton.Name = "HomeGameMode"; gameButton.Symbol = UiSymbol.Play; gameButton.ForeColor = SurfaceColor.Blue;
        gameButton.Click += delegate { OpenGameMode(true); };
        gameCard.Controls.Add(gameButton);

        eventsCard.Controls.Add(new UiIcon { Symbol = UiSymbol.Clock, Disc = false, Tint = SurfaceColor.Muted, Bounds = R(22, 21, 22, 22) });
        Label eventsTitle = Label("最近发生", 12, true, SurfaceColor.Ink, 54, 20, 200, 30);
        eventsTitle.Name = "HomeEventsTitle"; eventsCard.Controls.Add(eventsTitle);
        Label allLogs = new UiLink { Name = "HomeAllLogs", Text = "查看全部日志  ›", Font = new Font(UiFont.Family, 9.5f), Location = UiScale.Pt(0, 19), Size = UiScale.Sz(130, 28), TextAlign = ContentAlignment.MiddleRight, ForeColor = SurfaceColor.Blue };
        allLogs.Click += delegate { OpenLog(); };
        eventsCard.Controls.Add(allLogs);
        recentLines = new Label[5];
        for (int i = 0; i < recentLines.Length; i++)
        {
            recentLines[i] = new TimelineLabel { Text = i == 0 ? "还没有记录。登录、掉线和自动恢复都会显示在这里。" : "", Font = new Font("Microsoft YaHei UI", 10f), ForeColor = SurfaceColor.Muted, BackColor = SurfaceColor.Card, Bounds = R(22, 58 + i * RecentLineHeight, 600, RecentLineHeight), AutoEllipsis = true };
            eventsCard.Controls.Add(recentLines[i]);
        }
        BuildQualityCard();
        BuildOutageCard();
    }

    // Gateway latency, portal response and drops over the last 24 hours, sampled by
    // the background monitor at every check.
    private void BuildQualityCard()
    {
        qualityCard = Card(home);
        qualityCard.Name = "HomeQualityCard";
        qualityCard.Controls.Add(new UiIcon { Symbol = UiSymbol.Pulse, Disc = false, Tint = SurfaceColor.Muted, Bounds = R(22, 21, 22, 22) });
        Label title = Label("近 24 小时网络质量", 12, true, SurfaceColor.Ink, 54, 20, 260, 30);
        title.Name = "HomeQualityTitle"; qualityCard.Controls.Add(title);
        Label scope = Label("后台每次检测记录一次 · 只保存在本机", 9, false, SurfaceColor.Faint, 0, 20, 300, 24);
        scope.Name = "HomeQualityScope"; scope.TextAlign = ContentAlignment.MiddleRight;
        qualityCard.Controls.Add(scope);
        string[] captions = { "在线率", "网关延迟（中位数）", "认证页响应（平均）", "网关丢包" };
        qualityValues = new Label[captions.Length];
        for (int i = 0; i < captions.Length; i++)
        {
            qualityValues[i] = Label("—", 15, true, SurfaceColor.Ink, 24, 58, 200, 34);
            qualityValues[i].Name = "HomeQualityValue" + i;
            Label caption = Label(captions[i], 9, false, SurfaceColor.Muted, 24, 94, 200, 22);
            caption.Name = "HomeQualityCaption" + i;
            qualityCard.Controls.Add(qualityValues[i]); qualityCard.Controls.Add(caption);
        }
        qualityStrip = new QualityStrip { Name = "HomeQualityStrip", Bounds = R(24, 132, 600, QualityStripHeight) };
        qualityCard.Controls.Add(qualityStrip);
        string[] legend = { "稳定", "变慢或丢包", "掉线或断网", "没有记录" };
        string[] levels = { "good", "slow", "bad", "none" };
        for (int i = 0; i < legend.Length; i++)
        {
            qualityCard.Controls.Add(new Panel { Name = "HomeQualitySwatch" + i, BackColor = QualityStrip.Shade(levels[i]), Bounds = R(24 + i * 120, 132 + QualityStripHeight + 13, 10, 10) });
            Label key = Label(legend[i], 9, false, SurfaceColor.Muted, 40 + i * 120, 132 + QualityStripHeight + 6, 100, 22);
            key.Name = "HomeQualityKey" + i; qualityCard.Controls.Add(key);
        }
        qualityHeadline = Label("正在读取网络质量记录…", 10, false, SurfaceColor.Muted, 24, 132 + QualityStripHeight + 36, 600, 28);
        qualityHeadline.Name = "HomeQualityHeadline";
        qualityCard.Controls.Add(qualityHeadline);
    }

    private const int QualityStripHeight = 60, QualityCardHeight = 132 + QualityStripHeight + 36 + 28 + 18;

    private void RefreshQualityCard(bool force)
    {
        if (qualityCard == null || !HomeUiActive) return;
        HomeReading reading = ReadQuality(qualityStamp, qualitySlot, force);
        if (reading != null) ShowQuality(reading);
    }

    // Null when nothing changed since the last reading.
    private static HomeReading ReadQuality(DateTime knownStamp, string knownSlot, bool force)
    {
        DateTime stamp = DateTime.MinValue;
        try
        {
            string today = QualityHistory.FileFor(AppPaths.Quality, DateTime.UtcNow);
            if (File.Exists(today)) stamp = File.GetLastWriteTimeUtc(today);
        }
        catch { }
        // The window moves every quarter hour even without new samples.
        DateTime slot = DateTime.Now.AddMinutes(-(DateTime.Now.Minute % QualitySummary.BucketMinutes));
        if (!force && stamp == knownStamp && slot.ToString("yyyyMMddHHmm") == knownSlot) return null;
        List<QualitySample> samples = QualityHistory.Load(AppPaths.Quality, DateTime.UtcNow.AddHours(-25), DateTime.UtcNow.AddMinutes(1));
        return new HomeReading { Stamp = stamp, Slot = slot.ToString("yyyyMMddHHmm"), Quality = QualitySummary.From(samples, DateTime.Now), Recording = KeepOnlineEnabled() };
    }

    private void ShowQuality(HomeReading reading)
    {
        qualityStamp = reading.Stamp; qualitySlot = reading.Slot;
        QualitySummary summary = reading.Quality;
        qualityStrip.Summary = summary;
        qualityValues[0].Text = QualitySummary.Percent(summary.OnlineRate);
        qualityValues[1].Text = summary.GatewayMedian < 0 ? "—" : summary.GatewayMedian + " ms";
        qualityValues[2].Text = summary.PortalAverage < 0 ? "—" : summary.PortalAverage + " ms";
        qualityValues[3].Text = QualitySummary.Percent(summary.LossRate);
        qualityValues[1].ForeColor = summary.GatewayMedian > QualitySummary.SlowGatewayMs ? SurfaceColor.Amber : SurfaceColor.Ink;
        qualityValues[3].ForeColor = summary.LossRate >= 0.05 ? SurfaceColor.Amber : SurfaceColor.Ink;
        if (summary.Samples == 0 && !reading.Recording)
        {
            qualityHeadline.Text = "打开设置里的「自动保持在线」后，这里会显示网关延迟、认证页响应和掉线时段。";
            qualityHeadline.ForeColor = SurfaceColor.Muted;
        }
        else
        {
            qualityHeadline.Text = summary.Headline;
            qualityHeadline.ForeColor = summary.Samples == 0 ? SurfaceColor.Muted : SurfaceColor.Ink;
        }
    }

    // Drop history written by the background monitor: counts, recovery times and a
    // weekday x hour heatmap, so a recurring outage time stands out.
    private void BuildOutageCard()
    {
        outageCard = Card(home);
        outageCard.Name = "HomeOutageCard";
        outageCard.Controls.Add(new UiIcon { Symbol = UiSymbol.Chart, Disc = false, Tint = SurfaceColor.Muted, Bounds = R(22, 21, 22, 22) });
        Label title = Label("掉线规律", 12, true, SurfaceColor.Ink, 54, 20, 200, 30);
        title.Name = "HomeOutageTitle"; outageCard.Controls.Add(title);
        Label scope = Label("近 4 周 · 只保存在本机", 9, false, SurfaceColor.Faint, 0, 20, 220, 24);
        scope.Name = "HomeOutageScope"; scope.TextAlign = ContentAlignment.MiddleRight;
        outageCard.Controls.Add(scope);
        string[] captions = { "今天掉线", "近 7 天掉线", "平均恢复用时", "最长一次" };
        outageValues = new Label[captions.Length];
        for (int i = 0; i < captions.Length; i++)
        {
            outageValues[i] = Label("—", 15, true, SurfaceColor.Ink, 24, 58, 200, 34);
            outageValues[i].Name = "HomeOutageValue" + i;
            Label caption = Label(captions[i], 9, false, SurfaceColor.Muted, 24, 94, 200, 22);
            caption.Name = "HomeOutageCaption" + i;
            outageCard.Controls.Add(outageValues[i]); outageCard.Controls.Add(caption);
        }
        outageHeatmap = new OutageHeatmap { Name = "HomeOutageHeatmap", Bounds = R(24, 132, 600, OutageHeatmapHeight) };
        outageCard.Controls.Add(outageHeatmap);
        outageHeadline = Label("正在读取掉线记录…", 10, false, SurfaceColor.Muted, 24, 132 + OutageHeatmapHeight + 12, 600, 44);
        outageHeadline.Name = "HomeOutageHeadline"; outageHeadline.AutoEllipsis = true;
        outageCard.Controls.Add(outageHeadline);
    }

    private const int OutageHeatmapHeight = 176, OutageCardHeight = 132 + OutageHeatmapHeight + 12 + 44 + 16;

    private void RefreshOutageCard(bool force)
    {
        if (outageCard == null || !HomeUiActive) return;
        HomeReading reading = ReadOutages(outageStamp, outageDay, force);
        if (reading != null) ShowOutages(reading);
    }

    private static HomeReading ReadOutages(DateTime knownStamp, DateTime knownDay, bool force)
    {
        DateTime stamp = DateTime.MinValue;
        try { if (File.Exists(AppPaths.OutageHistory)) stamp = File.GetLastWriteTimeUtc(AppPaths.OutageHistory); } catch { }
        // "Today" moves at midnight even when the file does not change.
        if (!force && stamp == knownStamp && DateTime.Now.Date == knownDay) return null;
        List<OutageRecord> records = OutageHistory.Load(AppPaths.OutageHistory);
        return new HomeReading { Stamp = stamp, Day = DateTime.Now.Date, Outages = OutageSummary.From(records, DateTime.Now), Recording = records.Count > 0 || KeepOnlineEnabled() };
    }

    private void ShowOutages(HomeReading reading)
    {
        outageStamp = reading.Stamp; outageDay = reading.Day;
        OutageSummary summary = reading.Outages;
        outageHeatmap.Summary = summary;
        bool recording = reading.Recording;
        outageValues[0].Text = recording ? summary.Today + " 次" : "—";
        outageValues[1].Text = recording ? summary.Week + " 次" : "—";
        outageValues[2].Text = OutageSummary.Duration(summary.AverageSeconds);
        outageValues[3].Text = OutageSummary.Duration(summary.LongestSeconds);
        outageValues[0].ForeColor = summary.Today > 0 ? SurfaceColor.Amber : SurfaceColor.Ink;
        if (!recording)
        {
            outageHeadline.Text = "打开设置里的「自动保持在线」后，稳连会在后台记下每次认证掉线，这里会显示掉线集中在什么时段。";
            outageHeadline.ForeColor = SurfaceColor.Muted;
        }
        else
        {
            outageHeadline.Text = summary.Headline;
            outageHeadline.ForeColor = summary.Window > 0 ? SurfaceColor.Ink : SurfaceColor.Muted;
        }
    }

    private static bool KeepOnlineEnabled()
    {
        try { return AppSettings.ParseMode(AppSettings.Load().priorityMode) != PriorityMode.Off; }
        catch { return false; }
    }

    private void ArrangePages()
    {
        if (building || hero == null || content.Width <= 0 || arranging || WindowState == FormWindowState.Minimized) return;
        if (arrangedSize == content.ClientSize && arrangedPage == currentPage) return;
        Size viewport = new Size(content.Width, Math.Max(0, content.Height - Caption));
        // Home keeps its layout and scroll position while another page is put together;
        // it may be the page somebody is looking at.
        bool arrangeHome = currentPage == HomePage || homeArranged != viewport;
        Point homeScroll = new Point(-home.AutoScrollPosition.X, -home.AutoScrollPosition.Y);
        Point pageScroll = new Point(-otherPage.AutoScrollPosition.X, -otherPage.AutoScrollPosition.Y);
        bool arrangeOther = currentPage != HomePage && currentPage != ToolsPage;
        arranging = true;
        if (arrangeHome) home.SuspendLayout(); if (arrangeOther) otherPage.SuspendLayout();
        try
        {
        if (arrangeHome) home.AutoScrollPosition = Point.Empty;
        if (arrangeOther) otherPage.AutoScrollPosition = Point.Empty;
        if (arrangeHome) home.Size = viewport;
        if (arrangeOther) otherPage.Size = viewport;
        if (speedup != null) speedup.Size = viewport;
        if (arrangeHome) { ArrangeHomeSurface(); homeArranged = viewport; }
        // The previous page can still be on screen while Home/Tools is being
        // prepared. Do not reflow it using the destination's layout.
        if (!arrangeOther) return;
        int pageLeft, pageWidth;
        PageFrame(out pageLeft, out pageWidth);
        if (pageTitle != null) pageTitle.SetBounds(pageLeft + S(2), S(10), pageWidth - S(4), Math.Max(pageTitle.Height, S(44)));
        if (pageBody != null) pageBody.SetBounds(pageLeft + S(4), S(58), pageWidth - S(4), Math.Max(pageBody.Height, S(28)));
        if (currentPage == NetCarePage) { ArrangeNetCareSurface(); return; }
        if (currentPage == GamePage) { ArrangeGameSurface(); return; }
        if (currentPage == CheckupPage) { ArrangeCheckupSurface(); return; }
        if (currentPage == SchoolPage) { ArrangeSchoolSurface(); return; }
        // Settings: two columns when there is room, one stacked column otherwise.
        // Card.Name keeps the card's logical top in the two-column arrangement.
        bool widePage = pageWidth >= S(900);
        CardPanel[] cards = otherPage.Controls.OfType<CardPanel>().ToArray();
        int stackY = S(PageTop);
        int gap = S(16);
        foreach (CardPanel card in cards.OrderBy(c => Int32.Parse(c.Name)).ThenBy(c => (c.Tag as string) == "left" ? 0 : (c.Tag as string) == "right" ? 1 : 2))
        {
            string placement = card.Tag as string;
            if (widePage && (placement == "left" || placement == "right"))
            {
                int columnWidth = (pageWidth - gap) / 2;
                card.Top = S(Int32.Parse(card.Name));
                card.Left = placement == "left" ? pageLeft : pageLeft + columnWidth + gap;
                card.Width = placement == "left" ? columnWidth : pageWidth - columnWidth - gap;
            }
            else
            {
                card.Left = pageLeft;
                card.Width = pageWidth;
                if (widePage) card.Top = S(Int32.Parse(card.Name));
                else { card.Top = stackY; stackY += card.Height + gap; }
            }
            FitCardContents(card);
        }
        otherPage.AutoScrollMinSize = new Size(0, cards.Length == 0 ? 0 : cards.Max(c => c.Bottom) + S(24));
        }
        finally
        {
            if (arrangeHome) home.ResumeLayout(true); if (arrangeOther) otherPage.ResumeLayout(true);
            if (arrangeHome) home.AutoScrollPosition = homeScroll; if (arrangeOther) otherPage.AutoScrollPosition = pageScroll;
            arrangedSize = content.ClientSize; arrangedPage = currentPage;
            arranging = false;
        }
    }

    private const int PageTop = 100, RecentLineHeight = 32;

    private void BuildOtherPage()
    {
        pageTitle = Label("", 20, true, UiColor.Ink, 22, 10, 900, 44);
        pageBody = Label("", 10, false, UiColor.Muted, 24, 58, 900, 28);
        pageTitle.Name = "PageTitle"; pageBody.Name = "PageBody";
        otherPage.Controls.Add(pageTitle);
        otherPage.Controls.Add(pageBody);
    }

    private void ShowPage(string page)
    {
        int navigationIndex = -1;
        // Passwords and keys are never kept in an invisible cached page.
        if ((currentPage == SettingsPage || currentPage == NetCarePage || currentPage == SchoolPage) && page != currentPage)
            foreach (AntdUI.Input input in otherPage.Controls.Cast<Control>().SelectMany(DescendantInputs))
                if (input.Name == "AccountPassword" || input.Name == "CareKey" || input.Name == "SchoolPassword") input.Clear();
        string highlighted = page == ToolsPage || page == SchoolPage ? SettingsPage : page;
        if (navigation != null) {
            for (int i = 0; i < navigation.Items.Count; i++)
                if (navigation.Items[i].Text == highlighted) {
                    selectingNavigation = true;
                    try { navigation.SelectIndex(i, false); } finally { selectingNavigation = false; }
                    navigationIndex = i;
                    break;
                }
        }
        // The click is answered at once; the page follows as soon as it is drawn.
        if (navigation != null) UiPaintBatch.FlushPending(navigation);
        bool onScreen = page != currentPage && firstPresentationComplete && Visible && WindowState != FormWindowState.Minimized;
        using (new UiPaintBatch(content))
        {
            currentPage = page;
            if (page == ToolsPage) BuildTools();
            if (page != HomePage && page != ToolsPage)
            {
                PageSurface surface = BuildPage(page);
                otherPage = surface.Panel; pageTitle = surface.Title; pageBody = surface.Body;
                if (page == SettingsPage) SyncSettingsPage(true);
                if (page == CheckupPage) { RenderDiagnosisState(); RefreshDiagnosisNetwork(surface.Panel); }
                if (page == GamePage) ApplyWifi();
                if (page == NetCarePage) SyncNetCarePage();
                if (page == SchoolPage) RenderSchoolSteps();
            }
            ArrangePages();
            if (page == HomePage && startLiveServices)
            { ApplySpeedSample(); ApplyWifi(); RefreshStatus(); RefreshHomeCards(); }
            // The old page stays until the new one is complete, then changes in one step.
            bool shown = false;
            if (onScreen) { UiPageDeck.MakeReady(ActivePage, new Point(0, Caption)); shown = PagePicture.Show(content, ActivePage, new Point(0, Caption)); }
            PlaceActivePage();
            if (shown) PagePicture.Settle(ActivePage);
        }
        if (onScreen) UiPaintBatch.FlushPending(content);
        // Lazy construction can take longer than the transition itself. Start
        // after the new page is ready, so its first visit still shows the slide.
        if (navigationIndex >= 0) navigation.MoveIndicator(navigationIndex);
    }

    private Control ActivePage { get { return currentPage == HomePage ? home : currentPage == ToolsPage ? (Control)speedup : otherPage; } }

    private void BuildTools()
    {
        if (speedup != null) return;
        speedup = new SpeedupView { Visible = false, Location = new Point(-10000, Caption) }; content.Controls.Add(speedup);
    }

    // Leaves otherPage, pageTitle and pageBody on the page it built or found.
    private PageSurface BuildPage(string page)
    {
                PageSurface surface;
                if (!pageCache.TryGetValue(page, out surface))
                {
                    Panel unused = otherPage;
                    if (!pageCache.Values.Any(entry => entry.Panel == unused)) { content.Controls.Remove(unused); unused.Dispose(); }
                    otherPage = new PagePanel { BackColor = UiColor.Canvas, AutoScroll = true, Visible = false,
                        Bounds = new Rectangle(-10000, Caption, home.Width, home.Height) };
                    UiSurface.AttachCardShadows(otherPage);
                    otherPage.SuspendLayout(); content.Controls.Add(otherPage);
                    try
                    {
                        BuildOtherPage(); pageTitle.Text = page;
                        if (page == NetCarePage) BuildNetCarePage();
                        if (page == GamePage) BuildGamePage();
                        if (page == CheckupPage) BuildCheckupPage();
                        if (page == SettingsPage) BuildSettingsPage();
                        if (page == SchoolPage) BuildSchoolPage();
                        surface = new PageSurface { Panel = otherPage, Title = pageTitle, Body = pageBody };
                        pageCache.Add(page, surface);
                    }
                    finally { otherPage.ResumeLayout(true); }
                }
                return surface;
    }

    // ---- Pages are put together while nobody is using the computer for a moment, so
    // the first visit is as quick as every later one. ----
    private System.Windows.Forms.Timer warmTimer;
    private void WarmPagesWhenIdle()
    {
        if (warmTimer != null) return;
        warmTimer = new System.Windows.Forms.Timer { Interval = 150 };
        Disposed += delegate { warmTimer.Dispose(); };
        warmTimer.Tick += delegate
        {
            if (!Visible || WindowState == FormWindowState.Minimized || FrameClock.Clients > 0) return;
            // The tools page takes about 0.2 s to put together, so it waits for a longer pause.
            bool onlyTools = NavigationPages.All(p => p == HomePage || pageCache.ContainsKey(p)) && pageCache.ContainsKey(SchoolPage);
            if (UiIdle.Milliseconds < (onlyTools ? 1500 : 300)) return;
            if (!WarmNextPage()) warmTimer.Stop();
        };
        warmTimer.Start();
    }

    internal bool WarmNextPage()
    {
        string page = NavigationPages.Concat(new[] { SchoolPage }).FirstOrDefault(p => p != HomePage && !pageCache.ContainsKey(p));
        if (page == null)
        {
            if (speedup != null) return false;
            BuildTools(); speedup.Size = home.Size; speedup.Visible = true; UiPageDeck.PrepareHandles(speedup); PagePicture.Rehearse(content, speedup); speedup.Enabled = false;
            return false;
        }
        string shown = currentPage; Panel panel = otherPage; Label title = pageTitle, body = pageBody;
        Size size = arrangedSize; string arranged = arrangedPage;
        try
        {
            currentPage = page; PageSurface surface = BuildPage(page);
            ArrangePages();
            surface.Panel.Location = new Point(-10000, Caption); surface.Panel.Visible = true;
            UiPageDeck.PrepareHandles(surface.Panel);
            if (page == CheckupPage) RefreshDiagnosisNetwork(surface.Panel);
            PagePicture.Rehearse(content, surface.Panel);
            surface.Panel.Enabled = false;
        }
        finally
        {
            currentPage = shown; arrangedSize = size; arrangedPage = arranged;
            if (!panel.IsDisposed) { otherPage = panel; pageTitle = title; pageBody = body; }
        }
        return true;
    }

    private void OpenGameMode(bool startRecording)
    {
        ShowPage(GamePage);
        if (startRecording && stabilityView != null && !stabilityView.Running) stabilityView.Start();
    }

    // A new layout for the page on screen; the half-way states are never seen.
    private void RearrangeShown(Action before, Action after)
    {
        PagePicture.Change(content, ActivePage, delegate
        {
            if (before != null) before();
            arrangedPage = null; ArrangePages();
            if (after != null) after();
        });
    }

    private void PlaceActivePage()
    {
        if (building || arranging || WindowState == FormWindowState.Minimized) return;
        Control destination = currentPage == HomePage ? (Control)home : currentPage == ToolsPage ? (Control)speedup : otherPage;
        if (destination == null || destination.IsDisposed) return;
        var pages = new List<Control> { home };
        pages.AddRange(pageCache.Values.Select(entry => (Control)entry.Panel));
        if (speedup != null) pages.Add(speedup);
        UiPageDeck.Activate(content, pages, destination, new Point(0, Caption));
    }

    private static IEnumerable<AntdUI.Input> DescendantInputs(Control parent)
    {
        var input = parent as AntdUI.Input;
        if (input != null) yield return input;
        foreach (Control child in parent.Controls)
            foreach (var descendant in DescendantInputs(child)) yield return descendant;
    }

    private void InvalidatePage(string page)
    {
        PageSurface old;
        if (!pageCache.TryGetValue(page, out old)) return;
        content.Controls.Remove(old.Panel); pageCache.Remove(page); old.Panel.Dispose();
        arrangedPage = null;
        if (warmTimer != null) warmTimer.Start();
    }

    private CardPanel PageCard(int y, int height)
    {
        CardPanel card = Card(otherPage);
        card.Name = y.ToString();   // logical top, scaled when the page is arranged
        card.Bounds = new Rectangle(S(20), S(y), Math.Max(1, otherPage.Width - S(40)), S(height));
        return card;
    }

    private CardPanel ColumnCard(int y, int height, string side)
    {
        CardPanel card = PageCard(y, height);
        card.Tag = side;
        return card;
    }

    private static void AddRule(Panel parent, int y, int width)
    {
        parent.Controls.Add(new Panel { Location = UiScale.Pt(24, y), Size = new Size(S(width), 1), BackColor = SurfaceColor.Border });
    }

    private static ComboBox Choice(int x, int y, int width, string[] options)
    {
        var box = new UiCombo { Location = UiScale.Pt(x, y), Width = S(width), Height = S(36),
            Font = new Font("Microsoft YaHei UI", 10), ItemHeight = S(32),
            BackColor = SurfaceColor.Card, ForeColor = UiColor.Ink, FlatStyle = FlatStyle.Standard };
        box.Items.AddRange(options);
        return box;
    }

    private static IEnumerable<Label> DescendantLabels(Control parent)
    {
        var label = parent as Label;
        if (label != null) yield return label;
        foreach (Control child in parent.Controls)
            foreach (Label descendant in DescendantLabels(child)) yield return descendant;
    }

    private void RefreshDiagnosisNetwork(Panel panel)
    {
        if (diagnosisNetworkPending || !IsHandleCreated) return;
        diagnosisNetworkPending = true;
        ThreadPool.QueueUserWorkItem(delegate {
            LinkSnapshot snapshot = null;
            WifiStatus wifi = null;
            try { snapshot = PortalProbe.Link(); if (snapshot.Wireless) wifi = WifiInfo.Current(); } catch { }
            Ui(delegate {
                diagnosisNetworkPending = false;
                if (panel.IsDisposed) return;
                bool ready = snapshot != null && snapshot.State == LinkState.Ready;
                foreach (Label label in DescendantLabels(panel))
                {
                    if (label.Name == "DiagnosisLink")
                    {
                        label.Text = snapshot == null ? "无法读取" : ready ? "●  已连接" : "●  未就绪";
                        label.ForeColor = ready ? UiColor.Green : UiColor.Muted;
                    }
                    if (label.Name == "DiagnosisAdapter") label.Text = "网卡　" + (snapshot == null ? "未知" : snapshot.AdapterName ?? "未连接");
                    if (label.Name == "DiagnosisIp") label.Text = "IP　　" + (snapshot == null ? "未获取" : snapshot.Ip ?? "未获取");
                    if (label.Name == "DiagnosisGateway") label.Text = "网关　" + (snapshot == null ? "未获取" : snapshot.Gateway ?? "未获取");
                    if (label.Name == "DiagnosisWifi")
                        label.Text = "Wi-Fi　" + (wifi == null ? (snapshot != null && ready && !snapshot.Wireless ? "有线连接" : "未连接") :
                            wifi.Ssid + " · " + CampusStabilityLog.Signal(wifi) + "（" + wifi.Grade + "）" + (wifi.Band == null ? "" : " · " + wifi.Band));
                }
            });
        });
    }

    private void BuildSettingsPage()
    {
        pageBody.Text = "账号、自动保持在线和其他选项";
        SettingsRecord s;
        try { s = AppSettings.Load(); }
        catch { s = new SettingsRecord { autoLogin = false, priorityMode = "Off", quickRecheck = true }; }
        SavedCredential saved = null;
        try { saved = CredentialStore.Read(); } catch { }

        SchoolProfile school = SchoolStore.Current;
        CardPanel schoolCard = PageCard(100, 92);
        schoolCard.Controls.Add(new UiIcon { Symbol = UiSymbol.School, Bounds = R(20, 24, 44, 44) });
        Label schoolTitle = Label(school.Chosen ? school.DisplayName : "还没有选择学校", 12, true, SurfaceColor.Ink, 78, 18, 400, 28);
        Label schoolLine = Label(!school.Chosen ? "选好学校，自动登录和诊断才能用" : SchoolSystems.Name(school.system) + (school.PortalUri == null ? "" : " · " + school.PortalUri.Authority), 10, false, SurfaceColor.Muted, 79, 48, 500, 24);
        schoolTitle.Name = "SettingsSchoolTitle"; schoolLine.Name = "SettingsSchoolLine";
        FlatAction schoolOpen = Button(school.Chosen ? "更换或分享" : "选择学校", SurfaceColor.Card, SurfaceColor.Blue, 0, 25, 150, 42);
        schoolOpen.Name = "SettingsOpenSchool"; schoolOpen.ForeColor = SurfaceColor.Blue; schoolOpen.Symbol = UiSymbol.School; schoolOpen.Click += delegate { ShowPage(SchoolPage); };
        schoolCard.Controls.Add(schoolTitle); schoolCard.Controls.Add(schoolLine); schoolCard.Controls.Add(schoolOpen);
        Action placeSchool = delegate
        {
            schoolOpen.Left = schoolCard.Width - S(24 + 150);
            schoolTitle.Width = schoolLine.Width = Math.Max(1, schoolOpen.Left - schoolTitle.Left - S(16));
        };
        schoolCard.Resize += delegate { placeSchool(); };
        placeSchool();

        CardPanel account = ColumnCard(208, 318, "left");
        Label accountHeading = Heading(account, UiSymbol.User, "校园网账号");
        bool hasAccount = saved != null && !String.IsNullOrEmpty(saved.username);
        var accountState = new StatePill { Name = "AccountSavedState", Text = hasAccount ? "已保存 · " + saved.username : "尚未保存",
            Font = new Font("Microsoft YaHei UI", 9.5f), ForeColor = hasAccount ? SurfaceColor.Green : SurfaceColor.Muted, BackColor = SurfaceColor.Card };
        accountState.Size = new Size(Math.Min(S(220), TextRenderer.MeasureText(accountState.Text, accountState.Font).Width + S(40)), S(28));
        account.Controls.Add(accountState);
        account.Controls.Add(Label("账号", 10, true, SurfaceColor.Ink, 24, 82, 60, 28));
        AntdUI.Input user = AppUiTheme.Input(hasAccount ? saved.username : "");
        user.Name = "AccountUser"; user.AccessibleName = "校园网账号"; user.TabIndex = 0; user.Bounds = R(88, 76, 300, 38);
        account.Controls.Add(user);
        account.Controls.Add(Label("密码", 10, true, SurfaceColor.Ink, 24, 134, 60, 28));
        AntdUI.Input password = AppUiTheme.Input("");
        password.Name = "AccountPassword"; password.AccessibleName = "校园网密码"; password.TabIndex = 1; password.UseSystemPasswordChar = true;
        password.Bounds = R(88, 128, 300, 38);
        account.Controls.Add(password);
        Label passwordHint = Label(hasAccount ? "留空表示不修改密码" : "第一次保存需要填写密码", 9, false, SurfaceColor.Muted, 90, 170, 300, 24);
        passwordHint.Name = "AccountPasswordHint"; account.Controls.Add(passwordHint);
        Label carrierHint = Label(school.IsBuiltInUsc || !school.Chosen ? "运营商线路在开户时与账号绑定，软件无法更改" : "登录时要选运营商的，在「我的学校」里填账号后缀", 9, false, SurfaceColor.Muted, 24, 200, 400, 24);
        carrierHint.Name = "AccountCarrierHint"; account.Controls.Add(carrierHint);
        FlatAction test = Button("保存并测试登录", SurfaceColor.Blue, Color.White, 24, 246, 200, 44);
        FlatAction save = Button("保存", SurfaceColor.Card, SurfaceColor.Blue, 236, 246, 120, 44);
        test.Name = "AccountSaveAndTest"; test.TabIndex = 2; save.Name = "AccountSave"; save.TabIndex = 3; save.ForeColor = SurfaceColor.Blue;
        test.Click += delegate { if (SaveAccountPage(user, password)) RunLogin(false); };
        save.Click += delegate { SaveAccountPage(user, password); };
        account.Controls.Add(test); account.Controls.Add(save);
        account.Resize += delegate
        {
            int field = Math.Max(S(160), account.Width - S(112));
            user.Width = password.Width = field;
            accountState.Location = new Point(Math.Max(accountHeading.Left + S(120), account.Width - accountState.Width - S(22)), S(24));
            accountHeading.Width = Math.Max(S(80), accountState.Left - accountHeading.Left - S(8));
            passwordHint.Width = carrierHint.Width = Math.Max(S(120), account.Width - passwordHint.Left - S(24));
            int buttons = account.Width - S(48);
            test.SetBounds(S(24), S(246), (int)(buttons * .62), S(44)); save.SetBounds(test.Right + S(12), S(246), buttons - test.Width - S(12), S(44));
        };

        CardPanel online = ColumnCard(208, 318, "right");
        Heading(online, UiSymbol.Shield, "自动保持在线");
        AddSettingsSwitch(online, 70, "Settings_KeepOnline", "自动保持在线", "开机登录、掉线重连并通知，关窗仍运行", s.autoLogin || s.priorityMode != "Off",
            delegate(bool value) { SaveKeepOnline(value, null, null, null); }, true);
        Label advanced = Label("高级选项", 9, true, SurfaceColor.Muted, 24, 156, 200, 24);
        advanced.Name = "SettingsAdvancedLabel"; online.Controls.Add(advanced);
        online.Controls.Add(Label("恢复时机", 10, false, SurfaceColor.Ink, 24, 192, 100, 28));
        ComboBox mode = Choice(130, 186, 260, new[] { "智能（锁屏或长时间不用时暂停）", "始终（锁屏时也恢复）" });
        mode.Name = "SettingsMode"; mode.SelectedIndex = s.priorityMode == "Preferred" ? 1 : 0;
        mode.SelectedIndexChanged += delegate { if (!updatingSettings) SaveKeepOnline(null, mode.SelectedIndex, null, null); };
        online.Controls.Add(mode);
        online.Controls.Add(Label("检测间隔", 10, false, SurfaceColor.Ink, 24, 236, 100, 28));
        ComboBox interval = Choice(130, 230, 260, new[] { "30 秒", "45 秒（默认）", "60 秒" });
        interval.Name = "SettingsInterval";
        int seconds = s.checkIntervalSeconds ?? 45;
        interval.SelectedIndex = seconds == 30 ? 0 : seconds == 60 ? 2 : 1;
        interval.SelectedIndexChanged += delegate { if (!updatingSettings) SaveKeepOnline(null, null, interval.SelectedIndex == 0 ? 30 : interval.SelectedIndex == 2 ? 60 : 45, null); };
        online.Controls.Add(interval);
        var quick = new UiCheck { Name = "SettingsQuickRecheck", Text = "网络变化后马上复查", Checked = s.quickRecheck != false, Location = UiScale.Pt(24, 276), Size = UiScale.Sz(300, 30),
            Font = new Font("Microsoft YaHei UI", 10), ForeColor = SurfaceColor.Ink, AccessibleName = "网络变化后马上复查" };
        quick.CheckedChanged += delegate { if (!updatingSettings) SaveKeepOnline(null, null, null, quick.Checked); };
        online.Controls.Add(quick);
        online.Resize += delegate { mode.Width = interval.Width = Math.Max(S(160), online.Width - S(154)); };

        CardPanel general = ColumnCard(542, 284, "left");
        Heading(general, UiSymbol.Settings, "常规");
        AddSettingsSwitch(general, 70, "Settings_Tray", "关闭窗口时留在托盘", "开启后点 × 只收起窗口，可从托盘打开", s.minimizeToTray,
            delegate(bool value)
            {
                try
                {
                    SettingsRecord next = AppSettings.Load(); next.minimizeToTray = value;
                    AppSettings.Save(next); UpdateTrayIcon(); SyncSettingsPage(false);
                }
                catch (Exception ex) { ShowNotice("保存失败：" + ex.Message); SyncSettingsPage(false); }
            }, true);
        AddSettingsSwitch(general, 148, "Settings_Animation", "减少界面动画", "关闭切换动画，操作反馈仍然保留", s.reduceAnimations,
            delegate(bool value) {
                try { SettingsRecord next = AppSettings.Load(); next.reduceAnimations = value; AppSettings.Save(next); UiMotion.Configure(value); }
                catch (Exception ex) { ShowNotice("保存失败：" + ex.Message); SyncSettingsPage(false); }
            }, false);
        general.Controls.Add(Label("外观", 10, true, SurfaceColor.Ink, 24, 231, 90, 28));
        ComboBox look = Choice(130, 226, 260, new[] { "跟随系统", "浅色", "深色" });
        look.Name = "SettingsTheme"; look.AccessibleName = "外观"; look.SelectedIndex = s.theme == "light" ? 1 : s.theme == "dark" ? 2 : 0;
        look.SelectedIndexChanged += delegate { if (!updatingSettings) ChangeTheme(new[] { "auto", "light", "dark" }[Math.Max(0, look.SelectedIndex)]); };
        general.Controls.Add(look);
        general.Resize += delegate { look.Width = Math.Max(S(160), general.Width - S(154)); };

        CardPanel tools = ColumnCard(542, 284, "right");
        Heading(tools, UiSymbol.Tools, "高级工具");
        Label toolsBody = Label("镜像测速与换源、多连接下载、DNS 设置。适合写代码、经常下载大文件的同学。", 10, false, SurfaceColor.Muted, 24, 70, 420, 50);
        toolsBody.Name = "SettingsToolsBody"; tools.Controls.Add(toolsBody);
        tools.Resize += delegate { toolsBody.Width = Math.Max(S(120), tools.Width - S(48)); };
        FlatAction openTools = Button("打开高级工具", SurfaceColor.Card, SurfaceColor.Blue, 24, 132, 200, 42);
        openTools.Name = "SettingsOpenTools"; openTools.ForeColor = SurfaceColor.Blue; openTools.Symbol = UiSymbol.External;
        openTools.Click += delegate { ShowPage(ToolsPage); };
        tools.Controls.Add(openTools);

        CardPanel about = PageCard(842, 290);
        Heading(about, UiSymbol.Info, "关于" + AppName);
        about.Controls.Add(Label(AppName + " " + VersionText + " · 学生开发的非官方工具，可以按学校配置使用。", 10, false, SurfaceColor.Ink, 24, 66, 900, 26));
        Label privacy = Label("密码用 Windows 自带的加密保存在本机，只发给学校登录页。默认不上传数据：除检查更新（GitHub）和你自己打开的云端 AI 外，只访问学校登录页。锐捷、自己填接口和只诊断的学校，还会访问微软或小米的联网检测地址，判断有没有登录。", 10, false, SurfaceColor.Muted, 24, 94, 900, 48);
        privacy.Name = "SettingsPrivacy"; privacy.AutoEllipsis = false; about.Controls.Add(privacy);
        Label dataDir = Label("数据目录：" + AppPaths.Data, 9, false, SurfaceColor.Faint, 24, 166, 900, 24);
        dataDir.Name = "SettingsDataDir"; about.Controls.Add(dataDir);
        FlatAction logs = Button("查看运行日志", SurfaceColor.Card, SurfaceColor.Ink, 24, 140, 150, 40);
        logs.Name = "SettingsOpenLogs"; logs.Click += delegate { OpenLog(); };
        FlatAction checkEnvironment = Button("运行环境自检", SurfaceColor.Card, SurfaceColor.Ink, 186, 140, 150, 40);
        checkEnvironment.Name = "SettingsEnvironmentCheck";
        checkEnvironment.Click += delegate
        {
            checkEnvironment.Enabled = false; checkEnvironment.Busy = true;
            ThreadPool.QueueUserWorkItem(delegate
            {
                string result;
                try { result = EnvironmentCheck.Run(true).Format(); }
                catch (Exception ex) { result = "环境自检失败：" + ex.Message; }
                Ui(delegate { if (!checkEnvironment.IsDisposed) { checkEnvironment.Busy = false; checkEnvironment.Enabled = true; ShowNotice(result); } });
            });
        };
        FlatAction portal = Button("打开认证页", SurfaceColor.Card, SurfaceColor.Ink, 348, 140, 150, 40);
        portal.Name = "SettingsOpenPortal"; portal.Symbol = UiSymbol.External; portal.Click += delegate { OpenPortal(); };
        FlatAction checkUpdate = Button("检查更新", SurfaceColor.Card, SurfaceColor.Ink, 510, 140, 130, 40);
        checkUpdate.Name = "SettingsCheckUpdate"; checkUpdate.Symbol = UiSymbol.Refresh;
        checkUpdate.Click += delegate { RunUpdateCheck(true); };
        about.Controls.Add(logs); about.Controls.Add(checkEnvironment); about.Controls.Add(portal); about.Controls.Add(checkUpdate);
        foreach (FlatAction button in new[] { logs, checkEnvironment, portal, checkUpdate }) button.Top = S(192);
        var autoUpdate = new UiCheck { Name = "SettingsAutoUpdate", Text = "每天自动检查一次新版本", Checked = s.updateCheck != false,
            Location = UiScale.Pt(24, 244), Size = UiScale.Sz(260, 30), Font = new Font("Microsoft YaHei UI", 10), ForeColor = SurfaceColor.Ink, AccessibleName = "每天自动检查一次新版本" };
        autoUpdate.CheckedChanged += delegate
        {
            if (updatingSettings) return;
            try { SettingsRecord next = AppSettings.Load(); next.updateCheck = autoUpdate.Checked; AppSettings.Save(next); }
            catch (Exception ex) { ShowNotice("保存失败：" + ex.Message); }
        };
        about.Controls.Add(autoUpdate);
        updateStatus = new UiLink { Name = "SettingsUpdateStatus", Text = updateStatusText, Font = new Font(UiFont.Family, 9.5f),
            Location = UiScale.Pt(300, 244), Size = UiScale.Sz(500, 30), TextAlign = ContentAlignment.MiddleLeft, ForeColor = updateStatusColor };
        updateStatus.Click += delegate
        {
            UpdateCheckRecord record = UpdateChecker.LoadRecord();
            if (UpdateChecker.HasNewer(record, UpdateChecker.Current)) OpenUrl(record.url ?? UpdateChecker.ReleasesPage);
        };
        about.Controls.Add(updateStatus);
        if (updateStatusText.Length == 0) ShowUpdateRecord(UpdateChecker.LoadRecord(), false);
    }

    // ---- Update check: reads GitHub's latest release, never downloads anything. ----
    private bool updateChecking, autoUpdateChecked;
    private Label updateStatus;
    private string updateStatusText = "";
    private Color updateStatusColor = SurfaceColor.Muted;

    private void AutoCheckUpdates()
    {
        autoUpdateChecked = true;
        try { if (AppSettings.Load().updateCheck == false) return; }
        catch { return; }
        UpdateCheckRecord record = UpdateChecker.LoadRecord();
        if (UpdateChecker.Due(record, DateTime.UtcNow)) RunUpdateCheck(false);
        else ShowUpdateRecord(record, false);
    }

    private void RunUpdateCheck(bool manual)
    {
        if (updateChecking) return;
        updateChecking = true;
        SetUpdateStatus("正在检查更新…", SurfaceColor.Muted);
        ThreadPool.QueueUserWorkItem(delegate
        {
            UpdateCheckRecord record = null;
            string error = null;
            try { record = UpdateChecker.Check(UpdateChecker.LoadRecord(), DateTime.UtcNow, 10000); }
            catch (Exception ex) { error = ex.Message; }
            Ui(delegate
            {
                updateChecking = false;
                if (record != null) { ShowUpdateRecord(record, manual); return; }
                AppLog.Write("检查更新失败：" + error);
                SetUpdateStatus("检查更新失败，稍后会再试", SurfaceColor.Muted);
                if (manual) ShowNotice("检查更新失败：" + error);
            });
        });
    }

    // Each new version is announced once; the settings line keeps showing it.
    private void ShowUpdateRecord(UpdateCheckRecord record, bool manual)
    {
        if (!UpdateChecker.HasNewer(record, UpdateChecker.Current))
        {
            SetUpdateStatus(record.checkedUtc > 0 ? "已是最新版本" : "", SurfaceColor.Muted);
            if (manual) ShowNotice("已是最新版本（" + VersionText + "）");
            return;
        }
        SetUpdateStatus("发现新版本 " + record.latestTag + "，点此打开下载页  ›", SurfaceColor.Blue);
        if (manual || record.announcedTag != record.latestTag)
        {
            ShowNotice("发现新版本 " + record.latestTag + "，可在「设置 › 关于」打开下载页");
            record.announcedTag = record.latestTag;
            UpdateChecker.SaveRecord(record);
        }
    }

    private void SetUpdateStatus(string text, Color color)
    {
        updateStatusText = text; updateStatusColor = color;
        if (updateStatus == null || updateStatus.IsDisposed) return;
        updateStatus.Text = text; updateStatus.ForeColor = color;
    }

    private void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { ShowNotice("无法打开浏览器：" + ex.Message); }
    }

    private bool SaveAccountPage(AntdUI.Input account, AntdUI.Input password)
    {
        try
        {
            string username = account.Text.Trim();
            if (username.Length == 0) throw new InvalidOperationException("请填写校园网账号。");
            if (!SchoolStore.Current.CanLogin) throw new InvalidOperationException(SchoolStore.Configured ? "这个学校设置为手动登录，不用保存账号。" : "请先在上面选择你的学校。");
            SettingsRecord previous = AppSettings.Load();
            string encryptedBackup = File.Exists(AppPaths.Secret) ? File.ReadAllText(AppPaths.Secret, Encoding.UTF8) : null;
            try
            {
                if (password.Text.Length > 0) CredentialStore.Save(username, password.Text);
                else CredentialStore.SaveKeepingPassword(username);
                StartupManager.Sync(previous);
            }
            catch
            {
                try
                {
                    if (encryptedBackup == null) { if (File.Exists(AppPaths.Secret)) File.Delete(AppPaths.Secret); }
                    else AtomicFile.Write(AppPaths.Secret, encryptedBackup);
                    StartupManager.Sync(previous);
                }
                catch { }
                throw;
            }
            password.Clear();
            AppLog.Write("校园网账号已保存");
            ShowNotice("账号已保存，密码已加密保存在本机。");
            InvalidatePage(SettingsPage); InvalidatePage(SchoolPage); ShowPage(SettingsPage);
            return true;
        }
        catch (Exception ex) { ShowNotice("保存失败：" + ex.Message); return false; }
    }

    private void AddSettingsSwitch(CardPanel card, int y, string name, string title, string subtitle, bool enabled, Action<bool> changed, bool rule)
    {
        Label heading = Label(title, 11, true, UiColor.Ink, 24, y + 2, 370, 28);
        Label detail = Label(subtitle, 9, false, UiColor.Muted, 24, y + 30, 430, 24);
        card.Controls.Add(heading); card.Controls.Add(detail);
        var toggle = new ModernSwitch { Name = name, Location = UiScale.Pt(461, y + 12), Value = enabled, AccessibleName = title, Fill = SurfaceColor.Blue };
        toggle.Changed += delegate { if (!updatingSettings) changed(toggle.Value); };
        card.Controls.Add(toggle);
        Panel separator = null;
        if (rule) { separator = new Panel { Location = UiScale.Pt(24, y + 66), Size = new Size(S(520), 1), BackColor = SurfaceColor.Border }; card.Controls.Add(separator); }
        card.Resize += delegate {
            toggle.Left = card.Width - toggle.Width - S(30);
            heading.Width = detail.Width = Math.Max(S(120), toggle.Left - heading.Left - S(16));
            if (separator != null) separator.Width = card.Width - S(48);
        };
    }

    // One switch drives both the sign-in launch and the recovery monitor; the
    // advanced options only tune how recovery behaves while it is on.
    private void SaveKeepOnline(bool? enabled, int? mode, int? interval, bool? quick)
    {
        if (updatingSettings) return;
        try
        {
            SettingsRecord previous = AppSettings.Load();
            bool on = enabled ?? (previous.autoLogin || previous.priorityMode != "Off");
            // The recovery timing is stored inside priorityMode, which is "Off"
            // while the switch is off; keep the choice on screen until it is on.
            if (!on && enabled == null && mode.HasValue) return;
            if (on && !SchoolStore.Configured) throw new InvalidOperationException("请先选择你的学校。");
            if (on && SchoolStore.Current.CanLogin && !File.Exists(AppPaths.Secret))
                throw new InvalidOperationException("请先在左边保存校园网账号和密码。");
            if (!mode.HasValue) mode = SettingsChoice("SettingsMode");
            string chosen = mode.HasValue ? (mode.Value == 1 ? "Preferred" : "Smart") : (previous.priorityMode == "Preferred" ? "Preferred" : "Smart");
            var next = new SettingsRecord { autoLogin = on, priorityMode = on ? chosen : "Off",
                quickRecheck = quick ?? (previous.quickRecheck != false), checkIntervalSeconds = interval ?? previous.checkIntervalSeconds,
                carrier = previous.carrier, minimizeToTray = previous.minimizeToTray, reduceAnimations = previous.reduceAnimations,
                updateCheck = previous.updateCheck, netcareCloud = previous.netcareCloud, netcareWatch = previous.netcareWatch, theme = previous.theme };
            AppSettings.Save(next);
            try
            {
                StartupManager.Sync(next);
                if (on && startLiveServices) StartupManager.StartBackground();
            }
            catch
            {
                AppSettings.Save(previous);
                try { StartupManager.Sync(previous); } catch { }
                throw;
            }
            AppLog.Write(on ? "自动保持在线已开启（" + (next.priorityMode == "Preferred" ? "始终" : "智能") + "，每 " + (next.checkIntervalSeconds ?? 45) + " 秒检查）" : "自动保持在线已关闭");
        }
        catch (Exception ex) { ShowNotice("设置失败：" + ex.Message); }
        SyncSettingsPage(true);
        RefreshStatus();
    }

    private int? SettingsChoice(string name)
    {
        PageSurface surface;
        if (!pageCache.TryGetValue(SettingsPage, out surface)) return null;
        ComboBox choice = surface.Panel.Controls.Cast<Control>().SelectMany(card => card.Controls.OfType<ComboBox>()).FirstOrDefault(c => c.Name == name);
        return choice == null || choice.SelectedIndex < 0 ? (int?)null : choice.SelectedIndex;
    }

    private void SyncSettingsPage(bool refreshStrategy)
    {
        PageSurface surface;
        if (!pageCache.TryGetValue(SettingsPage, out surface)) return;
        bool previousUpdating = updatingSettings; updatingSettings = true;
        try
        {
            SettingsRecord settings = AppSettings.Load();
            foreach (Control card in surface.Panel.Controls)
            {
                foreach (ModernSwitch toggle in card.Controls.OfType<ModernSwitch>())
                {
                    if (toggle.Name == "Settings_KeepOnline") toggle.Value = settings.autoLogin || settings.priorityMode != "Off";
                    if (toggle.Name == "Settings_Tray") toggle.Value = settings.minimizeToTray;
                    if (toggle.Name == "Settings_Animation") toggle.Value = settings.reduceAnimations;
                }
                foreach (CheckBox check in card.Controls.OfType<CheckBox>().Where(c => c.Name == "SettingsQuickRecheck"))
                    check.Checked = settings.quickRecheck != false;
                if (refreshStrategy) foreach (ComboBox choice in card.Controls.OfType<ComboBox>())
                {
                    if (choice.Name == "SettingsMode" && settings.priorityMode != "Off") choice.SelectedIndex = settings.priorityMode == "Preferred" ? 1 : 0;
                    if (choice.Name == "SettingsInterval") choice.SelectedIndex = settings.checkIntervalSeconds == 30 ? 0 : settings.checkIntervalSeconds == 60 ? 2 : 1;
                }
            }
            UiMotion.Configure(settings.reduceAnimations);
        }
        catch (Exception ex) { ShowNotice("设置无法读取：" + ex.Message); }
        finally { updatingSettings = previousUpdating; }
    }

    private void UpdateTrayIcon()
    {
        bool enabled = false;
        try { enabled = AppSettings.Load().minimizeToTray; } catch { }
        if (!enabled)
        {
            if (trayIcon != null) { trayIcon.Dispose(); trayIcon = null; }
            return;
        }
        if (trayIcon != null) return;
        var menu = new ContextMenuStrip();
        menu.Items.Add("打开" + AppName, null, delegate { ShowFromTray(); });
        menu.Items.Add("立即检测", null, delegate { ShowFromTray(); ShowPage(HomePage); RunDetection(); });
        menu.Items.Add("网络体检", null, delegate { ShowFromTray(); ShowPage(CheckupPage); });
        menu.Items.Add("查看运行日志", null, delegate { OpenLog(); });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出", null, delegate
        {
            exitingFromTray = true;
            ShowFromTray();
            Close();
        });
        trayIcon = new NotifyIcon { Text = AppName + " · 校园网助手", Icon = Icon ?? SystemIcons.Application,
            ContextMenuStrip = menu, Visible = true };
        trayIcon.DoubleClick += delegate { ShowFromTray(); };
    }

    private void ShowFromTray()
    {
        WindowBehavior.RestoreAndActivate(this);
    }

    // ---- Opening at a page: "--page", the tray menus, a second launch. ----
    private string requestedPage;
    private EventWaitHandle openRequestSignal;
    private RegisteredWaitHandle openRequestWait;

    internal void RequestPage(string page)
    {
        if (page == null) return;
        if (firstPresentationComplete && IsHandleCreated) ShowPage(page);
        else requestedPage = page;
    }

    private void ListenForOpenRequests()
    {
        try
        {
            openRequestSignal = WindowSignal.Create();
            openRequestWait = ThreadPool.RegisterWaitForSingleObject(openRequestSignal, delegate
            {
                Ui(delegate
                {
                    if (IsDisposed) return;
                    string page = WindowSignal.TakeRequest();
                    ShowFromTray();
                    if (page != null) ShowPage(page);
                });
            }, null, -1, false);
            FormClosed += delegate
            {
                if (openRequestWait != null) openRequestWait.Unregister(null);
                if (openRequestSignal != null) openRequestSignal.Dispose();
            };
        }
        catch (Exception ex) { AppLog.Write("无法监听窗口打开请求：" + ex.Message); }
    }

    private void DashboardFormClosing(object sender, FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing && !exitingFromTray && reopenPage == null && trayIcon != null)
        {
            e.Cancel = true;
            Hide();
            AppLog.Write("主界面已最小化到系统托盘");
        }
    }

    private void TryStartMonitor()
    {
        try
        {
            if (AppSettings.ParseMode(AppSettings.Load().priorityMode) != PriorityMode.Off)
                StartupManager.StartBackground();
        }
        catch (Exception ex) { AppLog.Write("后台监控未启动：" + ex.Message); }
    }

    // Reading adapters, Wi-Fi and history files takes 10-20 ms each. That is done on
    // another thread; the window thread only puts the results on screen.
    private bool sampling, linkKnown;
    private void LiveTick(object sender, EventArgs e)
    {
        long elapsed = refreshClock.ElapsedMilliseconds;
        if (elapsed - lastDetailsMs >= 5000) {
            PageSurface checkup;
            if (currentPage == CheckupPage && pageCache.TryGetValue(currentPage, out checkup)) RefreshDiagnosisNetwork(checkup.Panel);
        }
        if (!sampling)
        {
            bool details = elapsed - lastDetailsMs >= 5000 || !linkKnown, wireless = linkWireless, wifi = elapsed - lastWifiMs >= 2000;
            sampling = true;
            if (details) lastDetailsMs = elapsed;
            if (wifi) lastWifiMs = elapsed;
            ThreadPool.QueueUserWorkItem(delegate
            {
                SpeedSample speed = null; LinkSnapshot link = null; WifiStatus signal = null; bool linkFailed = false;
                try { speed = speedMonitor.Read(); } catch { }
                if (details) try { link = PortalProbe.Link(); } catch { linkFailed = true; }
                if (link != null) wireless = link.Wireless;
                if (wifi && wireless) try { signal = WifiInfo.Current(); } catch { }
                Ui(delegate
                {
                    sampling = false;
                    if (speed == null) { if (HomeUiActive) heroDown.Text = "暂不可用"; }
                    else
                    {
                        lastSpeedSample = speed;
                        if (stabilityView != null) stabilityView.Monitor.SetTraffic(speed.AdapterName, speed.Download, speed.Upload);
                        ApplySpeedSample();
                    }
                    if (link != null) ApplyLink(link); else if (linkFailed) { currentLinkState = LinkState.Disconnected; linkKnown = true; }
                    if (wifi) ApplyWifiReading(signal);
                    if (details) RefreshStatus();
                });
            });
        }
        if (elapsed - lastLogMs >= 10000) { lastLogMs = elapsed; RefreshHomeCards(); }
        // Well after start-up, so the first screen never waits on the network.
        if (!autoUpdateChecked && elapsed >= 15000) AutoCheckUpdates();
        if (currentLinkState == LinkState.Ready && elapsed - lastPingMs >= 30000)
        {
            lastPingMs = elapsed;
            RunPing();
        }
        RefreshStatus();
        try
        {
            if (AppSettings.ParseMode(AppSettings.Load().priorityMode) == PriorityMode.Off &&
                !probing && elapsed - lastProbeMs >= 60000)
            {
                lastProbeMs = elapsed;
                ProbeInBackground(false);
            }
        }
        catch { }
    }

    private bool HomeUiActive { get { return currentPage == HomePage && Visible && WindowState != FormWindowState.Minimized && !windowLayoutParked && !nativeRestoreDispatch && !restoredPaintQueued; } }

    private void ApplySpeedSample()
    {
        if (!HomeUiActive || lastSpeedSample == null) return;
        string down = NetworkSpeedMonitor.Format(lastSpeedSample.Download);
        if (heroDown.Text != down) heroDown.Text = down;
    }

    private void RefreshWifi()
    {
        WifiStatus wifi = null;
        try { if (linkWireless) wifi = WifiInfo.Current(); } catch { }
        ApplyWifiReading(wifi);
    }

    private void ApplyWifiReading(WifiStatus wifi)
    {
        if (wifi != null && wifiLastBssid != null && wifi.Bssid != wifiLastBssid) wifiRoamCount++;
        if (wifi != null) wifiLastBssid = wifi.Bssid;
        lastWifi = wifi;
        ApplyWifi();
    }

    private void ApplyWifi()
    {
        if (HomeUiActive)
        {
            string value, caption;
            if (currentLinkState == LinkState.Ready && !linkWireless) { value = "有线"; caption = "网络连接"; }
            else if (lastWifi == null) { value = "—"; caption = "Wi-Fi 信号"; }
            else { value = CampusStabilityLog.Signal(lastWifi); caption = "Wi-Fi 信号 · " + lastWifi.Grade; }
            if (wifiValue.Text != value) wifiValue.Text = value;
            if (wifiCaption.Text != caption) wifiCaption.Text = caption;
        }
        if (currentPage == GamePage) ApplyGameWifi();
    }

    private void RefreshNetworkDetails()
    {
        try
        {
            ApplyLink(PortalProbe.Link());
        }
        catch { currentLinkState = LinkState.Disconnected; }
    }

    private void ApplyLink(LinkSnapshot link)
    {
        linkKnown = true;
        currentLinkState = link.State;
        linkWireless = link.Wireless;
        if (currentLinkIdentity == link.Identity) return;
        currentLinkIdentity = link.Identity;
        localPortal = PortalState.Unknown;
        localObservedAt = DateTime.MinValue;
        lastProbeMs = -60000;
    }

    // Recent events, network quality and drops: read elsewhere, shown here, and only
    // when a file really changed.
    private bool readingHome;
    private void RefreshHomeCards()
    {
        if (!HomeUiActive || readingHome) return;
        readingHome = true;
        DateTime quality = qualityStamp, outage = outageStamp, day = outageDay; string slot = qualitySlot;
        ThreadPool.QueueUserWorkItem(delegate
        {
            string[] events = null; HomeReading q = null, o = null;
            try { events = ReadRecentEvents(); } catch { }
            try { q = ReadQuality(quality, slot, false); } catch { }
            try { o = ReadOutages(outage, day, false); } catch { }
            Ui(delegate
            {
                readingHome = false;
                if (!HomeUiActive) return;
                if (events != null) ShowRecentEvents(events);
                if (q != null) ShowQuality(q);
                if (o != null) ShowOutages(o);
            });
        });
    }
    private sealed class HomeReading { internal DateTime Stamp, Day; internal string Slot; internal QualitySummary Quality; internal OutageSummary Outages; internal bool Recording; }

    private void RefreshStatus()
    {
        bool monitoring;
        try { monitoring = AppSettings.ParseMode(AppSettings.Load().priorityMode) != PriorityMode.Off; }
        catch { monitoring = false; }
        if (startLiveServices && !linkKnown && SchoolStore.Configured) return;   // still "正在检查网络"
        string keep = monitoring ? "自动保持在线已开启" : "自动保持在线未开启";
        if (!SchoolStore.Configured)
        {
            SetStatus("setup", "先选择你的学校", "可以自动识别，也可以粘贴同学分享的配置");
            return;
        }
        if (currentLinkState != LinkState.Ready)
        {
            SetStatus("disconnected", "网络未连接",
                currentLinkState == LinkState.NoIp ? "还没有取得 IP 地址，稍等一下或重新连接 Wi-Fi" : "Wi-Fi 或网线没有连接");
            return;
        }
        MonitorStatusRecord monitorStatus = monitoring ? MonitorStatusStore.Read() : null;
        bool freshLocal = localObservedAt != DateTime.MinValue &&
            DateTime.Now - localObservedAt < TimeSpan.FromSeconds(60) &&
            (monitorStatus == null || localObservedAt.ToUniversalTime().Ticks > monitorStatus.updatedUtc);
        if (monitoring && !freshLocal)
        {
            MonitorStatusRecord status = monitorStatus;
            if (status == null || status.updatedUtc <= 0 ||
                DateTime.UtcNow.Ticks - status.updatedUtc > TimeSpan.FromSeconds(100).Ticks)
            {
                SetStatus("checking", "正在检查网络", "稍等几秒 · " + keep);
                return;
            }
            if (status.state == "online")
            {
                string since = "";
                if (status.onlineSinceUtc > 0)
                {
                    TimeSpan seen = DateTime.UtcNow - new DateTime(status.onlineSinceUtc, DateTimeKind.Utc);
                    since = seen.TotalHours >= 1 ? "已在线 " + (int)seen.TotalHours + " 小时 " + seen.Minutes + " 分 · " : "已在线 " + Math.Max(1, (int)seen.TotalMinutes) + " 分钟 · ";
                }
                SetStatus("online", StatusHeading("online"), since + keep);
                return;
            }
            SetStatus(status.state, StatusHeading(status.state), FriendlyMonitorMessage(status) + " · " + keep);
            return;
        }
        string state = localPortal == PortalState.Online ? "online" : localPortal == PortalState.AuthenticationRequired ? "auth-required" : "unknown";
        SetStatus(state, StatusHeading(state), (state == "online" ? "校园网已认证" :
            state == "auth-required" ? "校园网认证已失效，点“重新认证”" :
            localObservedAt == DateTime.MinValue ? "点“立即检测”确认状态" : "暂时无法确认认证状态") + " · " + keep);
    }

    private static string FriendlyMonitorMessage(MonitorStatusRecord status)
    {
        switch (status.state)
        {
            case "auth-required": return "校园网认证已失效";
            case "recovering": return "正在重新认证";
            case "confirming": return "认证页要求登录，正在再确认一次";
            case "paused": return status.message == "电脑已锁屏" ? "电脑已锁屏，暂停自动恢复" : "长时间没有操作，暂停自动恢复";
            case "limited": return "10 分钟内已自动恢复 3 次，稍后再试";
            case "disconnected": return "网络没有连接";
            default: return "暂时无法确认认证状态";
        }
    }

    private static string StatusHeading(string state)
    {
        if (state == "online") return "网络正常";
        if (state == "auth-required") return "需要重新认证";
        if (state == "recovering") return "正在自动恢复";
        if (state == "confirming") return "正在确认状态";
        if (state == "paused") return "自动恢复已暂停";
        if (state == "disconnected") return "网络未连接";
        if (state == "limited") return "自动恢复暂停中";
        if (state == "checking") return "正在检查网络";
        return "状态待确认";
    }

    private void SetStatus(string state, string title, string detail)
    {
        if (!HomeUiActive) return;
        if (statusTitle.Text != title) statusTitle.Text = title;
        if (statusDetail.Text != detail) statusDetail.Text = detail;
        bool good = state == "online";
        bool warn = state == "auth-required" || state == "limited";
        string glyph = good ? "✓" : state == "recovering" || state == "checking" || state == "confirming" ? "↻" : "!";
        if (statusIcon.Text != glyph) statusIcon.Text = glyph;
        statusIcon.ForeColor = good ? UiColor.Green : warn ? SurfaceColor.Amber : state == "disconnected" ? SurfaceColor.Muted : UiColor.Blue;
        Color[] tone = HeroColors(state);
        if (hero.Gradient == null || hero.Gradient[0] != tone[0]) { hero.Gradient = tone; hero.Invalidate(true); }
        bool showRepair = (warn || state == "unknown" && localObservedAt != DateTime.MinValue) && SchoolStore.Configured;
        string repairText = SchoolStore.Current.system == SchoolSystems.Manual ? "打开登录页" : "重新认证";
        if (repairButton.Text != repairText) repairButton.Text = repairText;
        string detectText = SchoolStore.Configured ? "立即检测" : "选择学校";
        if (loginButton.Text != detectText) { loginButton.Text = detectText; loginButton.Symbol = SchoolStore.Configured ? UiSymbol.Refresh : UiSymbol.School; }
        // The useful next step is the solid button.
        repairButton.Hero = showRepair ? FlatAction.HeroTone.Solid : FlatAction.HeroTone.Glass;
        loginButton.Hero = showRepair ? FlatAction.HeroTone.Glass : FlatAction.HeroTone.Solid;
        if (repairButton.Visible != showRepair) { repairButton.Visible = showRepair; LayoutHeroText(); }
    }

    private void RefreshRecentEvents()
    {
        if (!HomeUiActive) return;
        try { string[] lines = ReadRecentEvents(); if (lines != null) ShowRecentEvents(lines); }
        catch { /* Another process may be appending to the shared log. */ }
    }

    private static string[] ReadRecentEvents()
    {
            if (!File.Exists(AppPaths.Log)) return null;
            var friendly = new List<string>();
            foreach (string line in AppLog.ReadTail(AppPaths.Log, 65536))
            {
                string text = FriendlyLogLine(line);
                if (text == null) continue;
                // Collapse repeats such as several "网络正常" checks in a row.
                if (friendly.Count > 0 && friendly[friendly.Count - 1].Substring(6) == text.Substring(6)) friendly[friendly.Count - 1] = text;
                else friendly.Add(text);
            }
            return Enumerable.Reverse(friendly).Take(5).ToArray();
    }

    private void ShowRecentEvents(string[] lines)
    {
            for (int i = 0; i < recentLines.Length; i++)
            {
                string text = i < lines.Length ? "●   " + lines[i] : (i == 0 ? "还没有记录。登录、掉线和自动恢复都会显示在这里。" : "");
                if (recentLines[i].Text != text) recentLines[i].Text = text;
                recentLines[i].ForeColor = i < lines.Length && (lines[i].Contains("失效") || lines[i].Contains("失败") || lines[i].Contains("暂停"))
                    ? SurfaceColor.Amber : i < lines.Length ? UiColor.Ink : SurfaceColor.Muted;
            }
    }

    // Turns technical log lines into short, plain sentences; noise returns null.
    internal static string FriendlyLogLine(string line)
    {
        if (String.IsNullOrWhiteSpace(line) || line.Length < 21) return null;
        string time = line.Substring(11, 5);
        string message = line.Substring(20).Trim();
        string[][] map = {
            new[] { "自动恢复成功", "认证掉线，已自动恢复" },
            new[] { "二次确认：认证会话失效", "检测到校园网认证失效" },
            new[] { "校园网登录成功", "已登录校园网" },
            new[] { "校园网已经登录", "已登录校园网" },
            new[] { "手动检测：", null },
            new[] { "自动恢复失败", "自动恢复没有成功，稍后会再试" },
            new[] { "10 分钟内已主动恢复 3 次", "恢复太频繁，暂停 10 分钟" },
            new[] { "校内认证页暂时波动", "认证服务器响应不稳定，未做处理" },
            new[] { "电脑已锁屏", "电脑锁屏，暂停自动恢复" },
            new[] { "电脑已空闲约 20 分钟", "长时间没有操作，暂停自动恢复" },
            new[] { "本机优先后台监控已启动", "自动保持在线已启动" },
            new[] { "本机优先后台监控已停止", "自动保持在线已停止" },
            new[] { "网卡尚未取得有效 IP", "网络还没连上" },
            new[] { "Wi-Fi 已断开", "Wi-Fi 断开了" },
            new[] { "网络连接已断开", "网络断开了" },
            new[] { "校园网认证在线", "网络正常" },
            new[] { "界面认证操作：", null },
            new[] { "自动保持在线已", null },
            new[] { "校园网账号已保存", "账号已保存" },
        };
        foreach (string[] entry in map)
        {
            int at = message.IndexOf(entry[0], StringComparison.Ordinal);
            if (at < 0) continue;
            string text = entry[1] ?? message.Substring(at + (entry[0].EndsWith("：") ? entry[0].Length : 0));
            return time + "    " + text.TrimEnd('。');
        }
        return null;
    }

    private void RunDetection() { ProbeInBackground(true); }

    private void ProbeInBackground(bool userRequested)
    {
        if (probing) return;
        probing = true;
        if (userRequested) { loginButton.Enabled = false; loginButton.Busy = true; }
        ThreadPool.QueueUserWorkItem(delegate
        {
            PortalState state = PortalState.Unknown;
            string message;
            try
            {
                LinkSnapshot link = PortalProbe.Link();
                if (link.State != LinkState.Ready)
                    message = link.State == LinkState.NoIp ? "还没有取得 IP 地址" : "网络没有连接";
                else
                {
                    state = PortalProbe.Check();
                    message = state == PortalState.Online ? "网络正常，校园网已认证" :
                        state == PortalState.AuthenticationRequired ? "校园网认证已失效" : "暂时无法确认认证状态";
                    if (PortalProbe.Link().Identity != link.Identity)
                    { state = PortalState.Unknown; message = "检测时网络发生了变化，请再检测一次"; }
                }
            }
            catch (Exception ex) { message = "检测失败：" + ex.Message; }
            if (userRequested) AppLog.Write("手动检测：" + message);
            PortalState result = state;
            Ui(delegate
            {
                localPortal = result;
                localObservedAt = DateTime.Now;
                probing = false;
                loginButton.Busy = false;
                loginButton.Enabled = !authenticating;
                RefreshStatus();
                if (userRequested) ShowNotice(message);
            });
        });
    }

    private void RunLogin(bool confirmFirst) { RunLogin(confirmFirst, null); }
    private void RunLogin(bool confirmFirst, FlatAction source) { RunLogin(confirmFirst, source, null); }

    // done receives the login result once the buttons are usable again; -1 when nothing was submitted.
    private void RunLogin(bool confirmFirst, FlatAction source, Action<int> done)
    {
        if (authenticating) { ShowNotice("认证正在进行，请等一下。"); if (done != null) done(-1); return; }
        if (!SchoolStore.Configured) { ShowNotice("请先选择你的学校。"); ShowPage(SchoolPage); if (done != null) done(-1); return; }
        if (!SchoolStore.Current.CanLogin) { OpenPortal(); ShowNotice("这个学校设置为手动登录，已打开登录页"); if (done != null) done(-1); return; }
        if (!File.Exists(AppPaths.Secret)) { ShowNotice("请先在“设置”里保存校园网账号和密码。"); if (done != null) done(-1); return; }
        authenticating = true;
        loginButton.Enabled = false;
        repairButton.Enabled = false; repairButton.Busy = true;
        if (source != null && source != repairButton) { source.Enabled = false; source.Busy = true; }
        ThreadPool.QueueUserWorkItem(delegate
        {
            string message;
            int code = -1;
            try
            {
                if (confirmFirst)
                {
                    LinkSnapshot firstLink = PortalProbe.Link();
                    if (firstLink.State != LinkState.Ready) { message = "网络没有连接，未执行认证。"; goto Done; }
                    PortalState first = PortalProbe.Check();
                    if (first == PortalState.Online) { message = "校园网已在线，无需重新认证。"; code = 0; goto Done; }
                    if (first != PortalState.AuthenticationRequired) { message = "认证状态不明确，未执行认证。"; goto Done; }
                    Thread.Sleep(5000);
                    LinkSnapshot secondLink = PortalProbe.Link();
                    if (secondLink.State != LinkState.Ready || secondLink.Identity != firstLink.Identity ||
                        PortalProbe.Check() != PortalState.AuthenticationRequired)
                    {
                        message = "两次检查结果不一致，未执行认证。";
                        goto Done;
                    }
                }
                code = CampusLogin.Run(true);
                message = code == 0 ? "校园网已在线或登录成功。" :
                    code == 3 ? "已经有登录任务在进行，请稍后再试。" :
                    code == 2 ? (CampusLogin.LastRefused ? "登录被学校拒绝，已暂停自动登录。\n" + CampusLogin.LastProblem + "\n处理好后重新填写密码。" : CampusLogin.LastProblem ?? "需要你处理一下，可以查看运行日志。") :
                    code == 4 ? "登录尝试太频繁，10 分钟后再试。" : "登录没有成功。" + (CampusLogin.LastProblem ?? "可以查看运行日志。");
                if (code == 0) ConnectionMonitor.NotifyManualLogin();
            }
            catch (Exception ex) { message = "认证操作失败：" + ex.Message; }
        Done:
            AppLog.Write("界面认证操作：" + message);
            Ui(delegate
            {
                authenticating = false;
                loginButton.Enabled = true;
                repairButton.Busy = false;
                repairButton.Enabled = true;
                if (source != null && !source.IsDisposed) { source.Busy = false; source.Enabled = true; }
                RefreshRecentEvents();
                ShowNotice(message);
                if (code == 0) ProbeInBackground(false);
                if (done != null) done(code);
            });
        });
    }

    private void StartDetailedDiagnosis(FlatAction button)
    {
        if (diagnosing || diagnosisStates == null || button == null || button.IsDisposed) return;
        diagnosing = true; RenderDiagnosisState();
        ThreadPool.QueueUserWorkItem(delegate
        {
            DiagnosisSnapshot result;
            try { result = CampusDiagnostics.Run(); }
            catch (Exception ex) {
                result = new DiagnosisSnapshot { States = Enumerable.Repeat("无法判断", 8).ToArray(), Details = Enumerable.Repeat("检测未完成", 8).ToArray(),
                    Summary = "体检没有完成", Latency = "延迟  未测得", Loss = "未响应  无法判断", Advice = "体检没有完成：" + ex.Message + "；不会因此重新登录。" };
            }
            AppLog.Write("网络体检完成");
            LinkSnapshot link = null;
            try { link = PortalProbe.Link(); } catch { }
            NetworkFix fix = NetworkFixes.Choose(result, link != null && link.Wireless, NetworkFixes.SystemProxyEnabled());
            Ui(delegate
            {
                diagnosing = false; lastDiagnosis = result;
                currentFix = fix; fixAdapter = link == null ? null : link.AdapterName;
                RearrangeShown(null, RenderDiagnosisState);
            });
        });
    }

    // Saves a Markdown report for the network centre; nothing is sent anywhere.
    private void ExportRepairReport()
    {
        string path;
        using (var dialog = new SaveFileDialog { Title = "保存报修报告", Filter = "Markdown 文档 (*.md)|*.md|文本文件 (*.txt)|*.txt",
            FileName = "稳连报修报告-" + DateTime.Now.ToString("yyyyMMdd-HHmm") + ".md",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), OverwritePrompt = true })
        {
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            path = dialog.FileName;
        }
        DiagnosisSnapshot diagnosis = lastDiagnosis;
        ThreadPool.QueueUserWorkItem(delegate
        {
            string error = null;
            try
            {
                LinkSnapshot link = null; WifiStatus wifi = null;
                try { link = PortalProbe.Link(); if (link != null && link.Wireless) wifi = WifiInfo.Current(); } catch { }
                QualitySummary quality = QualitySummary.From(QualityHistory.Load(AppPaths.Quality, DateTime.UtcNow.AddHours(-25), DateTime.UtcNow.AddMinutes(1)), DateTime.Now);
                string report = RepairReport.Build(DateTime.Now, VersionText, link, wifi, diagnosis, quality, OutageHistory.Load(AppPaths.OutageHistory));
                File.WriteAllText(path, report, new UTF8Encoding(true));
                AppLog.Write("已导出报修报告");
            }
            catch (Exception ex) { error = ex.Message; }
            Ui(delegate
            {
                if (error != null) { ShowNotice("报告保存失败：" + error); return; }
                ShowNotice("报修报告已保存，不含账号、密码和 MAC 地址");
                try { Process.Start("explorer.exe", "/select,\"" + path + "\"").Dispose(); } catch { }
            });
        });
    }

    private void RunFix(NetworkFix fix)
    {
        if (fix == null || fixing) return;
        switch (fix.Kind)
        {
            case NetworkFixes.WifiSettings: OpenUrl(fix.Title.Contains("Wi-Fi") ? "ms-settings:network-wifi" : "ms-settings:network-ethernet"); return;
            case NetworkFixes.ProxySettings: OpenUrl("ms-settings:network-proxy"); return;
            case NetworkFixes.Login: RunLogin(true, diagnosisFix); return;
            case NetworkFixes.Monitor: OpenGameMode(true); return;
        }
        if (fix.Kind != NetworkFixes.RenewIp) return;
        if (!NetworkFixes.ValidAdapterName(fixAdapter)) { ShowNotice("网卡名称无法识别，请在 Windows 网络设置里断开后重新连接"); return; }
        fixing = true; diagnosisFix.Busy = true; diagnosisFix.Enabled = false;
        string adapter = fixAdapter;
        ThreadPool.QueueUserWorkItem(delegate
        {
            string message;
            int code = NetworkFixes.RunElevated(NetworkFixes.RenewIp, adapter, 120000, out message);
            Ui(delegate
            {
                fixing = false;
                if (!diagnosisFix.IsDisposed) { diagnosisFix.Busy = false; diagnosisFix.Enabled = true; }
                if (code == 0) { ShowNotice("已重新获取 IP 地址，正在重新体检"); StartDetailedDiagnosis(diagnosisRun); }
                else if (code == NetworkFixes.Cancelled) ShowNotice(message);
                else ShowNotice("重新获取 IP 地址没有成功" + (message.Length > 0 ? "：" + message : "，详情见运行日志"));
            });
        });
    }

    private void RenderDiagnosisState()
    {
        if (currentPage != CheckupPage || diagnosisSummary == null || diagnosisSummary.IsDisposed) return;
        if (diagnosisRoute != null) { diagnosisRoute.Verified = !diagnosing && lastDiagnosis != null && lastDiagnosis.States.All(value => value == "正常"); diagnosisRoute.Invalidate(); }
        diagnosisRun.Enabled = diagnosisRetry.Enabled = !diagnosing;
        diagnosisRun.Busy = diagnosisRetry.Busy = diagnosing;
        diagnosisRun.Text = diagnosing ? "正在体检…" : lastDiagnosis == null ? "开始体检" : "重新体检";
        diagnosisRetry.Text = diagnosing ? "正在体检…" : "重新体检";
        if (diagnosing)
        {
            diagnosisSummary.Text = "正在检查 8 个环节，大约需要 10 秒…";
            for (int i = 0; i < diagnosisStates.Length; i++)
            { diagnosisStates[i].Text = "检测中"; diagnosisStates[i].ForeColor = UiColor.Blue; diagnosisDetails[i].Text = "正在等待结果"; }
            return;
        }
        if (lastDiagnosis == null) return;
        diagnosisSummary.Text = lastDiagnosis.Summary;
        diagnosisLatency.Text = lastDiagnosis.Latency; diagnosisLoss.Text = lastDiagnosis.Loss;
        diagnosisAdvice.Text = currentFix != null ? currentFix.Explanation : lastDiagnosis.Advice;
        if (diagnosisFix != null && currentFix != null)
            diagnosisFix.Text = "一键修复：" + currentFix.Title + (currentFix.NeedsAdmin ? "（需管理员确认）" : "");
        for (int i = 0; i < diagnosisStates.Length; i++)
        {
            string state = lastDiagnosis.States[i];
            diagnosisStates[i].Text = state; diagnosisDetails[i].Text = lastDiagnosis.Details[i];
            diagnosisStates[i].ForeColor = state == "正常" ? UiColor.Green : state == "未检测" || state == "无法判断" ? UiColor.Muted : SurfaceColor.Amber;
        }
    }

    // The figure on the home page: the school's server, or the gateway when it stays silent.
    private void RunPing()
    {
        ThreadPool.QueueUserWorkItem(delegate
        {
            string text = "无响应";
            try
            {
                var probe = new CampusOnlyProbe();
                CampusProbeResult reply = probe.Ping(CampusTargets.Portal, CancellationToken.None);
                if (!reply.Milliseconds.HasValue) reply = probe.Ping(CampusTargets.Gateway(PortalProbe.Link()) ?? "", CancellationToken.None);
                if (reply.Milliseconds.HasValue) text = reply.Milliseconds + " ms";
            }
            catch { }
            Ui(delegate { pingText.Text = text; });
        });
    }

    private void RunHostTool(string rawHost, bool ping, TextBox output, params FlatAction[] buttons)
    {
        if (output.Tag != null) return;
        string host = (rawHost ?? "").Trim();
        if (ping && !CampusTargets.Allowed(host))
        { output.Text = "只能检测校内地址（10.x、172.16-31.x、192.168.x）和学校认证服务器 " + CampusTargets.PortalName + "。"; return; }
        output.Tag = true;
        foreach (FlatAction button in buttons) button.Enabled = false;
        if (buttons.Length > 0) buttons[ping ? 0 : Math.Min(1, buttons.Length - 1)].Busy = true;
        Action<string> complete = delegate(string result)
        {
            Ui(delegate
            {
                if (output.IsDisposed) return;
                output.Tag = null;
                output.Text = result;
                foreach (FlatAction button in buttons) if (!button.IsDisposed) { button.Busy = false; button.Enabled = true; }
            });
        };
        if (ping)
        {
            output.Text = "正在 Ping " + host + "…";
            ThreadPool.QueueUserWorkItem(delegate
            {
                string result;
                try
                {
                    CampusProbeResult reply = new CampusOnlyProbe().Ping(host, CancellationToken.None);
                    result = reply.Milliseconds.HasValue ? host + " 的延迟是 " + reply.Milliseconds + " ms" : "没有收到回应。对方可能不回应 Ping，不能据此认定断网。";
                }
                catch (Exception ex) { result = "Ping 失败：" + ex.Message; }
                complete(result);
            });
        }
        else
        {
            output.Text = "正在读取本机 DNS 配置…";
            ThreadPool.QueueUserWorkItem(delegate
            {
                string result;
                try { result = CampusTargets.DnsConfiguration(PortalProbe.Link()); }
                catch (Exception ex) { result = "DNS 配置读取失败：" + ex.Message; }
                complete(result);
            });
        }
    }

    private void OpenPortal()
    {
        // Without a known address, a plain page lets the network itself show its login page.
        string address = String.IsNullOrEmpty(SchoolStore.Current.portal) ? "http://www.msftconnecttest.com/redirect" : SchoolStore.Current.portal;
        try { Process.Start(new ProcessStartInfo(address) { UseShellExecute = true }); }
        catch (Exception ex) { ShowNotice("无法打开认证页：" + ex.Message); }
    }

    private void OpenLog()
    {
        try
        {
            if (File.Exists(AppPaths.Log)) Process.Start("notepad.exe", AppPaths.Log);
            else ShowNotice("还没有运行日志。");
        }
        catch (Exception ex) { ShowNotice("无法打开日志：" + ex.Message); }
    }

    private void Ui(Action action)
    {
        if (!IsDisposed && IsHandleCreated)
            try { BeginInvoke((MethodInvoker)delegate { if (!IsDisposed) action(); }); }
            catch (InvalidOperationException) { }
    }

    private Font noticeFont;
    // Short results appear as a toast inside the window and fade on their own;
    // longer explanations open a styled dialog. Neither uses the system beep box.
    private void ShowNotice(string message)
    {
        if (IsDisposed || String.IsNullOrEmpty(message)) return;
        if (noticeFont == null) { noticeFont = new Font(UiFont.Family, 10f); Disposed += delegate { noticeFont.Dispose(); }; }
        bool good = NoticeTone(message) > 0, bad = NoticeTone(message) < 0;
        try
        {
            if (!Visible || WindowState == FormWindowState.Minimized || !IsHandleCreated) throw new InvalidOperationException();
            if (message.Length <= 46 && message.IndexOf('\n') < 0)
            {
                if (good) AntdUI.Message.success(this, message, noticeFont, null);
                else if (bad) AntdUI.Message.warn(this, message, noticeFont, null);
                else AntdUI.Message.info(this, message, noticeFont, null);
                return;
            }
            var dialog = new AntdUI.Modal.Config(this, bad ? "需要注意" : good ? "已完成" : "提示", message,
                bad ? AntdUI.TType.Warn : good ? AntdUI.TType.Success : AntdUI.TType.Info)
            { Font = noticeFont, OkText = "知道了", CancelText = null, MaskClosable = true };
            AntdUI.Modal.open(dialog);
        }
        catch (Exception)
        {
            MessageBox.Show(this, message, AppName, MessageBoxButtons.OK, bad ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
        }
    }

    private static int NoticeTone(string message)
    {
        foreach (string word in new[] { "失败", "无法", "没有成功", "失效", "未执行", "不明确", "太频繁", "请先", "找不到", "不可用", "人工处理", "不一致", "变化" })
            if (message.Contains(word)) return -1;
        foreach (string word in new[] { "成功", "已保存", "已在线", "无需", "网络正常" })
            if (message.Contains(word)) return 1;
        return 0;
    }
}
