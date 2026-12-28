using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

// Command-line actions for scripts and shortcuts. The program is a window app, so
// output goes to a pipe when redirected (`CampusNetHelper.exe --status | Out-String`)
// or to the console it was started from.
internal static class CommandLine
{
    [DllImport("kernel32.dll")] private static extern bool AttachConsole(int processId);

    internal static bool Handles(string[] args)
    {
        if (args.Length > 0 && args[0].ToLowerInvariant() == "--diagnose") return true;
        if (args.Length == 1 && args[0].ToLowerInvariant() == "--mcp") return true;
        if (args.Length != 1) return false;
        string a = args[0].ToLowerInvariant();
        return a == "--status" || a == "--login" || a == "--check-now" || a == "--help" || a == "-h" || a == "/?";
    }

    internal static int Run(string[] args)
    {
        // The pipe belongs to the MCP client; nothing else may be written to it.
        if (args[0].ToLowerInvariant() == "--mcp") return NetCareMcp.Run();
        // Attach even when piped: the parent console's code page is the one the
        // caller (cmd or PowerShell) decodes our output with.
        AttachConsole(-1);
        switch (args[0].ToLowerInvariant())
        {
            case "--status": return Status();
            case "--login": return Login();
            case "--check-now": return CheckNow();
            case "--diagnose": return Diagnose(String.Join(" ", args, 1, args.Length - 1));
            default: Console.WriteLine(Help); return 0;
        }
    }

    internal const string Help =
        "稳连 · 校园网助手 命令行\r\n" +
        "  --status     检查校园网认证状态。退出码：0 在线，10 需要登录，20 无法判断\r\n" +
        "  --login      需要时登录一次（遵守 10 分钟 3 次的限制）。退出码：0 成功，1 失败，2 需要人工处理，3 已有登录在进行，4 达到频率限制\r\n" +
        "  --check-now  让后台「自动保持在线」立即复查一次。退出码：0 已通知，1 后台没有运行\r\n" +
        "  --diagnose [问题]  用 NetCare 诊断一次，只检测、不修改。退出码：0 没有发现问题，1 发现问题\r\n" +
        "  --mcp        作为 MCP 服务运行，供 Claude Code 等 AI 工具调用只读检测\r\n" +
        "  --page <首页|诊断|游戏|体检|设置|学校|工具>  打开主界面并跳到指定页面\r\n" +
        "在 PowerShell 中请这样运行以看到输出：CampusNetHelper.exe --status | Out-String";

    internal static string StatusText(int code)
    {
        return code == CampusPortalClient.StatusOnline ? "在线" : code == CampusPortalClient.StatusLoginRequired ? "需要登录" : "无法判断";
    }

    internal static string LoginText(int code)
    {
        switch (code)
        {
            case CampusLogin.Success: return "已登录";
            case CampusLogin.NeedsPerson: return "需要人工处理：请在稳连里重新保存账号，或到学校认证页查看提示";
            case CampusLogin.Busy: return "已有登录任务在进行，本次跳过";
            case CampusLogin.RateLimited: return "10 分钟内已尝试 3 次，请稍后再试";
            default: return "登录没有成功，详情见运行日志";
        }
    }

    private static int Status()
    {
        string reason;
        int code = SchoolPortal.Probe(out reason);
        Console.WriteLine("学校：" + SchoolStore.Current.DisplayName + "（" + SchoolSystems.Name(SchoolStore.Current.system) + "）");
        Console.WriteLine("校园网认证：" + StatusText(code) + (reason.Length > 0 ? "（" + reason + "）" : ""));
        MonitorStatusRecord monitor = MonitorStatusStore.Read();
        bool running = monitor != null && monitor.state != "stopped" &&
            DateTime.UtcNow - new DateTime(Math.Max(0, Math.Min(monitor.updatedUtc, DateTime.MaxValue.Ticks)), DateTimeKind.Utc) < TimeSpan.FromMinutes(5);
        Console.WriteLine("自动保持在线：" + (running ? "运行中 · " + monitor.message : "未运行"));
        return code;
    }

    private static int Login()
    {
        string reason;
        // Already online: do not spend one of the three attempts.
        if (SchoolPortal.Probe(out reason) == CampusPortalClient.StatusOnline)
        {
            Console.WriteLine("校园网已经在线，无需登录");
            return CampusLogin.Success;
        }
        int code = CampusLogin.Run(true);
        Console.WriteLine(LoginText(code));
        if (code == CampusLogin.Success) ConnectionMonitor.NotifyManualLogin();
        return code;
    }

    // Read-only: prints the checks and the conclusion, repairs nothing and keeps no record.
    private static int Diagnose(string question)
    {
        string key = null;
        try { if (AppSettings.Load().netcareCloud) key = NetCareKey.Load(); } catch { }
        Console.WriteLine("NetCare 正在检查，大约 15 秒…");
        NetCareDiagnosis d = new NetCareEngine().Run(question.Trim().Length == 0 ? "检查一下现在的网络有没有问题" : question.Trim(), key, CancellationToken.None,
            delegate(NetCareStep step) { Console.WriteLine("  " + (step.Ok ? "√ " : "× ") + NetCareText.Tool(step.Tool) + "：" + DashboardWindow.CareStepSummary(step)); });
        Console.WriteLine("结论：" + d.Title + "（" + (d.Source == "cloud" ? "云端 AI" : "本地规则") + "，" + NetCareCatalog.ConfidenceText(d.Confidence) + "，用时 " + d.Seconds.ToString("0.0") + " 秒）");
        foreach (NetCareEvidence e in d.Evidence) Console.WriteLine("  · " + NetCareText.Evidence(e));
        Console.WriteLine("建议：" + d.Advice);
        if (d.Fallback.Length > 0) Console.WriteLine("说明：" + d.Fallback + "，这次用的是本地规则");
        return d.Cause == "no_fault" ? 0 : 1;
    }

    private static int CheckNow()
    {
        bool signalled = ConnectionMonitor.WakeNow();
        Console.WriteLine(signalled ? "已通知后台立即复查" : "后台「自动保持在线」没有运行");
        return signalled ? 0 : 1;
    }

    // "--page 体检" / "--page checkup" → the window's page name, or null.
    internal static string PageArgument(string[] args)
    {
        for (int i = 0; i + 1 < args.Length; i++)
            if (String.Equals(args[i], "--page", StringComparison.OrdinalIgnoreCase)) return PageName(args[i + 1]);
        return null;
    }

    internal static string PageName(string value)
    {
        switch ((value ?? "").Trim().ToLowerInvariant())
        {
            case "home": case "首页": return DashboardWindow.HomePage;
            case "netcare": case "诊断": case "ai 诊断": return DashboardWindow.NetCarePage;
            case "game": case "游戏": case "游戏模式": return DashboardWindow.GamePage;
            case "checkup": case "体检": case "体检与报告": return DashboardWindow.CheckupPage;
            case "settings": case "设置": return DashboardWindow.SettingsPage;
            case "school": case "学校": case "我的学校": return DashboardWindow.SchoolPage;
            case "tools": case "工具": case "高级工具": return DashboardWindow.ToolsPage;
            default: return null;
        }
    }
}

// One main window per user: a second launch hands its page request to the open
// window and exits, instead of opening a second copy.
internal static class WindowSignal
{
    private static string RequestFile { get { return Path.Combine(AppPaths.Data, "open-window-request"); } }

    internal static EventWaitHandle Create() { return new EventWaitHandle(false, EventResetMode.AutoReset, RuntimeNames.Name("OpenWindow")); }

    internal static bool Request(string page)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.Data);
            File.WriteAllText(RequestFile, page ?? "", new UTF8Encoding(false));
            using (EventWaitHandle handle = EventWaitHandle.OpenExisting(RuntimeNames.Name("OpenWindow"))) handle.Set();
            return true;
        }
        catch { return false; }
    }

    internal static string TakeRequest()
    {
        try
        {
            if (!File.Exists(RequestFile)) return null;
            string page = File.ReadAllText(RequestFile, Encoding.UTF8).Trim();
            File.Delete(RequestFile);
            return page.Length == 0 ? null : page;
        }
        catch { return null; }
    }
}
