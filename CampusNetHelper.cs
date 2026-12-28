using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;

internal static class AppPaths
{
    public static readonly string Root = AppDomain.CurrentDomain.BaseDirectory;
    // Data and startup names are kept from earlier versions so upgrades keep accounts and settings.
    // Not readonly: tests redirect them by reflection, and the JIT may fold readonly statics into constants.
    public static string Data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CampusEthernetAutoLogin");
    public static string Secret = Path.Combine(Data, "credential.json");
    public static string Log = Path.Combine(Data, "run.log");
    public static string Settings = Path.Combine(Data, "settings.json");
    // Recovery counter of v0.9 and earlier. No longer written: the monitor now shares
    // the login limit in auth-state.json. Kept so isolated tests can still redirect it.
    public static string RecoveryState = Path.Combine(Data, "recovery-state.json");
    public static string MonitorStatus = Path.Combine(Data, "monitor-status.json");
    public static string OutageHistory = Path.Combine(Data, "outage-history.json");
    public static string Startup = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "CampusEthernetAutoLogin.vbs");
    public static readonly string Executable = Path.Combine(Root, "CampusNetHelper.exe");
    public static readonly string IconFile = Path.Combine(Root, "CampusNetHelper.ico");
    public static readonly string IconPreview = Path.Combine(Root, "CampusNetHelper-icon-preview.png");
    // Follows Data, so tests that redirect Data also isolate the login limit.
    public static string AuthState { get { return Path.Combine(Data, "auth-state.json"); } }
    public static string Quality { get { return Path.Combine(Data, "quality"); } }
}

internal sealed class SavedCredential
{
    public string username { get; set; }
    public string password { get; set; }
    // The login address this password was saved for. Missing in files from before v0.14,
    // which only knew one school.
    public string portal { get; set; }
}

internal static class CredentialStore
{
    public static SavedCredential Read()
    {
        if (!File.Exists(AppPaths.Secret)) return null;
        return new JavaScriptSerializer().Deserialize<SavedCredential>(File.ReadAllText(AppPaths.Secret, Encoding.UTF8));
    }

    public static void Save(string username, string password)
    {
        byte[] clear = Encoding.UTF8.GetBytes(password);
        byte[] encrypted;
        try { encrypted = ProtectedData.Protect(clear, null, DataProtectionScope.CurrentUser); }
        finally { Array.Clear(clear, 0, clear.Length); }
        Directory.CreateDirectory(AppPaths.Data);
        var record = new SavedCredential { username = username, password = Convert.ToBase64String(encrypted), portal = SchoolStore.Current.AccountKey };
        AtomicFile.Write(AppPaths.Secret, new JavaScriptSerializer().Serialize(record));
    }

    // A password saved for one school's login page is never sent to another address.
    public static bool BelongsTo(SavedCredential record, SchoolProfile school)
    {
        return record != null && String.Equals(record.portal ?? CampusPortalClient.DefaultOrigin, school.AccountKey ?? CampusPortalClient.DefaultOrigin, StringComparison.OrdinalIgnoreCase);
    }

    public static void SaveKeepingPassword(string username)
    {
        SavedCredential record = Read();
        if (record == null || String.IsNullOrEmpty(record.password))
            throw new InvalidOperationException("首次保存账号时请填写密码。");
        if (!BelongsTo(record, SchoolStore.Current))
            throw new InvalidOperationException("登录页地址换过了，请重新填写这个学校的密码。");
        if (!String.Equals(record.username, username, StringComparison.Ordinal))
            throw new InvalidOperationException("更换账号时请填写该账号的密码，不能沿用原账号密码。");
        record.username = username;
        AtomicFile.Write(AppPaths.Secret, new JavaScriptSerializer().Serialize(record));
    }
}

internal static class Program
{
    [DllImport("user32.dll")]
    private static extern bool SetProcessDPIAware();

    [STAThread]
    private static void Main(string[] args)
    {
        // Initialize DPI awareness before WinForms creates any window or reads screen bounds.
        try { SetProcessDPIAware(); } catch { }
        if (args.Length == 1 && args[0] == "--sync-startup")
        {
            try { StartupManager.Sync(AppSettings.Load()); Environment.ExitCode = 0; }
            catch { Environment.ExitCode = 1; }
            return;
        }
        if (args.Length == 2 && args[0] == "--environment-check")
        {
            try
            {
                EnvironmentCheckReport report = EnvironmentCheck.Run(false);
                File.WriteAllText(args[1], new JavaScriptSerializer().Serialize(report), new UTF8Encoding(false));
                Environment.ExitCode = report.ready ? 0 : 2;
            }
            catch { Environment.ExitCode = 3; }
            return;
        }
        if (args.Length == 1 && args[0] == "--self-check")
        {
            Environment.ExitCode = File.Exists(AppPaths.Secret) ? 0 : 1;
            return;
        }
        if (args.Length >= 1 && args[0] == "--background")
        {
            ConnectionMonitor.Run(args.Length > 1 && args[1] == "--startup");
            return;
        }
        // Started elevated by the checkup page's one-click repair, for that single action.
        if (args.Length >= 1 && args[0] == "--fix")
        {
            Environment.ExitCode = NetworkFixes.RunLocal(args);
            return;
        }
        if (CommandLine.Handles(args))
        {
            Environment.ExitCode = CommandLine.Run(args);
            return;
        }
        string page = CommandLine.PageArgument(args);
        using (var windowLock = new System.Threading.Mutex(false, RuntimeNames.Name("Window")))
        {
            bool first;
            try { first = windowLock.WaitOne(0); }
            catch (System.Threading.AbandonedMutexException) { first = true; }
            // The window is already open: bring it forward (at the requested page).
            if (!first && WindowSignal.Request(page)) return;
            try
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                // A new installation starts where it has to: choosing the school.
                if (page == null && !SchoolStore.Configured) page = DashboardWindow.SchoolPage;
                do
                {
                    string theme = null;
                    try { theme = AppSettings.Load().theme; } catch { }
                    UiTheme.Apply(UiTheme.Resolve(theme));
                    var window = new DashboardWindow();
                    window.RestorePlacement();
                    window.RequestPage(page);
                    Application.Run(window);
                    page = DashboardWindow.TakeReopenPage();
                } while (page != null);
            }
            finally { if (first) windowLock.ReleaseMutex(); }
        }
    }
}
