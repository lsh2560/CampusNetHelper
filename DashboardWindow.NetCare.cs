using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

// The "AI 诊断" page: ask in plain words, watch what is checked, read the reason with its
// evidence, and run one repair after agreeing to it.
internal sealed partial class DashboardWindow
{
    private const int NetCareSteps = 11, NetCareEvidenceLines = 5, NetCareRecent = 4;
    internal NetCareEngine NetCare = new NetCareEngine();
    private CardPanel careAsk, careResult, careSteps, careCloud, careRecent;
    private AntdUI.Input careInput, careKey, careReason;
    private FlatAction careStart, careFix, careSolved, careUnsolved, careWrong, careSaveKey, careSaveReason;
    private FlatAction[] careQuick;
    private Label careMode, careTitle, careAdvice, careActions, careNote, careRepair, careFeedback, careKeyHint, careRecentSummary, careExport;
    private StatePill careSource;
    private Label[] careEvidence, careStepNames, careStepResults, careRecentLines;
    private ModernSwitch careCloudSwitch, careWatchSwitch;
    private bool careRunning, careRepairing;
    private CancellationTokenSource careCancel;
    private readonly AutoResetEvent careAnswered = new AutoResetEvent(false);
    private bool careWaiting;
    private string careAnswer;
    private NetCareRecord careShown;
    private readonly List<NetCareStep> careProgress = new List<NetCareStep>();

    private void BuildNetCarePage()
    {
        pageBody.Text = "用平常说话的方式问。NetCare 自己查数据、说出原因和依据，你同意后再修";
        SettingsRecord s = ReadCareSettings();

        careAsk = ColumnCard(PageTop, 212, "left");
        Heading(careAsk, UiSymbol.Bulb, "哪里不对劲？");
        careMode = Label("", 9, false, SurfaceColor.Muted, 68, 50, 480, 24); careMode.Name = "CareMode"; careAsk.Controls.Add(careMode);
        careInput = AppUiTheme.Input(""); careInput.Name = "CareQuestion"; careInput.AccessibleName = "描述遇到的网络问题"; careInput.MaxLength = 200;
        careInput.PlaceholderText = "比如：昨晚十一点打游戏为什么一直卡";
        careInput.KeyDown += delegate(object sender, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) { e.Handled = e.SuppressKeyPress = true; CareSubmit(); } };
        careStart = Button("开始诊断", SurfaceColor.Blue, Color.White, 24, 88, 130, 42); careStart.Name = "CareStart"; careStart.Symbol = UiSymbol.Pulse;
        careStart.Click += delegate { CareSubmit(); };
        careAsk.Controls.Add(careInput); careAsk.Controls.Add(careStart);
        string[] quick = { "网页打不开", "打游戏一卡一卡的", "昨晚为什么卡" };
        careQuick = quick.Select((text, i) =>
        {
            FlatAction b = Button(text, SurfaceColor.Card, SurfaceColor.Ink, 24, 150, 140, 36); b.Name = "CareQuick" + i;
            b.Click += delegate { if (careRunning) return; careInput.Text = text; CareSubmit(); };
            careAsk.Controls.Add(b); return b;
        }).ToArray();

        careResult = ColumnCard(328, 300, "left");
        Heading(careResult, UiSymbol.Pulse, "诊断结果");
        careSource = new StatePill { Name = "CareSource", Font = new Font("Microsoft YaHei UI", 9.5f), ForeColor = SurfaceColor.Muted, BackColor = SurfaceColor.Card, Bounds = R(300, 22, 180, 28), Visible = false };
        careResult.Controls.Add(careSource);
        careTitle = CareText("CareTitle", 14, true, SurfaceColor.Ink); careAdvice = CareText("CareAdvice", 10, false, SurfaceColor.Ink);
        careActions = CareText("CareActions", 10, false, SurfaceColor.Muted); careNote = CareText("CareNote", 9, false, SurfaceColor.Amber);
        careRepair = CareText("CareRepair", 10, false, SurfaceColor.Green); careFeedback = CareText("CareFeedback", 9, false, SurfaceColor.Muted);
        careEvidence = Enumerable.Range(0, NetCareEvidenceLines).Select(i => CareText("CareEvidence" + i, 10, false, SurfaceColor.Muted)).ToArray();
        careFix = Button("", SurfaceColor.Blue, Color.White, 24, 200, 300, 42); careFix.Name = "CareFix"; careFix.Symbol = UiSymbol.Wrench; careFix.Click += delegate { CareRunFix(); };
        careSolved = CareRate("CareSolved", "解决了", "solved"); careUnsolved = CareRate("CareUnsolved", "没解决", "unsolved"); careWrong = CareRate("CareWrong", "判断不对", "wrong");
        careResult.Controls.Add(careFix);
        careReason = AppUiTheme.Input(""); careReason.Name = "CareReason"; careReason.AccessibleName = "实际原因"; careReason.MaxLength = 200; careReason.PlaceholderText = "实际是什么原因？选填，能帮 NetCare 改进"; careReason.Visible = false;
        careReason.KeyDown += delegate(object sender, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) { e.Handled = e.SuppressKeyPress = true; CareSaveReason(); } };
        careSaveReason = Button("保存", SurfaceColor.Card, SurfaceColor.Blue, 24, 240, 90, 38); careSaveReason.Name = "CareSaveReason"; careSaveReason.Visible = false; careSaveReason.Click += delegate { CareSaveReason(); };
        careResult.Controls.Add(careReason); careResult.Controls.Add(careSaveReason);

        careSteps = ColumnCard(PageTop, 420, "right");
        Heading(careSteps, UiSymbol.List, "NetCare 查了什么");
        careStepNames = new Label[NetCareSteps]; careStepResults = new Label[NetCareSteps];
        for (int i = 0; i < NetCareSteps; i++)
        {
            careStepNames[i] = Label("", 10, false, SurfaceColor.Ink, 24, 66 + i * 34, 220, 28); careStepNames[i].Name = "CareStep" + i;
            careStepResults[i] = Label("", 9, false, SurfaceColor.Muted, 250, 66 + i * 34, 160, 28); careStepResults[i].Name = "CareStepResult" + i; careStepResults[i].TextAlign = ContentAlignment.TopRight;
            careSteps.Controls.Add(careStepNames[i]); careSteps.Controls.Add(careStepResults[i]);
        }

        careCloud = ColumnCard(536, 318, "right");
        Heading(careCloud, UiSymbol.Cloud, "云端 AI 和主动发现");
        AddSettingsSwitch(careCloud, 66, "Care_Watch", "主动发现网络变差", "只用本地规则检查，确认有问题才提醒", s.netcareWatch != false,
            delegate(bool value) { ChangeCareSettings(delegate(SettingsRecord r) { r.netcareWatch = value; }); }, true);
        AddSettingsSwitch(careCloud, 142, "Care_Cloud", "使用云端 AI（DeepSeek）", "会发送你的问题和检测数据，每次约 2–3 分钱", s.netcareCloud,
            delegate(bool value)
            {
                if (value && !NetCareKey.Saved) { ShowNotice("请先在下面填写并保存 DeepSeek 密钥"); RefreshCareSettings(); return; }
                ChangeCareSettings(delegate(SettingsRecord r) { r.netcareCloud = value; });
            }, false);
        careWatchSwitch = careCloud.Controls.OfType<ModernSwitch>().First(t => t.Name == "Care_Watch");
        careCloudSwitch = careCloud.Controls.OfType<ModernSwitch>().First(t => t.Name == "Care_Cloud");
        careKey = AppUiTheme.Input(""); careKey.Name = "CareKey"; careKey.AccessibleName = "DeepSeek 密钥"; careKey.UseSystemPasswordChar = true; careKey.PlaceholderText = "sk-…"; careKey.MaxLength = 200;
        careSaveKey = Button("保存密钥", SurfaceColor.Card, SurfaceColor.Blue, 24, 210, 110, 38); careSaveKey.Name = "CareSaveKey"; careSaveKey.Click += delegate { CareSaveKeyClicked(); };
        careKeyHint = Label("", 9, false, SurfaceColor.Muted, 24, 256, 400, 46); careKeyHint.Name = "CareKeyHint";
        careCloud.Controls.Add(careKey); careCloud.Controls.Add(careSaveKey); careCloud.Controls.Add(careKeyHint);

        careRecent = ColumnCard(870, 236, "right");
        Heading(careRecent, UiSymbol.Clock, "最近的诊断");
        careRecentSummary = Label("", 9, false, SurfaceColor.Muted, 24, 62, 400, 24); careRecentSummary.Name = "CareRecentSummary"; careRecent.Controls.Add(careRecentSummary);
        careExport = new UiLink { Name = "CareExport", Text = "导出试用反馈  ›", Font = new Font(UiFont.Family, 9.5f), Location = UiScale.Pt(0, 21), Size = UiScale.Sz(140, 28), TextAlign = ContentAlignment.MiddleRight, Visible = false };
        careExport.Click += delegate { CareExportFeedback(); };
        careRecent.Controls.Add(careExport);
        careRecentLines = new Label[NetCareRecent];
        for (int i = 0; i < NetCareRecent; i++)
        {
            int index = i;
            careRecentLines[i] = new UiLink { Name = "CareRecent" + i, Font = new Font(UiFont.Family, 9.5f), Location = UiScale.Pt(16, 92 + i * 32), Size = UiScale.Sz(400, 28), TextAlign = ContentAlignment.MiddleLeft, ForeColor = SurfaceColor.Ink, Visible = false };
            careRecentLines[i].Click += delegate { var record = careRecentLines[index].Tag as NetCareRecord; if (record != null && !careRunning) ShowCareRecord(record); };
            careRecent.Controls.Add(careRecentLines[i]);
        }
        Disposed += delegate { if (careCancel != null) careCancel.Cancel(); };
        RefreshCareSettings();
        RenderCareSteps(false);
        ShowCareRecord(null);
    }

    private Label CareText(string name, int size, bool bold, Color color)
    {
        Label label = Label("", size, bold, color, 24, 66, 400, 28);
        label.Name = name; label.AutoEllipsis = false; label.Visible = false;
        careResult.Controls.Add(label);
        return label;
    }

    private FlatAction CareRate(string name, string text, string value)
    {
        FlatAction b = Button(text, SurfaceColor.Card, SurfaceColor.Ink, 24, 200, 100, 34); b.Name = name; b.Visible = false;
        b.Click += delegate
        {
            if (careShown == null) return;
            careShown.feedback = value;
            string id = careShown.id;
            NetCareStore.Update(id, delegate(NetCareRecord r) { r.feedback = value; });
            CareTogether(delegate { ShowCareRecord(careShown); RefreshCareRecent(); });
            if (careReason.Visible) careReason.Focus();
        };
        careResult.Controls.Add(b);
        return b;
    }

    private void ArrangeNetCareSurface()
    {
        int x0, available;
        PageFrame(out x0, out available);
        int gap = S(16);
        bool columns = available >= S(920);
        int right = columns ? Math.Max(S(360), (int)(available * .4)) : available;
        int left = columns ? available - right - gap : available;
        int rightX = columns ? x0 + left + gap : x0;

        careAsk.SetBounds(x0, S(PageTop), left, S(212));
        careMode.Width = Math.Max(1, left - careMode.Left - S(20));
        careStart.SetBounds(left - S(24 + 136), S(88), S(136), S(42));
        careInput.SetBounds(S(24), S(88), Math.Max(S(120), careStart.Left - S(24 + 12)), S(42));
        int chip = (left - S(48) - S(12) * (careQuick.Length - 1)) / careQuick.Length;
        for (int i = 0; i < careQuick.Length; i++) careQuick[i].SetBounds(S(24) + i * (chip + S(12)), S(148), chip, S(38));

        careResult.SetBounds(x0, careAsk.Bottom + gap, left, LayoutCareResult(left));

        int steps = Math.Max(6, Math.Min(NetCareSteps, careProgress.Count));
        careSteps.SetBounds(rightX, columns ? S(PageTop) : careResult.Bottom + gap, right, S(66 + steps * 34 + 14));
        int nameWidth = (int)((right - S(48)) * .52);
        for (int i = 0; i < NetCareSteps; i++)
        {
            // Rows beyond the card stay hidden and inside its bounds.
            int y = S(66 + Math.Min(i, steps - 1) * 34);
            careStepNames[i].SetBounds(S(24), y, i < careProgress.Count ? nameWidth : right - S(48), S(28));
            careStepResults[i].SetBounds(S(24) + nameWidth, y + S(1), right - S(48) - nameWidth, S(28));
        }

        careCloud.SetBounds(rightX, careSteps.Bottom + gap, right, S(318));
        careSaveKey.SetBounds(right - S(24 + 116), S(212), S(116), S(38));
        careKey.SetBounds(S(24), S(212), Math.Max(S(120), careSaveKey.Left - S(24 + 10)), S(38));
        careKeyHint.SetBounds(S(24), S(260), right - S(48), S(48));
        careRecent.SetBounds(columns ? x0 : rightX, columns ? careResult.Bottom + gap : careCloud.Bottom + gap, columns ? left : right, S(92 + Math.Max(1, careRecentLines.Count(l => l.Tag != null)) * 32 + 16));
        careRecentSummary.Width = careRecent.Width - S(48);
        careExport.Left = careRecent.Width - careExport.Width - S(16);
        foreach (Label line in careRecentLines) line.Width = careRecent.Width - S(32);
        otherPage.AutoScrollMinSize = new Size(0, Math.Max(careRecent.Bottom, careCloud.Bottom) + S(24));
    }

    // The result card grows with its text, so nothing in a conclusion is ever cut off.
    private int LayoutCareResult(int width)
    {
        int inner = width - S(48), y = S(66);
        careSource.SetBounds(width - S(24 + 190), S(22), S(190), S(28));
        foreach (Label label in new[] { careTitle, careAdvice }.Concat(careEvidence).Concat(new[] { careActions, careNote }))
        {
            if (label.Text.Length == 0) { label.SetBounds(S(24), S(66), inner, S(24)); continue; }
            int height = TextRenderer.MeasureText(label.Text, label.Font, new Size(inner, Int32.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix).Height + S(4);
            if (label == careEvidence[0] || label == careActions) y += S(6);
            label.SetBounds(S(24), y, inner, height);
            y += height + S(label == careTitle || label == careAdvice ? 6 : 2);
        }
        bool fix = !String.IsNullOrEmpty(careFix.Text);
        if (fix) y += S(10);
        careFix.SetBounds(S(24), fix ? y : S(66), Math.Min(inner, S(340)), S(42));
        if (fix) y += S(42) + S(8);
        if (careRepair.Text.Length > 0) { careRepair.SetBounds(S(24), y, inner, S(28)); y += S(30); } else careRepair.SetBounds(S(24), S(66), inner, S(24));
        bool rate = careFeedback.Text.Length > 0;
        if (rate) y += S(8);
        int top = rate ? y : S(66), button = Math.Min(S(104), (inner - S(150)) / 3);
        careFeedback.SetBounds(S(24), top + S(5), Math.Max(S(60), inner - 3 * (button + S(8))), S(26));
        int x = width - S(24) - 3 * button - 2 * S(8);
        foreach (FlatAction b in new[] { careSolved, careUnsolved, careWrong }) { b.SetBounds(x, top, button, S(34)); x += button + S(8); }
        if (rate) y += S(34);
        bool reason = rate && NeedsReason(careShown);
        careSaveReason.SetBounds(width - S(24 + 90), reason ? y + S(12) : S(66), S(90), S(38));
        careReason.SetBounds(S(24), reason ? y + S(12) : S(66), Math.Max(S(120), inner - S(90 + 10)), S(38));
        if (reason) y += S(12 + 38);
        return Math.Max(S(150), y + S(18));
    }

    private bool careTogether;
    private void RearrangeCare() { if (currentPage == NetCarePage && !careTogether) RearrangeShown(null, null); }
    // Several parts of the page change at the same moment: one new layout, shown once.
    private void CareTogether(Action change)
    {
        if (careTogether || currentPage != NetCarePage) { change(); return; }
        careTogether = true;
        try { RearrangeShown(change, null); } finally { careTogether = false; }
    }

    // ---- Settings ----
    private static SettingsRecord ReadCareSettings() { try { return AppSettings.Load(); } catch { return new SettingsRecord { priorityMode = "Off" }; } }

    private void ChangeCareSettings(Action<SettingsRecord> change)
    {
        try { SettingsRecord next = AppSettings.Load(); change(next); AppSettings.Save(next); }
        catch (Exception ex) { ShowNotice("保存失败：" + ex.Message); }
        RefreshCareSettings();
    }

    private void RefreshCareSettings()
    {
        if (careMode == null || careMode.IsDisposed) return;
        SettingsRecord s = ReadCareSettings();
        bool saved = NetCareKey.Saved, previous = updatingSettings;
        updatingSettings = true;
        try { careWatchSwitch.Value = s.netcareWatch != false; careCloudSwitch.Value = s.netcareCloud && saved; }
        finally { updatingSettings = previous; }
        careMode.Text = s.netcareCloud && saved ? "云端 AI 已开启 · 断网时自动改用本地规则" : "正在使用本地规则，断网也能用 · 数据不离开这台电脑";
        careSaveKey.Text = saved ? "清除密钥" : "保存密钥";
        careKey.Visible = true; careKey.Enabled = !saved;
        careKey.PlaceholderText = saved ? "密钥已加密保存在本机" : "填写 DeepSeek 密钥，sk- 开头";
        careKeyHint.Text = "密钥加密保存在本机，费用从你的 DeepSeek 账户扣。\n不发送账号、密码、Wi-Fi 名称和完整 IP。";
    }

    private void CareSaveKeyClicked()
    {
        try
        {
            if (NetCareKey.Saved)
            {
                NetCareKey.Clear();
                ChangeCareSettings(delegate(SettingsRecord r) { r.netcareCloud = false; });
                ShowNotice("密钥已清除，云端 AI 已关闭");
                return;
            }
            NetCareKey.Save(careKey.Text); careKey.Clear();
            ShowNotice("密钥已保存，打开上面的开关就能用云端 AI");
        }
        catch (Exception ex) { ShowNotice("密钥保存失败：" + ex.Message); }
        RefreshCareSettings();
    }

    // ---- Asking ----
    private void CareSubmit()
    {
        if (careWaiting) { careAnswer = careInput.Text; careWaiting = false; careInput.Clear(); careMode.Text = "收到，继续检查…"; careStart.Text = "停止"; careAnswered.Set(); return; }
        if (careRunning) { if (careCancel != null) careCancel.Cancel(); careStart.Enabled = false; careMode.Text = "正在停止…"; return; }
        string question = careInput.Text.Trim();
        if (question.Length == 0) { ShowNotice("先说说遇到了什么问题"); careInput.Focus(); return; }
        StartCare(question);
    }

    private void StartCare(string question)
    {
        careRunning = true; careProgress.Clear(); careCancel = new CancellationTokenSource();
        CancellationToken token = careCancel.Token;
        bool cloud = ReadCareSettings().netcareCloud;
        string key = cloud ? NetCareKey.Load() : null;
        careStart.Text = "停止"; careStart.Symbol = UiSymbol.Stop;
        foreach (FlatAction b in careQuick) b.Enabled = false;
        careMode.Text = "正在检查，大约需要 " + (key == null ? "15" : "30") + " 秒…";
        CareTogether(delegate { ShowCareRecord(null); careTitle.Text = "正在查，稍等一下"; careTitle.Visible = true; RenderCareSteps(true); });
        CampusStabilityMonitor recording = stabilityView == null ? null : stabilityView.Monitor;
        NetCareEngine engine = NetCare;
        ThreadPool.QueueUserWorkItem(delegate
        {
            NetCareDiagnosis d = null; string problem = null;
            try
            {
                var original = engine.Sources;
                var run = new NetCareEngine { Model = engine.Model, Sources = delegate {
                    NetCareSources sources = original();
                    if (recording != null) sources.Recorded = recording.Log.Snapshot;
                    sources.Ask = AskCareUser;
                    return sources; } };
                d = run.Run(question, key, token, delegate(NetCareStep step) { Ui(delegate { careProgress.Add(step); RenderCareSteps(true); }); });
            }
            catch (OperationCanceledException) { problem = "已停止"; }
            catch (Exception ex) { AppLog.Write("NetCare 诊断失败：" + ex); problem = "诊断没有完成：" + ex.Message; }
            NetCareRecord record = null;
            if (d != null)
            {
                record = NetCareRecord.From(d, question, "user", DateTime.UtcNow);
                NetCareStore.Add(record);
                AppLog.Write("NetCare 诊断完成（" + (d.Source == "cloud" ? "云端 AI" : "本地规则") + "）：" + d.Title);
            }
            Ui(delegate
            {
                careRunning = careWaiting = false; careCancel = null;
                careStart.Text = "开始诊断"; careStart.Symbol = UiSymbol.Pulse; careStart.Enabled = true;
                foreach (FlatAction b in careQuick) b.Enabled = true;
                careInput.PlaceholderText = "比如：昨晚十一点打游戏为什么一直卡";
                CareTogether(delegate { RefreshCareSettings(); RenderCareSteps(false); ShowCareRecord(record); RefreshCareRecent(); });
                if (problem != null) ShowNotice(problem);
            });
        });
    }

    // Called from the worker. The same input box becomes the answer box for up to two minutes.
    private string AskCareUser(string question, CancellationToken token)
    {
        careAnswered.Reset(); careAnswer = null;
        Ui(delegate
        {
            careWaiting = true; careInput.Clear(); careInput.PlaceholderText = "在这里回答，不清楚就直接点「回答」";
            careMode.Text = "NetCare 想问：" + question; careStart.Text = "回答"; careInput.Focus();
        });
        WaitHandle.WaitAny(new[] { careAnswered, token.WaitHandle }, 120000);
        token.ThrowIfCancellationRequested();
        Ui(delegate { if (careWaiting) { careWaiting = false; careStart.Text = "停止"; careMode.Text = "没有收到回答，按现有数据继续…"; } });
        return careAnswer;
    }

    // ---- Showing ----
    internal static string CareStepSummary(NetCareStep step)
    {
        if (!step.Ok) return "没有查到";
        Dictionary<string, object> r = step.Result;
        switch (step.Tool)
        {
            case "get_portal_status": return NetCareData.Text(r, "status");
            case "get_adapter_info": return NetCareData.Flag(r, "vpn_active") ? NetCareData.Text(r, "type") + " · 加速器开着" : NetCareData.Text(r, "type") + " · " + NetCareData.Text(r, "link");
            case "get_wifi_info": return NetCareData.Get(r, "rssi_dbm") == null ? "没有无线信息" : NetCareData.Text(r, "rssi_dbm") + " dBm";
            case "ping_gateway": return NetCareData.Get(r, "median_ms") == null ? "不回应检测" : "通常 " + NetCareData.Text(r, "median_ms") + " ms，最慢 " + NetCareData.Text(r, "max_ms") + " ms";
            case "ping_campus_server": return NetCareData.Get(r, "median_ms") != null ? "通常 " + NetCareData.Text(r, "median_ms") + " ms，最慢 " + NetCareData.Text(r, "max_ms") + " ms" :
                NetCareData.Get(r, "http_median_ms") != null ? "认证页 " + NetCareData.Text(r, "http_median_ms") + " ms" : "没有回应";
            case "get_dns_config": return NetCareData.Text(r, "mode");
            case "get_traffic": return "下载 " + NetCareData.Text(r, "download_mib_s") + " MB/s";
            case "get_history": return !NetCareData.Flag(r, "has_data") ? "那段时间没有记录" : "掉线 " + NetCareData.Text(r, "drop_count") + " 次，变慢 " + NetCareData.Text(r, "slow_period_count") + " 段";
            case "ask_user": return (NetCareData.Text(r, "answer") ?? "").StartsWith("用户没有回答", StringComparison.Ordinal) ? "没有收到回答" : "已回答";
            default: return "";
        }
    }

    private void RenderCareSteps(bool running) { CareTogether(delegate { FillCareSteps(running); }); }
    private void FillCareSteps(bool running)
    {
        if (careStepNames == null || careStepNames[0].IsDisposed) return;
        int before = careSteps.Height;
        // When more was checked than fits, the latest checks are the ones worth seeing.
        int skip = Math.Max(0, careProgress.Count - NetCareSteps);
        for (int i = 0; i < NetCareSteps; i++)
        {
            bool filled = i + skip < careProgress.Count, next = !filled && i + skip == careProgress.Count;
            NetCareStep step = filled ? careProgress[i + skip] : null;
            careStepNames[i].Text = filled ? (step.Ok ? "✓  " : "–  ") + NetCareText.Tool(step.Tool) : next && running ? "…  正在检查" : next && careProgress.Count == 0 ? "开始诊断后，这里显示每一步" : "";
            careStepNames[i].ForeColor = filled ? SurfaceColor.Ink : SurfaceColor.Muted;
            careStepResults[i].Text = filled ? CareStepSummary(step) : "";
            careStepNames[i].Visible = careStepNames[i].Text.Length > 0; careStepResults[i].Visible = filled;
        }
        RearrangeCare();
        if (before != careSteps.Height) careSteps.Invalidate();
    }

    private void ShowCareRecord(NetCareRecord record) { CareTogether(delegate { FillCareRecord(record); }); }
    private void FillCareRecord(NetCareRecord record)
    {
        careShown = record;
        bool any = record != null;
        careTitle.Text = any ? record.title ?? "" : careRunning ? "" : "还没有诊断。说说哪里不对劲，或者点上面的常见问题。";
        careTitle.Font.Dispose(); careTitle.Font = new Font("Microsoft YaHei UI", any ? 14f : 10f, any ? FontStyle.Bold : FontStyle.Regular);
        careTitle.ForeColor = any ? SurfaceColor.Ink : SurfaceColor.Muted;
        careAdvice.Text = any ? record.advice ?? "" : "";
        for (int i = 0; i < careEvidence.Length; i++)
            careEvidence[i].Text = any && record.evidence != null && i < record.evidence.Count ? "·  " + record.evidence[i] : "";
        string[] actions = any && record.actions != null ? record.actions.Select(NetCareCatalog.ActionText).Where(a => a != null).ToArray() : new string[0];
        careActions.Text = actions.Length == 0 ? "" : "建议：" + String.Join("；", actions);
        var notes = new List<string>();
        if (any && !String.IsNullOrEmpty(record.fallback)) notes.Add(record.fallback + "，这次用的是本地规则");
        if (any && record.blocked != null) notes.AddRange(record.blocked);
        careNote.Text = String.Join("\n", notes.ToArray());
        careSource.Visible = any;
        if (any)
        {
            careSource.Text = (record.source == "cloud" ? "云端 AI" : "本地规则") + " · " + NetCareCatalog.ConfidenceText(record.confidence);
            careSource.ForeColor = record.confidence == "low" ? SurfaceColor.Amber : record.source == "cloud" ? SurfaceColor.Blue : SurfaceColor.Green;
        }
        careFix.Text = any ? CareFixTitle(CareFixAction(record)) ?? "" : "";
        careRepair.Text = any ? record.repair ?? "" : "";
        careFeedback.Text = !any ? "" : record.feedback == "solved" ? "谢谢反馈：已解决" : record.feedback == "unsolved" ? "谢谢反馈：没解决" : record.feedback == "wrong" ? "谢谢反馈：判断不对" : "这次有帮助吗？";
        foreach (Label label in new[] { careTitle, careAdvice, careActions, careNote, careRepair, careFeedback }.Concat(careEvidence)) label.Visible = label.Text.Length > 0;
        careFix.Visible = !String.IsNullOrEmpty(careFix.Text);
        careSolved.Visible = careUnsolved.Visible = careWrong.Visible = any;
        careReason.Visible = careSaveReason.Visible = NeedsReason(record);
        careReason.Text = any ? record.reason ?? "" : "";
        RearrangeCare();
    }

    private void RefreshCareRecent() { CareTogether(FillCareRecent); }
    private void FillCareRecent()
    {
        if (careRecentLines == null || careRecentLines[0].IsDisposed) return;
        List<NetCareRecord> list = NetCareStore.Load();
        careRecentSummary.Text = NetCareStore.Summary(list);
        careExport.Visible = list.Count > 0;
        NetCareRecord[] recent = list.OrderByDescending(r => r.utc).Take(NetCareRecent).ToArray();
        for (int i = 0; i < careRecentLines.Length; i++)
        {
            careRecentLines[i].Visible = i < recent.Length; careRecentLines[i].Tag = i < recent.Length ? recent[i] : null;
            if (i < recent.Length) careRecentLines[i].Text = new DateTime(recent[i].utc, DateTimeKind.Utc).ToLocalTime().ToString("MM-dd HH:mm") + "　" + (recent[i].trigger == "auto" ? "主动发现 · " : "") + recent[i].title;
        }
        RearrangeCare();
    }

    private static bool NeedsReason(NetCareRecord record) { return record != null && (record.feedback == "wrong" || record.feedback == "unsolved"); }

    private void CareSaveReason()
    {
        if (!NeedsReason(careShown)) return;
        string text = careReason.Text.Trim();
        careShown.reason = text;
        NetCareStore.Update(careShown.id, delegate(NetCareRecord r) { r.reason = text; });
        ShowNotice(text.Length == 0 ? "已清空" : "已保存，谢谢");
    }

    private void CareExportFeedback()
    {
        List<NetCareRecord> list = NetCareStore.Load();
        if (list.Count == 0) return;
        using (var dialog = new SaveFileDialog { Title = "导出试用反馈（含你的问题和检测数据，不含账号、密码、Wi-Fi 名称和完整 IP）", Filter = "NetCare 反馈 (*.json)|*.json",
            FileName = "NetCare反馈-" + DateTime.Now.ToString("yyyyMMdd") + "-" + Guid.NewGuid().ToString("N").Substring(0, 4) + ".json",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), OverwritePrompt = true })
        {
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            try { File.WriteAllText(dialog.FileName, NetCareStore.Export(list), new System.Text.UTF8Encoding(false)); ShowNotice("已导出 " + list.Count + " 条，把这个文件发给开发者就行"); }
            catch (Exception ex) { ShowNotice("导出失败：" + ex.Message); }
        }
    }

    // A notification opens the page on what the background look found.
    private void SyncNetCarePage()
    {
        RefreshCareSettings(); RefreshCareRecent();
        if (careRunning || careShown != null) return;
        NetCareRecord latest = NetCareStore.Load().OrderByDescending(r => r.utc).FirstOrDefault();
        if (latest != null && latest.trigger == "auto" && DateTime.UtcNow - new DateTime(latest.utc, DateTimeKind.Utc) < TimeSpan.FromHours(6)) ShowCareRecord(latest);
    }

    // ---- Repair: one button, only ever run after a click ----
    private static string CareFixAction(NetCareRecord record)
    {
        return record.actions == null ? null : record.actions.FirstOrDefault(a => CareFixTitle(a) != null);
    }

    internal static string CareFixTitle(string action)
    {
        switch (action)
        {
            case "relogin_once": return "重新登录校园网";
            case "renew_ip": return "重新获取 IP（需管理员确认）";
            case "connect_campus": return "打开 Wi-Fi 设置";
            case "update_password": return "去更新密码";
            case "finish_captcha": case "change_password": return "打开学校认证页";
            case "dns_auto": return "打开网络设置";
            case "disable_vpn": return "打开代理和 VPN 设置";
            case "pause_traffic": return "看看是谁在占网";
            case "contact_network_center": return "导出报修报告";
            case "keep_recording": return "打开游戏模式记录";
            case "recheck_later": return "再诊断一次";
            default: return null;
        }
    }

    private void CareRunFix()
    {
        if (careShown == null || careRunning || careRepairing) return;
        NetCareRecord record = careShown;
        switch (CareFixAction(record))
        {
            case "relogin_once": careRepairing = true; RunLogin(true, careFix, delegate(int code) { careRepairing = false; CareRecheck(record, "重新登录", code == CampusLogin.Success); }); return;
            case "renew_ip": CareRenewIp(record); return;
            case "connect_campus": OpenUrl("ms-settings:network-wifi"); return;
            case "update_password": ShowPage(SettingsPage); return;
            case "finish_captcha": case "change_password": OpenPortal(); return;
            case "dns_auto": OpenUrl("ms-settings:network-status"); return;
            case "disable_vpn": OpenUrl("ms-settings:network-proxy"); return;
            case "pause_traffic":
                try { Process.Start(new ProcessStartInfo("resmon.exe") { UseShellExecute = true }); } catch (Exception ex) { ShowNotice("无法打开资源监视器：" + ex.Message); }
                return;
            case "contact_network_center": ExportRepairReport(); return;
            case "keep_recording": OpenGameMode(true); return;
            case "recheck_later": StartCare(record.question ?? "再检查一次网络"); return;
        }
    }

    private void CareRenewIp(NetCareRecord record)
    {
        careRepairing = true; careFix.Busy = true; careFix.Enabled = false;
        ThreadPool.QueueUserWorkItem(delegate
        {
            string message = ""; int code = -1;
            try
            {
                LinkSnapshot link = PortalProbe.Link();
                if (link == null || !NetworkFixes.ValidAdapterName(link.AdapterName)) message = "网卡名称无法识别，请在 Windows 网络设置里断开后重新连接";
                else code = NetworkFixes.RunElevated(NetworkFixes.RenewIp, link.AdapterName, 120000, out message);
            }
            catch (Exception ex) { message = ex.Message; }
            Ui(delegate
            {
                careRepairing = false;
                if (!careFix.IsDisposed) { careFix.Busy = false; careFix.Enabled = true; }
                if (code == NetworkFixes.Cancelled) { ShowNotice(message); return; }
                if (code != 0 && message.Length > 0) ShowNotice("重新获取 IP 没有成功：" + message);
                CareRecheck(record, "重新获取 IP", code == 0);
            });
        });
    }

    // Doing something is not the same as fixing it: look again and say which it was.
    private void CareRecheck(NetCareRecord record, string done, bool ran)
    {
        ThreadPool.QueueUserWorkItem(delegate
        {
            string outcome;
            if (!ran) outcome = done + "没有成功，问题还在";
            else
            {
                PortalState state = PortalState.Unknown;
                for (int i = 0; i < 3 && state != PortalState.Online; i++) { if (i > 0) Thread.Sleep(3000); try { state = PortalProbe.Check(); } catch { } }
                outcome = state == PortalState.Online ? "已" + done + "，复查：校园网在线了" : "已" + done + "，复查：还没有恢复在线";
            }
            NetCareStore.Update(record.id, delegate(NetCareRecord r) { r.repair = outcome; });
            AppLog.Write("NetCare 修复：" + outcome);
            Ui(delegate { record.repair = outcome; if (careShown == record) ShowCareRecord(record); });
        });
    }
}
