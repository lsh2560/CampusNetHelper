using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

// Home page pieces added in v0.15: the coloured status card, the "ask" box that leads
// into NetCare, the school shown in the sidebar, and the light/dark switch.
internal sealed partial class DashboardWindow
{
    private static readonly Color HeroSoft = Color.FromArgb(222, 233, 255);
    private CardPanel homeAsk;
    private AntdUI.Input homeQuestion;
    private FlatAction homeAskStart;
    private FlatAction[] homeAskQuick;
    private Label homeAskMode;
    private SchoolChip schoolChip;
    private IconButton themeButton;
    private static string reopenPage;
    private static Rectangle reopenBounds;
    private static bool reopenMaximized;

    // White text has to stay readable on every one of these.
    internal static Color[] HeroColors(string state)
    {
        switch (state)
        {
            case "online": return new[] { Color.FromArgb(37, 88, 226), Color.FromArgb(12, 112, 146) };
            case "auth-required": case "limited": return new[] { Color.FromArgb(160, 72, 12), Color.FromArgb(146, 50, 32) };
            case "disconnected": return new[] { Color.FromArgb(71, 85, 105), Color.FromArgb(51, 62, 82) };
            case "setup": return new[] { Color.FromArgb(79, 70, 214), Color.FromArgb(37, 88, 226) };
            default: return new[] { Color.FromArgb(46, 84, 190), Color.FromArgb(56, 78, 134) };
        }
    }

    private void BuildAskCard()
    {
        homeAsk = Card(home); homeAsk.Name = "HomeAskCard";
        homeAsk.Controls.Add(new UiIcon { Symbol = UiSymbol.Spark, Bounds = R(20, 16, 34, 34) });
        Label title = Label("网络哪里不对劲？直接问", 12, true, SurfaceColor.Ink, 66, 21, 300, 30); title.Name = "HomeAskTitle";
        homeAskMode = Label("NetCare 自己查数据，说出原因和依据", 9, false, SurfaceColor.Muted, 330, 22, 300, 24); homeAskMode.Name = "HomeAskMode"; homeAskMode.TextAlign = ContentAlignment.MiddleRight;
        homeQuestion = AppUiTheme.Input(""); homeQuestion.Name = "HomeQuestion"; homeQuestion.AccessibleName = "描述遇到的网络问题"; homeQuestion.MaxLength = 200;
        homeQuestion.PlaceholderText = "比如：昨晚十一点打游戏为什么一直卡";
        homeQuestion.KeyDown += delegate(object sender, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) { e.Handled = e.SuppressKeyPress = true; AskFromHome(homeQuestion.Text); } };
        homeAskStart = Button("开始诊断", SurfaceColor.Blue, Color.White, 0, 60, 130, 42); homeAskStart.Name = "HomeAskStart"; homeAskStart.Symbol = UiSymbol.Pulse;
        homeAskStart.Click += delegate { AskFromHome(homeQuestion.Text); };
        homeAsk.Controls.Add(title); homeAsk.Controls.Add(homeAskMode); homeAsk.Controls.Add(homeQuestion); homeAsk.Controls.Add(homeAskStart);
        string[] quick = { "网页打不开", "打游戏一卡一卡的", "网速很慢", "昨晚为什么卡" };
        homeAskQuick = quick.Select((text, i) =>
        {
            FlatAction b = Button(text, SurfaceColor.Card, SurfaceColor.Ink, 24, 112, 140, 34); b.Name = "HomeAskQuick" + i;
            b.Click += delegate { AskFromHome(text); };
            homeAsk.Controls.Add(b); return b;
        }).ToArray();
    }

    private void AskFromHome(string question)
    {
        question = (question ?? "").Trim();
        if (question.Length == 0) { ShowNotice("先说说遇到了什么问题"); homeQuestion.Focus(); return; }
        homeQuestion.Clear();
        ShowPage(NetCarePage);
        if (careRunning) { ShowNotice("上一次诊断还没结束，稍等一下"); return; }
        careInput.Text = question;
        CareSubmit();
    }

    private void ArrangeAskCard(int x, int y, int width)
    {
        homeAsk.SetBounds(x, y, width, S(160));
        Label title = homeAsk.Controls.OfType<Label>().First(l => l.Name == "HomeAskTitle");
        // Not read back from Visible: that is false for everything until the window is shown.
        bool roomy = width >= S(700);
        homeAskMode.Visible = roomy;
        title.Width = Math.Max(1, (roomy ? width - S(24 + 320) : width - S(24)) - title.Left);
        homeAskMode.SetBounds(width - S(24 + 310), S(22), S(310), homeAskMode.Height);
        homeAskStart.SetBounds(width - S(24 + 130), S(60), S(130), S(42));
        homeQuestion.SetBounds(S(20), S(60), Math.Max(S(120), homeAskStart.Left - S(32)), S(42));
        int gap = S(10), chip = Math.Min(S(168), (width - S(44) - gap * (homeAskQuick.Length - 1)) / homeAskQuick.Length);
        for (int i = 0; i < homeAskQuick.Length; i++) homeAskQuick[i].SetBounds(S(20) + i * (chip + gap), S(112), chip, S(34));
    }

    private void RefreshSchoolChip()
    {
        SchoolProfile school = SchoolStore.Current;
        schoolChip.Ready = school.Chosen;
        schoolChip.Title = school.Chosen ? school.DisplayName : "选择学校";
        schoolChip.Detail = !school.Chosen ? "点这里开始设置" : school.IsBuiltInUsc ? "内置配置 · 点击更换" : school.system == SchoolSystems.Custom ? "自己填的接口" : SchoolSystems.Name(school.system);
        schoolChip.AccessibleName = "我的学校：" + schoolChip.Title;
        schoolChip.Invalidate();
    }

    // Everything that shows or depends on the school is rebuilt after it changes.
    private void SchoolChanged()
    {
        RefreshSchoolChip();
        foreach (string page in new[] { SettingsPage, CheckupPage }) if (page != currentPage) InvalidatePage(page);
        if (speedup != null && !speedup.Running && currentPage != ToolsPage) { content.Controls.Remove(speedup); speedup.Dispose(); speedup = null; }
        localPortal = PortalState.Unknown; localObservedAt = DateTime.MinValue; lastProbeMs = lastPingMs = -60000;
        if (startLiveServices) ConnectionMonitor.WakeNow();
    }

    // Controls read their colours when they are built, so the window is opened again.
    private void ChangeTheme(string theme)
    {
        if (stabilityView != null && stabilityView.Running || speedup != null && speedup.Running || careRunning || authenticating || diagnosing)
        { ShowNotice("先等正在进行的任务结束，再切换外观"); return; }
        try { SettingsRecord next = AppSettings.Load(); next.theme = theme; AppSettings.Save(next); }
        catch (Exception ex) { ShowNotice("保存失败：" + ex.Message); return; }
        if (UiTheme.Resolve(theme) == SurfaceColor.Dark) return;
        reopenPage = currentPage;
        reopenMaximized = WindowState == FormWindowState.Maximized; reopenBounds = reopenMaximized ? RestoreBounds : Bounds;
        WindowCurtain.Raise(this);
        Close();
    }

    // Program.Main opens the window again at the same place when only the look changed.
    internal static string TakeReopenPage() { string page = reopenPage; reopenPage = null; return page; }
    internal void RestorePlacement()
    {
        if (reopenBounds.IsEmpty) return;
        StartPosition = FormStartPosition.Manual; Bounds = reopenBounds; reopenBounds = Rectangle.Empty;
        if (reopenMaximized) WindowState = FormWindowState.Maximized;
    }

    private bool ConfirmAction(string title, string message, string yes)
    {
        if (noticeFont == null) { noticeFont = new Font(UiFont.Family, 10f); Disposed += delegate { noticeFont.Dispose(); }; }
        try
        {
            return AntdUI.Modal.open(new AntdUI.Modal.Config(this, title, message, AntdUI.TType.Warn) { Font = noticeFont, OkText = yes, CancelText = "取消", MaskClosable = false }) == DialogResult.OK;
        }
        catch (Exception) { return MessageBox.Show(this, message, title, MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) == DialogResult.OK; }
    }
}
