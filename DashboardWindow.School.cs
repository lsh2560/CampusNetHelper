using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;

// "我的学校": find the login page, confirm the system behind it, fill in the account.
// One student can do this once and hand the result (without any account) to the others.
internal sealed partial class DashboardWindow
{
    private sealed class SchoolField
    {
        internal string Key;
        internal Label Caption;
        internal Control Input;
        internal string[] Systems;
        internal bool Advanced, Wide;
    }

    private CardPanel schoolFind, schoolLogin, schoolAccount, schoolProgress, schoolShare, schoolHelp;
    private AntdUI.Input schoolName, schoolPortal, schoolUser, schoolPassword;
    private ComboBox schoolSystem;
    private FlatAction schoolKeep, schoolDiagnose, schoolDetect, schoolConfirm, schoolSaveOnly, schoolUsc, schoolCopy, schoolPaste, schoolOpenPortal;
    private Label schoolFound, schoolHint, schoolAccountHint;
    private UiLink schoolAdvanced;
    private readonly List<SchoolField> schoolFields = new List<SchoolField>();
    private Label[] schoolSteps;
    private bool schoolShowAdvanced, schoolLoading, schoolDetecting, schoolOffersKeep;
    private int schoolTested;   // 0 not yet, 1 worked, 2 online before the test, -1 failed

    private static readonly string[] SchoolSystemOrder = { SchoolSystems.Srun, SchoolSystems.DrCom, SchoolSystems.Ruijie, SchoolSystems.AccountApi, SchoolSystems.Custom, SchoolSystems.Manual };

    private void BuildSchoolPage()
    {
        pageBody.Text = "填一次就能用，也能分享给同学。配置里没有账号和密码";
        schoolFields.Clear(); schoolTested = 0; schoolShowAdvanced = false;

        schoolFind = ColumnCard(PageTop, 214, "left");
        Heading(schoolFind, UiSymbol.Globe, "1  找到学校的登录页");
        schoolPortal = SchoolInput("SchoolPortal", "学校登录页地址", "登录页地址，例如 http://10.1.1.1；不知道就直接点自动识别");
        schoolDetect = Button("自动识别", SurfaceColor.Blue, Color.White, 24, 66, 130, 42); schoolDetect.Name = "SchoolDetect"; schoolDetect.Symbol = UiSymbol.Spark;
        schoolDetect.Click += delegate { SchoolRunDetection(); };
        schoolPortal.KeyDown += delegate(object sender, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) { e.Handled = e.SuppressKeyPress = true; SchoolRunDetection(); } };
        schoolFound = Label("", 10, false, SurfaceColor.Muted, 24, 120, 500, 46); schoolFound.Name = "SchoolFound";
        schoolUsc = Button("我是南华大学的", SurfaceColor.Card, SurfaceColor.Ink, 24, 164, 150, 36); schoolUsc.Name = "SchoolUsc"; schoolUsc.Symbol = UiSymbol.School;
        schoolUsc.Click += delegate { LoadSchoolForm(SchoolPresets.Usc()); SetSchoolFound("已经填好南华大学的配置，填上账号就可以用。", SurfaceColor.Green); schoolUser.Focus(); };
        schoolOpenPortal = Button("打开登录页", SurfaceColor.Card, SurfaceColor.Ink, 24, 164, 130, 36); schoolOpenPortal.Name = "SchoolOpenPortal"; schoolOpenPortal.Symbol = UiSymbol.External;
        schoolOpenPortal.Click += delegate { OpenPortal(); };
        schoolFind.Controls.AddRange(new Control[] { schoolPortal, schoolDetect, schoolFound, schoolUsc, schoolOpenPortal });

        schoolLogin = ColumnCard(330, 260, "left");
        Heading(schoolLogin, UiSymbol.Shield, "2  确认登录方式");
        schoolName = SchoolInput("SchoolName", "学校名称", "例如 某某大学");
        AddSchoolField("name", "学校名称", schoolName, null, false, false);
        schoolSystem = Choice(130, 100, 260, SchoolSystemOrder.Select(SchoolSystems.Name).ToArray()); schoolSystem.Name = "SchoolSystem"; schoolSystem.AccessibleName = "登录方式";
        AddSchoolField("system", "登录方式", schoolSystem, null, false, false);
        schoolHint = Label("", 9, false, SurfaceColor.Muted, 24, 140, 500, 40); schoolHint.Name = "SchoolHint"; schoolHint.AutoEllipsis = false; schoolLogin.Controls.Add(schoolHint);
        schoolSystem.SelectedIndexChanged += delegate { if (!schoolLoading) SchoolSystemChanged(); };
        string[] withAccount = { SchoolSystems.Srun, SchoolSystems.DrCom, SchoolSystems.Ruijie, SchoolSystems.AccountApi };
        TextField("accountSuffix", "账号后缀", "选运营商用，例如 @cmcc；没有就留空", withAccount);
        TextField("accountPrefix", "账号前缀", "多数学校是 ,0, ；不行再清空试试", SchoolSystems.DrCom);
        ChoiceField("drcomMode", "登录接口", new[] { "自动选择", "801 端口", "80 端口" }, SchoolSystems.DrCom);
        TextField("lineCode", "线路代码", "只有 80 端口用，数字；没有就留空", SchoolSystems.DrCom);
        TextField("acId", "ac_id", "留空会自动读取", SchoolSystems.Srun);
        TextField("service", "服务名", "登录页上要选服务的学校才填", SchoolSystems.Ruijie);
        ChoiceField("loginMethod", "提交方式", new[] { "POST", "GET" }, SchoolSystems.Custom);
        ChoiceField("passwordCoding", "密码格式", new[] { "原样提交", "Base64", "MD5" }, SchoolSystems.Custom);
        TextField("loginUrl", "登录接口", "/login 或 /login?user={username}&pwd={password}", SchoolSystems.Custom).Wide = true;
        TextField("loginBody", "提交内容", "user={username}&pwd={password}&ip={ip}", SchoolSystems.Custom).Wide = true;
        TextField("successText", "登录成功时会出现的文字", "例如 success，可以留空", SchoolSystems.Custom);
        TextField("onlineText", "已登录时状态页会出现的文字", "填了状态接口才要填", SchoolSystems.Custom);
        TextField("statusUrl", "状态接口", "查有没有登录的地址，可以留空", SchoolSystems.Custom).Wide = true;
        foreach (string[] f in new[] { new[] { "networks", "校园网地址段", "例如 10.14.0.0/16，可以留空" }, new[] { "dns", "校内 DNS", "例如 10.1.1.2，可以留空" }, new[] { "domain", "校内域名", "例如 xxx.edu.cn，可以留空" } })
            TextField(f[0], f[1], f[2], null).Advanced = true;
        schoolAdvanced = new UiLink { Name = "SchoolAdvanced", Text = "更多选项  ›", Font = new Font(UiFont.Family, 9.5f), Size = UiScale.Sz(140, 28), TextAlign = ContentAlignment.MiddleLeft };
        schoolAdvanced.Click += delegate { schoolShowAdvanced = !schoolShowAdvanced; schoolAdvanced.Text = schoolShowAdvanced ? "收起更多选项" : "更多选项  ›"; RearrangeSchool(); };
        schoolLogin.Controls.Add(schoolAdvanced);

        schoolAccount = ColumnCard(610, 230, "left");
        Heading(schoolAccount, UiSymbol.User, "3  填写账号，开始使用");
        schoolUser = SchoolInput("SchoolUser", "校园网账号", "校园网账号");
        schoolPassword = SchoolInput("SchoolPassword", "校园网密码", "校园网密码"); schoolPassword.UseSystemPasswordChar = true;
        schoolPassword.KeyDown += delegate(object sender, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) { e.Handled = e.SuppressKeyPress = true; SchoolConfirm(true); } };
        schoolAccountHint = Label("", 9, false, SurfaceColor.Muted, 24, 112, 500, 24); schoolAccountHint.Name = "SchoolAccountHint";
        schoolConfirm = Button("确认并开始使用", SurfaceColor.Blue, Color.White, 24, 150, 200, 44); schoolConfirm.Name = "SchoolConfirm"; schoolConfirm.Symbol = UiSymbol.Check;
        schoolConfirm.Click += delegate { SchoolConfirm(true); };
        schoolSaveOnly = Button("只保存学校", SurfaceColor.Card, SurfaceColor.Ink, 240, 150, 130, 44); schoolSaveOnly.Name = "SchoolSaveOnly"; schoolSaveOnly.Click += delegate { SchoolConfirm(false); };
        schoolAccount.Controls.AddRange(new Control[] { schoolUser, schoolPassword, schoolAccountHint, schoolConfirm, schoolSaveOnly });

        schoolProgress = ColumnCard(PageTop, 244, "right");
        Heading(schoolProgress, UiSymbol.List, "进度");
        schoolSteps = new Label[4];
        for (int i = 0; i < schoolSteps.Length; i++) { schoolSteps[i] = new CheckLine { Name = "SchoolStep" + i, Font = new Font(UiFont.Family, 10f), BackColor = Color.Transparent, Location = UiScale.Pt(24, 66 + i * 40), Size = UiScale.Sz(300, 34) }; schoolProgress.Controls.Add(schoolSteps[i]); }

        schoolKeep = Button("自动保持在线", SurfaceColor.Blue, Color.White, 24, 222, 150, 40); schoolKeep.Name = "SchoolKeepOnline"; schoolKeep.Symbol = UiSymbol.Shield;
        schoolKeep.Click += delegate { SaveKeepOnline(true, null, null, null); if (KeepOnlineEnabled()) ShowNotice("已保存：开机自动登录，掉线自动重连"); RenderSchoolSteps(); RearrangeSchool(); };
        schoolDiagnose = Button("去诊断", SurfaceColor.Card, SurfaceColor.Ink, 186, 222, 130, 40); schoolDiagnose.Name = "SchoolDiagnose"; schoolDiagnose.Symbol = UiSymbol.Spark;
        schoolDiagnose.Click += delegate { ShowPage(NetCarePage); };
        schoolProgress.Controls.Add(schoolKeep); schoolProgress.Controls.Add(schoolDiagnose);

        schoolShare = ColumnCard(360, 200, "right");
        Heading(schoolShare, UiSymbol.Link, "分享给同学");
        Label shareText = Label("你配好以后，同学粘贴就能用。复制的内容里没有你的账号和密码。", 10, false, SurfaceColor.Muted, 24, 64, 300, 50); shareText.Name = "SchoolShareText"; shareText.AutoEllipsis = false;
        schoolCopy = Button("复制配置", SurfaceColor.Card, SurfaceColor.Ink, 24, 130, 140, 40); schoolCopy.Name = "SchoolCopy"; schoolCopy.Symbol = UiSymbol.Copy; schoolCopy.Click += delegate { SchoolCopyCode(); };
        schoolPaste = Button("粘贴配置", SurfaceColor.Card, SurfaceColor.Ink, 176, 130, 140, 40); schoolPaste.Name = "SchoolPaste"; schoolPaste.Symbol = UiSymbol.Down; schoolPaste.Click += delegate { string text = ""; try { text = Clipboard.GetText(); } catch { } SchoolPasteCode(text); };
        schoolShare.Controls.Add(shareText); schoolShare.Controls.Add(schoolCopy); schoolShare.Controls.Add(schoolPaste);

        schoolHelp = ColumnCard(580, 230, "right");
        Heading(schoolHelp, UiSymbol.Info, "填不出来怎么办");
        string[] help = {
            "先断开再连一次校园网，浏览器弹出登录页时，把地址栏里的地址复制过来",
            "认不出系统，就选「只诊断，不自动登录」，查网络问题不受影响",
            "自动识别会访问微软的联网检测地址，只看有没有跳转，不发送账号",
        };
        for (int i = 0; i < help.Length; i++) { Label line = Label("·  " + help[i], 9, false, SurfaceColor.Muted, 24, 64 + i * 48, 300, 44); line.Name = "SchoolHelp" + i; line.AutoEllipsis = false; schoolHelp.Controls.Add(line); }

        LoadSchoolForm(SchoolStore.Configured ? SchoolStore.Current : new SchoolProfile { system = SchoolSystems.Srun });
        SetSchoolFound(SchoolStore.Configured ? "正在使用：" + SchoolStore.Current.DisplayName + "。换学校就重新识别，或粘贴同学的配置。" : "连上校园网 Wi-Fi 或网线，先不要登录，点「自动识别」。", SurfaceColor.Muted);
    }

    private static AntdUI.Input SchoolInput(string name, string accessible, string placeholder)
    {
        AntdUI.Input input = AppUiTheme.Input(""); input.Name = name; input.AccessibleName = accessible; input.PlaceholderText = placeholder; input.MaxLength = 500;
        return input;
    }

    private SchoolField AddSchoolField(string key, string caption, Control input, string[] systems, bool advanced, bool wide)
    {
        var field = new SchoolField { Key = key, Input = input, Systems = systems, Advanced = advanced, Wide = wide, Caption = Label(caption, 9, false, SurfaceColor.Muted, 24, 66, 200, 22) };
        field.Caption.Name = "SchoolCaption_" + key;
        schoolLogin.Controls.Add(field.Caption); schoolLogin.Controls.Add(input); schoolFields.Add(field);
        return field;
    }
    private SchoolField TextField(string key, string caption, string placeholder, params string[] systems)
    {
        AntdUI.Input input = SchoolInput("SchoolField_" + key, caption, placeholder); input.Font = new Font(UiFont.Family, 10f);
        return AddSchoolField(key, caption, input, systems, false, false);
    }
    private SchoolField ChoiceField(string key, string caption, string[] options, params string[] systems)
    {
        ComboBox box = Choice(24, 80, 200, options); box.Name = "SchoolField_" + key; box.AccessibleName = caption; box.SelectedIndex = 0;
        return AddSchoolField(key, caption, box, systems, false, false);
    }

    private string SelectedSystem { get { return schoolSystem.SelectedIndex < 0 ? "" : SchoolSystemOrder[schoolSystem.SelectedIndex]; } }

    private string SchoolText(string key)
    {
        SchoolField field = schoolFields.First(f => f.Key == key);
        var box = field.Input as ComboBox;
        if (box == null) return field.Input.Text.Trim();
        if (key == "drcomMode") return new[] { "auto", "eportal", "web" }[Math.Max(0, box.SelectedIndex)];
        if (key == "passwordCoding") return new[] { "plain", "base64", "md5" }[Math.Max(0, box.SelectedIndex)];
        return Convert.ToString(box.SelectedItem);
    }

    private void SetSchoolText(string key, string value)
    {
        SchoolField field = schoolFields.First(f => f.Key == key);
        var box = field.Input as ComboBox;
        if (box == null) { field.Input.Text = value ?? ""; return; }
        string[] values = key == "drcomMode" ? new[] { "auto", "eportal", "web" } : key == "passwordCoding" ? new[] { "plain", "base64", "md5" } : new[] { "POST", "GET" };
        box.SelectedIndex = Math.Max(0, Array.IndexOf(values, value));
    }

    private void LoadSchoolForm(SchoolProfile p)
    {
        schoolLoading = true;
        try
        {
            schoolPortal.Text = p.portal ?? "";
            schoolName.Text = p.name ?? "";
            schoolSystem.SelectedIndex = Math.Max(0, Array.IndexOf(SchoolSystemOrder, p.system));
            SetSchoolText("accountSuffix", p.accountSuffix);
            SetSchoolText("accountPrefix", p.system == SchoolSystems.DrCom ? p.accountPrefix ?? DrComPortal.DefaultPrefix : DrComPortal.DefaultPrefix);
            SetSchoolText("drcomMode", p.drcomMode); SetSchoolText("lineCode", p.lineCode); SetSchoolText("acId", p.acId); SetSchoolText("service", p.service);
            SetSchoolText("loginMethod", p.loginMethod); SetSchoolText("passwordCoding", p.passwordCoding); SetSchoolText("loginUrl", p.loginUrl); SetSchoolText("loginBody", p.loginBody);
            SetSchoolText("successText", p.successText); SetSchoolText("onlineText", p.onlineText); SetSchoolText("statusUrl", p.statusUrl);
            SetSchoolText("networks", p.networks); SetSchoolText("dns", p.dns); SetSchoolText("domain", p.domain);
            SavedCredential saved = null;
            try { saved = CredentialStore.Read(); } catch { }
            bool usable = saved != null && !String.IsNullOrEmpty(saved.username) && p.Chosen && p.CanLogin && CredentialStore.BelongsTo(saved, p);
            schoolUser.Text = usable ? saved.username : "";
            schoolPassword.Clear();
        }
        finally { schoolLoading = false; }
        schoolTested = 0;
        SchoolSystemChanged();
    }

    private SchoolProfile ReadSchoolForm()
    {
        string system = SelectedSystem;
        var p = new SchoolProfile { name = schoolName.Text.Trim(), system = system, portal = SchoolProfile.NormalizePortal(schoolPortal.Text) ?? schoolPortal.Text.Trim() };
        Func<string, string> value = key =>
        {
            SchoolField field = schoolFields.First(f => f.Key == key);
            if (field.Systems != null && Array.IndexOf(field.Systems, system) < 0) return null;
            string text = SchoolText(key);
            return text.Length == 0 && key != "accountPrefix" ? null : text;
        };
        p.accountSuffix = value("accountSuffix"); p.accountPrefix = value("accountPrefix"); p.drcomMode = value("drcomMode"); p.lineCode = value("lineCode"); p.acId = value("acId"); p.service = value("service");
        p.loginMethod = value("loginMethod"); p.passwordCoding = value("passwordCoding"); p.loginUrl = value("loginUrl"); p.loginBody = value("loginBody"); p.successText = value("successText"); p.onlineText = value("onlineText"); p.statusUrl = value("statusUrl");
        p.networks = value("networks"); p.dns = value("dns"); p.domain = value("domain");
        return p;
    }

    private void SetSchoolFound(string text, Color color) { schoolFound.Text = text; schoolFound.ForeColor = color; }

    private void SchoolSystemChanged()
    {
        if (currentPage == SchoolPage && !building) RearrangeShown(RenderSchoolSystem, null); else RenderSchoolSystem();
    }

    private void RenderSchoolSystem()
    {
        string system = SelectedSystem;
        schoolHint.Text = SchoolSystems.Hint(system);
        bool manual = system == SchoolSystems.Manual;
        schoolUser.Enabled = schoolPassword.Enabled = !manual;
        schoolConfirm.Text = manual ? "确认并开始诊断" : "确认并开始使用";
        schoolSaveOnly.Visible = !manual;
        SchoolProfile current = SchoolStore.Current;
        bool kept = false;
        try { kept = CredentialStore.BelongsTo(CredentialStore.Read(), ReadSchoolForm()) && schoolUser.Text.Length > 0; } catch { }
        schoolAccountHint.Text = manual ? "这种方式不需要账号。掉线时稳连会提醒你去登录页。" : kept ? "密码已加密保存在本机，留空表示不修改。" : "密码加密保存在本机，只会发到上面这个登录页。";
        RenderSchoolSteps();
    }

    private void RenderSchoolSteps()
    {
        SchoolProfile now = SchoolStore.Current;
        bool saved = now.Chosen, manual = now.system == SchoolSystems.Manual, account = false;
        try { account = saved && now.CanLogin && CredentialStore.BelongsTo(CredentialStore.Read(), now); } catch { }
        var lines = new[] {
            new object[] { saved && (now.PortalUri != null || manual) ? 1 : 0, saved && now.PortalUri != null ? "登录页  " + now.PortalUri.Authority : manual ? "登录页  不需要" : "登录页  还没有填写" },
            new object[] { saved ? 1 : 0, saved ? "登录方式  " + SchoolSystems.Name(now.system) : "登录方式  还没有确认" },
            new object[] { manual || account ? 1 : 0, manual ? "账号  不需要" : account ? "账号  已加密保存" : "账号  还没有保存" },
            new object[] { manual || schoolTested == 1 ? 1 : schoolTested == -1 ? -1 : 0, manual ? "掉线时提醒你去登录" : schoolTested == 1 ? "登录测试  成功" : schoolTested == -1 ? "登录测试  没有成功" : schoolTested == 2 ? "登录测试  现在已经在线，下次掉线时会用" : "登录测试  还没有做" },
        };
        for (int i = 0; i < lines.Length; i++) { ((CheckLine)schoolSteps[i]).State = (int)lines[i][0]; schoolSteps[i].Text = (string)lines[i][1]; schoolSteps[i].Invalidate(); }
        // Once the school works, the next useful steps are right here.
        schoolDiagnose.Visible = saved;
        schoolKeep.Visible = schoolOffersKeep = (manual || account) && !KeepOnlineEnabled();
    }

    private void SchoolRunDetection()
    {
        if (schoolDetecting) return;
        schoolDetecting = true; schoolDetect.Busy = true; schoolDetect.Enabled = false;
        SetSchoolFound("正在找登录页，大约需要 10 秒…", SurfaceColor.Muted);
        string typed = schoolPortal.Text, name = schoolName.Text.Trim();
        ThreadPool.QueueUserWorkItem(delegate
        {
            SchoolDetection found = null; string problem = null;
            try { found = SchoolDetector.Run(typed, SchoolNetwork.LocalAddress(new SchoolProfile { portal = SchoolProfile.NormalizePortal(typed) }), 6000); }
            catch (Exception ex) { problem = "识别没有完成：" + ex.Message; }
            Ui(delegate
            {
                schoolDetecting = false;
                if (schoolDetect.IsDisposed) return;
                schoolDetect.Busy = false; schoolDetect.Enabled = true;
                if (found == null) { SetSchoolFound(problem, SurfaceColor.Amber); return; }
                AppLog.Write("自动识别学校：" + found.Message);
                if (found.Profile != null)
                {
                    if (String.IsNullOrEmpty(found.Profile.name)) found.Profile.name = name;
                    LoadSchoolForm(found.Profile);
                }
                bool sure = found.Profile != null && found.Profile.system != SchoolSystems.Manual;
                SetSchoolFound(found.Message, sure ? SurfaceColor.Green : SurfaceColor.Amber);
                if (sure) { if (schoolName.Text.Length == 0) schoolName.Focus(); else schoolUser.Focus(); }
            });
        });
    }

    private void SchoolConfirm(bool start)
    {
        if (authenticating) { ShowNotice("认证正在进行，请等一下。"); return; }
        SchoolProfile profile = ReadSchoolForm();
        string problem = profile.Problem();
        if (problem != null) { ShowNotice(problem); return; }
        string user = schoolUser.Text.Trim();
        SavedCredential saved = null;
        try { saved = CredentialStore.Read(); } catch { }
        bool keeps = saved != null && saved.username == user && CredentialStore.BelongsTo(saved, profile);
        if (start && profile.CanLogin && user.Length == 0) { ShowNotice("请填写校园网账号。"); schoolUser.Focus(); return; }
        if (start && profile.CanLogin && schoolPassword.Text.Length == 0 && !keeps) { ShowNotice("请填写这个学校的校园网密码。"); schoolPassword.Focus(); return; }
        string caution = profile.Caution();
        if (caution != null && !ConfirmAction("确认登录页地址", caution, "是我们学校的")) return;

        string previous = null;
        try
        {
            previous = File.Exists(SchoolStore.FilePath) ? File.ReadAllText(SchoolStore.FilePath, Encoding.UTF8) : null;
            SchoolStore.Save(profile);
            if (profile.CanLogin && user.Length > 0 && schoolPassword.Text.Length > 0) CredentialStore.Save(user, schoolPassword.Text);
            schoolPassword.Clear();
        }
        catch (Exception ex)
        {
            try { if (previous == null) File.Delete(SchoolStore.FilePath); else AtomicFile.Write(SchoolStore.FilePath, previous); } catch { }
            ShowNotice("保存失败：" + ex.Message); return;
        }
        AppLog.Write("学校配置已保存：" + profile.DisplayName + "（" + SchoolSystems.Name(profile.system) + "）");
        SetSchoolFound("正在使用：" + profile.DisplayName + "。", SurfaceColor.Muted);
        schoolTested = 0;
        SchoolChanged(); SchoolSystemChanged();
        if (!start) { ShowNotice("学校已保存"); return; }
        if (!profile.CanLogin) { ShowNotice("已保存，现在可以用 AI 诊断了"); ProbeInBackground(false); return; }
        RunLogin(false, schoolConfirm, delegate(int code)
        {
            schoolTested = code == CampusLogin.Success ? CampusLogin.LastSubmitted ? 1 : 2 : code < 0 ? 0 : -1;
            if (currentPage == SchoolPage && !schoolConfirm.IsDisposed) { RenderSchoolSteps(); RearrangeSchool(); }
        });
    }

    private void SchoolCopyCode()
    {
        SchoolProfile profile = ReadSchoolForm();
        string problem = profile.Problem();
        if (problem != null) { ShowNotice(problem); return; }
        try { Clipboard.SetText(profile.DisplayName + "校园网配置，复制整段后在稳连「我的学校」里点「粘贴配置」：\r\n" + profile.ShareCode()); ShowNotice("已复制，发给同学就行"); }
        catch (Exception ex) { ShowNotice("复制失败：" + ex.Message); }
    }

    internal void SchoolPasteCode(string text)
    {
        SchoolProfile profile;
        try { profile = SchoolProfile.FromShareCode(text); }
        catch (Exception ex) { ShowNotice(ex.Message); return; }
        LoadSchoolForm(profile);
        SetSchoolFound("已填入「" + profile.DisplayName + "」的配置，登录页是 " + (profile.PortalUri == null ? "（没有填写）" : profile.PortalUri.Authority) + "。核对后填上你的账号。", SurfaceColor.Green);
        schoolUser.Focus();
    }

    private void RearrangeSchool() { if (currentPage == SchoolPage && !building) RearrangeShown(null, null); }

    private void ArrangeSchoolSurface()
    {
        int x0, available;
        PageFrame(out x0, out available);
        int gap = S(16);
        bool columns = available >= S(900);
        int right = columns ? Math.Max(S(320), (int)(available * .34)) : available, left = columns ? available - right - gap : available;
        int rightX = columns ? x0 + left + gap : x0;

        schoolFind.SetBounds(x0, S(PageTop), left, S(214));
        schoolDetect.SetBounds(left - S(24 + 132), S(68), S(132), S(42));
        schoolPortal.SetBounds(S(24), S(68), Math.Max(S(120), schoolDetect.Left - S(36)), S(42));
        schoolFound.SetBounds(S(24), S(118), left - S(48), S(44));
        schoolUsc.SetBounds(S(24), S(164), S(164), S(36)); schoolOpenPortal.SetBounds(S(200), S(164), S(140), S(36));

        schoolLogin.SetBounds(x0, schoolFind.Bottom + gap, left, S(200));
        schoolLogin.Height = LayoutSchoolFields(left);

        schoolAccount.SetBounds(x0, schoolLogin.Bottom + gap, left, S(206));
        int half = (left - S(48) - S(12)) / 2;
        schoolUser.SetBounds(S(24), S(68), half, S(42)); schoolPassword.SetBounds(S(36) + half, S(68), half, S(42));
        schoolAccountHint.SetBounds(S(24), S(116), left - S(48), S(24));
        schoolConfirm.SetBounds(S(24), S(148), S(200), S(42)); schoolSaveOnly.SetBounds(S(236), S(148), S(130), S(42));

        bool ready = SchoolStore.Configured;
        schoolProgress.SetBounds(rightX, columns ? S(PageTop) : schoolAccount.Bottom + gap, right, S(66 + 4 * 38 + (ready ? 72 : 14)));
        int next = (right - S(60)) / 2;
        schoolKeep.SetBounds(S(24), S(224), next, S(42));
        schoolDiagnose.SetBounds(schoolOffersKeep ? S(36) + next : S(24), S(224), next, S(42));
        for (int i = 0; i < schoolSteps.Length; i++) schoolSteps[i].SetBounds(S(24), S(64 + i * 38), right - S(48), S(34));
        schoolShare.SetBounds(rightX, schoolProgress.Bottom + gap, right, S(184));
        schoolShare.Controls.OfType<Label>().First(l => l.Name == "SchoolShareText").SetBounds(S(24), S(62), right - S(48), S(52));
        int action = Math.Min(S(170), (right - S(60)) / 2);
        schoolCopy.SetBounds(S(24), S(124), action, S(40)); schoolPaste.SetBounds(S(36) + action, S(124), action, S(40));
        int y = S(62);
        foreach (Label line in schoolHelp.Controls.OfType<Label>().Where(l => l.Name.StartsWith("SchoolHelp")).OrderBy(l => l.Name))
        {
            int height = TextRenderer.MeasureText(line.Text, line.Font, new Size(right - S(48), Int32.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl).Height + S(4);
            line.SetBounds(S(24), y, right - S(48), height); y += height + S(6);
        }
        schoolHelp.SetBounds(rightX, schoolShare.Bottom + gap, right, y + S(14));
        otherPage.AutoScrollMinSize = new Size(0, Math.Max(schoolAccount.Bottom, schoolHelp.Bottom) + S(24));
    }

    private int LayoutSchoolFields(int width)
    {
        string system = SelectedSystem;
        int inner = width - S(48), gap = S(12), half = (inner - gap) / 2, y = S(62);
        bool second = false;
        schoolHint.Visible = true;
        for (int pass = 0; pass < 2; pass++)
        {
            foreach (SchoolField f in schoolFields.Where(f => f.Advanced == (pass == 1)))
            {
                bool show = (f.Systems == null || Array.IndexOf(f.Systems, system) >= 0) && (!f.Advanced || schoolShowAdvanced);
                f.Caption.Visible = f.Input.Visible = show;
                if (!show) { f.Caption.SetBounds(S(24), S(62), half, S(22)); f.Input.SetBounds(S(24), S(62), half, S(36)); continue; }
                if (f.Wide && second) { y += S(68); second = false; }
                int x = second ? S(24) + half + gap : S(24), w = f.Wide ? inner : half;
                f.Caption.SetBounds(x, y, w, Math.Max(S(22), f.Caption.Height));
                f.Input.SetBounds(x, y + S(24), w, S(38));
                if (f.Wide || second) { y += S(68); second = false; } else second = true;
                if (f.Key == "system")
                {
                    int height = TextRenderer.MeasureText(schoolHint.Text, schoolHint.Font, new Size(inner, Int32.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl).Height + S(4);
                    schoolHint.SetBounds(S(24), y, inner, height); y += height + S(8);
                }
            }
            if (second) { y += S(68); second = false; }
            if (pass == 0) { schoolAdvanced.SetBounds(S(16), y - S(2), S(140), S(28)); y += S(32); }
        }
        return y + S(8);
    }
}

// One line of the setup progress: done, failed or still open.
internal sealed class CheckLine : Label
{
    internal int State;
    internal CheckLine() { SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        Color tone = State > 0 ? SurfaceColor.Green : State < 0 ? SurfaceColor.Amber : SurfaceColor.ControlHover;
        int size = UiScale.Px(20), top = (Height - size) / 2;
        if (State != 0) using (var brush = new SolidBrush(Color.FromArgb(34, tone))) g.FillEllipse(brush, 0, top, size, size);
        using (var pen = new Pen(tone, UiScale.Stroke(1.5F))) if (State == 0) g.DrawEllipse(pen, 1, top + 1, size - 2, size - 2);
        float icon = UiScale.Px(12F);
        if (State != 0) UiSymbols.Draw(g, State > 0 ? UiSymbol.Check : UiSymbol.Info, new RectangleF((size - icon) / 2F, top + (size - icon) / 2F, icon, icon), tone);
        int left = size + UiScale.Px(12);
        TextRenderer.DrawText(g, Text, Font, new Rectangle(left, 0, Math.Max(1, Width - left), Height), State == 0 ? SurfaceColor.Muted : SurfaceColor.Ink,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
    }
}
