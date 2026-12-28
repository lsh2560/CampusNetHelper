using System;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

// Page bodies. All literal geometry is in logical pixels and goes through S()/R(),
// and every breakpoint compares logical widths, so the arrangement is the same at
// 100 %, 125 %, 150 % or 200 % Windows scaling.
internal sealed partial class DashboardWindow
{
    private const int HomeMaxWidth = 1040;
    private CardPanel gameRecord, gameWifi, gameTips;
    private CampusStabilityView stabilityView;
    private Label gameWifiSignal, gameWifiDetail, gameWifiRoams;
    private CardPanel checkHero, checkResults, checkNetwork, checkQuality, checkAdvice, checkTools;
    private ConnectionRoute diagnosisRoute;
    private FlatAction diagnosisFix;
    private NetworkFix currentFix;
    private string fixAdapter;
    private bool fixing;

    private void ArrangeHomeSurface()
    {
        int available = Math.Max(1, content.Width - SystemInformation.VerticalScrollBarWidth - S(30));
        int width = Math.Min(available, S(HomeMaxWidth));
        int x = S(18) + (available - width) / 2;
        int gap = S(16);
        hero.SetBounds(x, S(12), width, S(236));
        statusIcon.SetBounds(S(24), S(24), S(64), S(64));
        heroMetricFrame.SetBounds(S(24), S(116), width - S(48), S(96));
        foreach (Label value in new[] { pingText, heroDown, wifiValue }) value.Font = heroMetricFrame.Width < S(600) ? metricCompactFont : metricWideFont;
        LayoutHeroText();
        ArrangeAskCard(x, hero.Bottom + gap, width);
        // Recent events and the game shortcut share a row when there is room for both.
        bool pair = width >= S(880);
        int eventsWidth = pair ? (int)((width - gap) * .62) : width, eventsHeight = S(58 + recentLines.Length * RecentLineHeight + 18);
        Label gameTitle = gameCard.Controls.OfType<Label>().First(l => l.Name == "HomeGameTitle"), gameBody = gameCard.Controls.OfType<Label>().First(l => l.Name == "HomeGameBody");
        if (pair)
        {
            eventsCard.SetBounds(x, homeAsk.Bottom + gap, eventsWidth, eventsHeight);
            int gameWidth = width - eventsWidth - gap;
            gameCard.SetBounds(eventsCard.Right + gap, eventsCard.Top, gameWidth, eventsHeight);
            gameTitle.SetBounds(S(78), S(31), gameWidth - S(102), gameTitle.Height);
            gameBody.SetBounds(S(24), S(82), gameWidth - S(48), S(76));
            gameButton.SetBounds(S(24), eventsHeight - S(24 + 42), gameWidth - S(48), S(42));
        }
        else
        {
            gameCard.SetBounds(x, homeAsk.Bottom + gap, width, S(88));
            gameButton.SetBounds(width - S(24 + 160), S(24), S(160), S(40));
            gameTitle.SetBounds(S(78), S(16), Math.Max(1, gameButton.Left - S(94)), gameTitle.Height);
            gameBody.SetBounds(S(79), S(46), Math.Max(1, gameButton.Left - S(95)), S(24));
            eventsCard.SetBounds(x, gameCard.Bottom + gap, width, eventsHeight);
        }
        gameBody.AutoEllipsis = !pair;
        eventsCard.Controls.OfType<Label>().First(l => l.Name == "HomeAllLogs").SetBounds(eventsWidth - S(160), S(18), S(138), S(28));
        foreach (Label line in recentLines) line.Width = eventsWidth - S(44);
        ArrangeQualityCard(x, eventsCard.Bottom + gap, width);
        ArrangeOutageCard(x, qualityCard.Bottom + gap, width);
        home.AutoScrollMinSize = new Size(0, outageCard.Bottom + S(20));
        foreach (CardPanel card in new[] { hero, homeAsk, gameCard, eventsCard, qualityCard, outageCard }) FitCardContents(card);
    }

    private void ArrangeQualityCard(int x, int y, int width)
    {
        qualityCard.SetBounds(x, y, width, S(QualityCardHeight));
        Label scope = qualityCard.Controls.OfType<Label>().First(l => l.Name == "HomeQualityScope");
        scope.SetBounds(width - S(24 + 300), S(20), S(300), scope.Height);
        int inner = width - S(48);
        int column = inner / qualityValues.Length;
        for (int i = 0; i < qualityValues.Length; i++)
        {
            int left = S(24) + i * column;
            qualityValues[i].SetBounds(left, S(58), column - S(12), qualityValues[i].Height);
            Label caption = qualityCard.Controls.OfType<Label>().First(l => l.Name == "HomeQualityCaption" + i);
            caption.SetBounds(left, S(94), column - S(12), caption.Height);
        }
        qualityStrip.SetBounds(S(24), S(132), inner, S(QualityStripHeight));
        qualityHeadline.SetBounds(S(24), S(132 + QualityStripHeight + 36), inner, qualityHeadline.Height);
    }

    private void ArrangeOutageCard(int x, int y, int width)
    {
        outageCard.SetBounds(x, y, width, S(OutageCardHeight));
        Label scope = outageCard.Controls.OfType<Label>().First(l => l.Name == "HomeOutageScope");
        scope.SetBounds(width - S(24 + 220), S(20), S(220), scope.Height);
        int inner = width - S(48);
        // Four figures side by side; on a narrow card they still share the row.
        int column = inner / outageValues.Length;
        for (int i = 0; i < outageValues.Length; i++)
        {
            int left = S(24) + i * column;
            outageValues[i].SetBounds(left, S(58), column - S(12), outageValues[i].Height);
            Label caption = outageCard.Controls.OfType<Label>().First(l => l.Name == "HomeOutageCaption" + i);
            caption.SetBounds(left, S(94), column - S(12), caption.Height);
        }
        outageHeatmap.SetBounds(S(24), S(132), inner, S(OutageHeatmapHeight));
        outageHeadline.SetBounds(S(24), S(132 + OutageHeatmapHeight + 12), inner, S(44));
    }

    // The re-authenticate action only appears when it is useful, so the status
    // text gives way to it instead of being covered.
    private void LayoutHeroText()
    {
        if (hero == null) return;
        int width = hero.Width;
        loginButton.SetBounds(width - S(24 + 136), S(34), S(136), S(42));
        repairButton.SetBounds(loginButton.Left - S(12 + 124), S(34), S(124), S(42));
        int textRight = (repairButton.Visible ? repairButton.Left : loginButton.Left) - S(16);
        statusTitle.SetBounds(S(104), S(24), Math.Max(1, textRight - S(104)), Math.Max(statusTitle.Height, S(42)));
        statusDetail.SetBounds(S(106), S(70), Math.Max(1, textRight - S(106)), Math.Max(statusDetail.Height, S(26)));
    }

    private void BuildGamePage()
    {
        pageBody.Text = "打游戏时开着，卡的时候点一下，帮你判断是无线、校园网还是你自己的下载造成的";
        gameRecord = ColumnCard(PageTop, 640, "left");
        gameRecord.Padding = UiScale.Pad(5);
        stabilityView = new CampusStabilityView(StabilityFactory(), delegate { return speedup != null && speedup.Running; }) { Dock = DockStyle.Fill };
        stabilityView.RunningChanged = UpdateGameCard;
        gameRecord.Controls.Add(stabilityView);

        gameWifi = ColumnCard(PageTop, 236, "right");
        Heading(gameWifi, UiSymbol.Wifi, "Wi-Fi 状态");
        gameWifiSignal = new Label { Name = "GameWifiSignal", Text = "—", Font = UiFont.Numeric(22f), ForeColor = SurfaceColor.Ink, BackColor = Color.Transparent, Location = UiScale.Pt(22, 64), Size = UiScale.Sz(300, 46) };
        gameWifiDetail = Label("正在读取…", 10, false, SurfaceColor.Muted, 24, 114, 300, 54);
        gameWifiDetail.Name = "GameWifiDetail";
        gameWifiRoams = Label("", 9, false, SurfaceColor.Muted, 24, 176, 300, 26);
        gameWifiRoams.Name = "GameWifiRoams";
        gameWifi.Controls.Add(gameWifiSignal); gameWifi.Controls.Add(gameWifiDetail); gameWifi.Controls.Add(gameWifiRoams);

        gameTips = ColumnCard(352, 232, "right");
        Heading(gameTips, UiSymbol.Bulb, "开局前建议");
        string[] tips = {
            "暂停 Steam、网盘等下载和上传",
            "能插网线就插网线；用无线尽量连 5 GHz",
            "卡的时候点“刚才卡了”，打完导出报告",
        };
        for (int i = 0; i < tips.Length; i++)
        {
            Label tip = Label("·  " + tips[i], 10, false, SurfaceColor.Ink, 24, 68 + i * 34, 300, 30);
            tip.Name = "GameTip" + i; gameTips.Controls.Add(tip);
        }
        FlatAction processes = Button("查看占网程序", SurfaceColor.Card, SurfaceColor.Blue, 24, 174, 170, 38);
        processes.Name = "GameProcesses"; processes.ForeColor = SurfaceColor.Blue; processes.Symbol = UiSymbol.External;
        processes.Click += delegate {
            try { Process.Start(new ProcessStartInfo("resmon.exe") { UseShellExecute = true }); }
            catch (Exception ex) { ShowNotice("无法打开资源监视器：" + ex.Message); }
        };
        gameTips.Controls.Add(processes);
        ApplyGameWifi();
    }

    private void ArrangeGameSurface()
    {
        int x0, available;
        PageFrame(out x0, out available);
        int gap = S(16);
        // Side column once the page is wide enough for a readable chart beside it.
        bool columns = available >= S(900);
        int right = columns ? Math.Max(S(320), (int)(available * .34)) : available;
        int left = columns ? available - right - gap : available;
        int rightX = columns ? x0 + left + gap : x0;
        gameRecord.SetBounds(x0, S(PageTop), left, S(640));
        int top = columns ? S(PageTop) : gameRecord.Bottom + gap;
        gameWifi.SetBounds(rightX, top, right, S(220));
        gameTips.SetBounds(rightX, gameWifi.Bottom + gap, right, S(232));
        foreach (CardPanel card in new[] { gameWifi, gameTips }) FitCardContents(card);
        foreach (Label label in new[] { gameWifiSignal, gameWifiDetail, gameWifiRoams }) label.Width = Math.Max(1, right - S(46));
        otherPage.AutoScrollMinSize = new Size(0, Math.Max(gameRecord.Bottom, gameTips.Bottom) + S(24));
    }

    // The home card mirrors whether game mode is recording, so it is never left
    // running unnoticed after switching pages.
    private void UpdateGameCard()
    {
        bool running = stabilityView != null && stabilityView.Running;
        gameButton.Text = running ? "查看记录" : "开启游戏模式";
        gameButton.Symbol = running ? UiSymbol.Chart : UiSymbol.Play;
        Label title = gameCard.Controls.OfType<Label>().First(l => l.Name == "HomeGameTitle");
        Label body = gameCard.Controls.OfType<Label>().First(l => l.Name == "HomeGameBody");
        title.Text = running ? "游戏模式正在记录" : "要打游戏？";
        body.Text = running ? "卡的时候到游戏模式页点“刚才卡了”，打完可以导出报告" : "开启游戏模式，记录卡顿是无线、校园网还是你自己的下载造成的";
    }

    private void ApplyGameWifi()
    {
        if (gameWifiSignal == null || gameWifiSignal.IsDisposed) return;
        if (currentLinkState == LinkState.Ready && !linkWireless)
        {
            gameWifiSignal.Text = "LAN";
            gameWifiDetail.Text = "有线连接：插着网线，不受无线干扰影响。";
            gameWifiRoams.Text = "";
            return;
        }
        if (lastWifi == null)
        {
            gameWifiSignal.Text = "—";
            gameWifiDetail.Text = "没有读到 Wi-Fi 信息。可能没连 Wi-Fi，或系统的无线服务没有运行。";
            gameWifiRoams.Text = "";
            return;
        }
        // The numeric face has no CJK glyphs; the grade goes on the text line below.
        gameWifiSignal.Text = CampusStabilityLog.Signal(lastWifi);
        gameWifiSignal.ForeColor = lastWifi.Weak ? SurfaceColor.Amber : SurfaceColor.Ink;
        gameWifiDetail.Text = "信号" + lastWifi.Grade + " · " + lastWifi.Ssid + (lastWifi.Band == null ? "" : " · " + lastWifi.Band + " · 信道 " + lastWifi.Channel) +
            "\n连接速率 " + lastWifi.RxMbps + " Mbps · 热点 " + CampusStabilityLog.Tail(lastWifi.Bssid);
        gameWifiRoams.Text = wifiRoamCount == 0 ? "打开软件以来没有切换过热点" : "打开软件以来切换了 " + wifiRoamCount + " 次热点";
    }

    private const int CheckRowHeight = 56;

    private void BuildCheckupPage()
    {
        pageBody.Text = "一键检查网络的每个环节；结果可以截图发给网络中心或同学";
        checkHero = ColumnCard(PageTop, 156, "left");
        Heading(checkHero, UiSymbol.Pulse, "网络体检");
        Label intro = Label("依次检查网卡、Wi-Fi、IP、网关、DNS、认证和学校服务器", 10, false, SurfaceColor.Muted, 68, 54, 480, 24);
        intro.Name = "CheckIntro"; checkHero.Controls.Add(intro);
        diagnosisRoute = new ConnectionRoute { Bounds = R(500, 18, 225, 54) }; checkHero.Controls.Add(diagnosisRoute);
        diagnosisRun = Button("开始体检", SurfaceColor.Blue, Color.White, 22, 96, 220, 42);
        diagnosisRun.Name = "DiagnosisStart"; diagnosisRun.Symbol = UiSymbol.Play;
        FlatAction repair = Button("重新认证", SurfaceColor.Card, SurfaceColor.Ink, 256, 96, 160, 42);
        repair.Name = "CheckRepair"; repair.Symbol = UiSymbol.Wrench;
        diagnosisRun.Click += delegate { StartDetailedDiagnosis(diagnosisRun); }; repair.Click += delegate { RunLogin(true, repair); };
        checkHero.Controls.Add(diagnosisRun); checkHero.Controls.Add(repair);

        checkResults = ColumnCard(272, 560, "left");
        Heading(checkResults, UiSymbol.List, "体检结果");
        diagnosisSummary = Label("点“开始体检”后显示每一项的结果", 9, false, SurfaceColor.Muted, 68, 54, 620, 24);
        diagnosisSummary.Name = "DiagnosisSummary"; checkResults.Controls.Add(diagnosisSummary);
        Label export = new UiLink { Name = "DiagnosisExport", Text = "导出报修报告  ›", Font = new Font(UiFont.Family, 9.5f), Location = UiScale.Pt(0, 19), Size = UiScale.Sz(150, 28), TextAlign = ContentAlignment.MiddleRight, ForeColor = SurfaceColor.Blue, AccessibleName = "导出报修报告" };
        export.Click += delegate { ExportRepairReport(); };
        checkResults.Controls.Add(export); export.BringToFront();
        string[] names = { "网络适配器", "Wi-Fi / 有线连接", "IP 地址", "宿舍网关", "本机 DNS 配置", "校园网认证", "学校认证页", "网关稳定性" };
        UiSymbol[] rowIcons = { UiSymbol.Router, UiSymbol.Wifi, UiSymbol.Info, UiSymbol.Router, UiSymbol.Globe, UiSymbol.Shield, UiSymbol.Globe, UiSymbol.Chart };
        diagnosisStates = new Label[names.Length]; diagnosisDetails = new Label[names.Length];
        for (int i = 0; i < names.Length; i++)
        {
            var row = new SurfacePanel { Bounds = R(22, 88 + i * CheckRowHeight, 650, CheckRowHeight - 4), BackColor = SurfaceColor.Card, Fill = SurfaceColor.Pale, Edge = SurfaceColor.Pale, Radius = 8 };
            row.Controls.Add(new UiIcon { Symbol = rowIcons[i], Tint = SurfaceColor.Blue, Bounds = R(10, 9, 34, 34) });
            row.Controls.Add(Label(names[i], 10, true, SurfaceColor.Ink, 56, 4, 260, 25));
            diagnosisDetails[i] = Label("等待检测", 9, false, SurfaceColor.Muted, 56, 28, 450, 22);
            diagnosisStates[i] = Label("待检测", 9, false, SurfaceColor.Muted, 540, 13, 92, 25);
            diagnosisStates[i].TextAlign = ContentAlignment.MiddleRight;
            row.Controls.Add(diagnosisDetails[i]); row.Controls.Add(diagnosisStates[i]); checkResults.Controls.Add(row);
        }

        checkNetwork = ColumnCard(PageTop, 214, "right");
        Heading(checkNetwork, UiSymbol.Laptop, "当前网络");
        var state = new StatePill { Name = "DiagnosisLink", Text = "正在读取", Font = new Font("Microsoft YaHei UI", 9.5f), ForeColor = SurfaceColor.Muted, BackColor = SurfaceColor.Card, Bounds = R(250, 24, 100, 28) };
        checkNetwork.Controls.Add(state);
        string[] rows = { "DiagnosisWifi", "DiagnosisAdapter", "DiagnosisIp", "DiagnosisGateway" };
        for (int i = 0; i < rows.Length; i++)
        {
            Label line = Label("—", 10, false, SurfaceColor.Ink, 24, 66 + i * 34, 300, 28);
            line.Name = rows[i]; checkNetwork.Controls.Add(line);
        }

        checkQuality = ColumnCard(330, 184, "right");
        Heading(checkQuality, UiSymbol.Chart, "延迟与回应");
        diagnosisLatency = new QualityValueLabel { Name = "DiagnosisLatency", Caption = "延迟", Symbol = UiSymbol.Clock, Text = "延迟  等待检测", Font = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Bold), ForeColor = SurfaceColor.Blue, BackColor = SurfaceColor.Card };
        diagnosisLoss = new QualityValueLabel { Name = "DiagnosisLoss", Caption = "未响应", Symbol = UiSymbol.Chart, Text = "未响应  等待检测", Font = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Bold), ForeColor = SurfaceColor.Green, BackColor = SurfaceColor.Card };
        checkQuality.Controls.Add(diagnosisLatency); checkQuality.Controls.Add(diagnosisLoss);

        checkAdvice = ColumnCard(506, 176, "right");
        Heading(checkAdvice, UiSymbol.Bulb, "建议");
        diagnosisAdvice = Label("体检完成后，这里会根据结果给出建议。", 10, false, SurfaceColor.Muted, 24, 64, 370, 50);
        diagnosisAdvice.Name = "DiagnosisAdvice"; checkAdvice.Controls.Add(diagnosisAdvice);
        diagnosisRetry = Button("重新体检", SurfaceColor.Card, SurfaceColor.Ink, 24, 120, 160, 38); diagnosisRetry.Name = "DiagnosisRetry"; diagnosisRetry.Symbol = UiSymbol.Refresh;
        FlatAction portal = Button("打开认证页", SurfaceColor.Card, SurfaceColor.Ink, 196, 120, 160, 38); portal.Name = "CheckPortal"; portal.Symbol = UiSymbol.External;
        diagnosisRetry.Click += delegate { StartDetailedDiagnosis(diagnosisRun); }; portal.Click += delegate { OpenPortal(); };
        checkAdvice.Controls.Add(diagnosisRetry); checkAdvice.Controls.Add(portal);
        diagnosisFix = Button("一键修复", SurfaceColor.Blue, Color.White, 24, 120, 320, 40);
        diagnosisFix.Name = "DiagnosisFix"; diagnosisFix.Symbol = UiSymbol.Wrench; diagnosisFix.Visible = false;
        diagnosisFix.Click += delegate { RunFix(currentFix); };
        checkAdvice.Controls.Add(diagnosisFix);

        checkTools = ColumnCard(692, 256, "right");
        Heading(checkTools, UiSymbol.Tools, "小工具");
        AntdUI.Input host = AppUiTheme.Input(CampusTargets.PortalName);
        host.Name = "ToolsHost"; host.AccessibleName = "检测目标 IP"; host.Bounds = R(24, 66, 200, 38);
        checkTools.Controls.Add(host);
        FlatAction ping = Button("Ping", SurfaceColor.Blue, Color.White, 236, 64, 90, 40);
        FlatAction dns = Button("DNS 配置", SurfaceColor.Card, SurfaceColor.Ink, 334, 64, 116, 40);
        ping.Name = "ToolsPing"; dns.Name = "ToolsDns";
        checkTools.Controls.Add(ping); checkTools.Controls.Add(dns);
        var outputFrame = new SurfacePanel { Name = "ToolsOutputFrame", Bounds = R(24, 118, 400, 72), BackColor = SurfaceColor.Card, Fill = UiColor.Pale, Edge = SurfaceColor.Border, Padding = UiScale.Pad(12, 8, 6, 6) };
        TextBox output = new TextBox { Name = "ToolsOutput", Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, BackColor = UiColor.Pale, BorderStyle = BorderStyle.None,
            Font = new Font("Microsoft YaHei UI", 9.5f), ForeColor = UiColor.Ink, Text = "输入校内 IP 测延迟，或查看本机的 DNS 配置。" };
        outputFrame.Controls.Add(output); checkTools.Controls.Add(outputFrame);
        ping.Click += delegate { RunHostTool(host.Text, true, output, ping, dns); };
        dns.Click += delegate { RunHostTool(host.Text, false, output, ping, dns); };
        FlatAction windows = Button("Windows 网络设置", SurfaceColor.Card, SurfaceColor.Ink, 24, 202, 210, 38);
        windows.Name = "ToolsWindowsSettings"; windows.Symbol = UiSymbol.External;
        windows.Click += delegate { try { Process.Start(new ProcessStartInfo("ms-settings:network-status") { UseShellExecute = true }); } catch (Exception ex) { ShowNotice(ex.Message); } };
        checkTools.Controls.Add(windows);
        checkTools.Resize += delegate
        {
            int w = checkTools.Width;
            dns.SetBounds(w - S(24 + 116), S(64), S(116), S(40)); ping.SetBounds(dns.Left - S(8 + 90), S(64), S(90), S(40));
            host.SetBounds(S(24), S(66), Math.Max(S(100), ping.Left - S(8 + 24)), S(38));
            outputFrame.SetBounds(S(24), S(118), Math.Max(1, w - S(48)), S(72));
        };
    }

    private void ArrangeCheckupSurface()
    {
        int x0, available;
        PageFrame(out x0, out available);
        int gap = S(16);
        bool columns = available >= S(920);
        int right = columns ? Math.Max(S(340), (int)(available * .38)) : available;
        int left = columns ? available - right - gap : available;
        int rightX = columns ? x0 + left + gap : x0;
        checkHero.SetBounds(x0, S(PageTop), left, S(156));
        checkResults.SetBounds(x0, checkHero.Bottom + gap, left, S(88 + diagnosisStates.Length * CheckRowHeight + 12));
        int top = columns ? S(PageTop) : checkResults.Bottom + gap;
        checkNetwork.SetBounds(rightX, top, right, S(214));
        checkQuality.SetBounds(rightX, checkNetwork.Bottom + gap, right, S(184));
        bool fixShown = currentFix != null;
        checkAdvice.SetBounds(rightX, checkQuality.Bottom + gap, right, S(fixShown ? 226 : 176));
        checkTools.SetBounds(rightX, checkAdvice.Bottom + gap, right, S(256));
        foreach (CardPanel card in new[] { checkHero, checkResults, checkNetwork, checkQuality, checkAdvice, checkTools }) FitCardContents(card);
        int action = Math.Min(S(240), (left - S(60)) / 2);
        diagnosisRun.SetBounds(S(22), S(96), action, S(42));
        checkHero.Controls.OfType<FlatAction>().First(b => b != diagnosisRun).SetBounds(S(38) + action, S(96), Math.Min(S(180), action), S(42));
        diagnosisRoute.SetBounds(left - S(250), S(18), S(225), S(54)); bool route = left >= S(760); diagnosisRoute.Visible = route;
        foreach (Label label in checkHero.Controls.OfType<Label>()) label.Width = Math.Max(1, (route ? diagnosisRoute.Left : left - S(24)) - label.Left - S(8));
        foreach (SurfacePanel row in checkResults.Controls.OfType<SurfacePanel>()) row.Width = left - S(44);
        diagnosisSummary.Width = left - S(92);
        checkResults.Controls.OfType<Label>().First(l => l.Name == "DiagnosisExport").SetBounds(left - S(24 + 150), S(19), S(150), S(28));
        for (int i = 0; i < diagnosisStates.Length; i++)
        {
            diagnosisStates[i].SetBounds(left - S(150), S(13), S(92), S(25));
            diagnosisDetails[i].SetBounds(S(56), S(28), Math.Max(1, left - S(216)), S(22));
        }
        var link = checkNetwork.Controls.OfType<Label>().First(l => l.Name == "DiagnosisLink"); link.SetBounds(right - S(120), S(24), S(98), S(28));
        checkNetwork.Controls.OfType<Label>().First(l => l.Text == "当前网络").Width = Math.Max(S(60), right - S(200));
        foreach (Label label in checkNetwork.Controls.OfType<Label>().Where(l => l.Name.StartsWith("Diagnosis") && l.Name != "DiagnosisLink")) label.Width = right - S(48);
        diagnosisLatency.SetBounds(S(20), S(66), right - S(40), S(50)); diagnosisLoss.SetBounds(S(20), S(124), right - S(40), S(50));
        diagnosisAdvice.SetBounds(S(24), S(62), right - S(48), S(52));
        int half = (right - S(60)) / 2;
        int actionRow = fixShown ? 172 : 120;
        diagnosisFix.Visible = fixShown;
        diagnosisFix.SetBounds(S(24), S(120), right - S(48), S(40));
        diagnosisRetry.SetBounds(S(24), S(actionRow), half, S(38));
        checkAdvice.Controls.OfType<FlatAction>().First(b => b.Name == "CheckPortal").SetBounds(diagnosisRetry.Right + S(12), S(actionRow), half, S(38));
        otherPage.AutoScrollMinSize = new Size(0, Math.Max(checkResults.Bottom, checkTools.Bottom) + S(24));
    }
}
