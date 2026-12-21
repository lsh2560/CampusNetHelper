using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

// The one repair that best matches a diagnosis. Repairs never touch the account,
// the MAC address or other adapters; the one that needs administrator rights runs
// in a separate elevated copy of this program for that single action.
internal sealed class NetworkFix
{
    public string Kind;
    public string Title;
    public string Explanation;
    public bool NeedsAdmin;
}

internal static class NetworkFixes
{
    internal const string WifiSettings = "wifi-settings", RenewIp = "renew-ip", Login = "login", ProxySettings = "proxy-settings", Monitor = "monitor";
    internal const int Cancelled = 1223;   // ERROR_CANCELLED: the UAC prompt was declined

    internal static NetworkFix Choose(DiagnosisSnapshot d, bool wireless, bool proxyOn)
    {
        if (d == null || d.States == null || d.Details == null || d.States.Length < 8 || d.Details.Length < 8) return null;
        if (d.States[1] == "异常")
            return new NetworkFix { Kind = WifiSettings, Title = wireless ? "打开 Wi-Fi 设置" : "打开网络设置",
                Explanation = "网卡没有连上网络。先连上校园网 Wi-Fi，或检查网线是否插好。" };
        bool noDns = d.States[4] != "正常" && d.States[4] != "未检测" && !(d.Details[4] ?? "").StartsWith("已配置", StringComparison.Ordinal);
        if (d.States[2] == "异常" || noDns)
            return new NetworkFix { Kind = RenewIp, Title = "重新获取 IP 地址", NeedsAdmin = true,
                Explanation = d.States[2] == "异常" ? "网卡连上了，但没有拿到有效的 IP 地址或网关。重新向路由器申请地址通常能解决。"
                    : "本机没有可用的 DNS 配置。重新获取地址时通常会一并拿到 DNS。" };
        if (d.States[5] == "需认证")
            return new NetworkFix { Kind = Login, Title = "重新认证",
                Explanation = "学校认证页要求登录。会用已保存的账号登录一次，同样遵守 10 分钟 3 次的限制。" };
        if (d.States[5] == "无法判断" && proxyOn)
            return new NetworkFix { Kind = ProxySettings, Title = "打开代理设置",
                Explanation = "系统代理已开启，可能让认证页访问异常。如果不需要代理，可以在设置里关闭。" };
        if (d.States[7] == "需关注")
            return new NetworkFix { Kind = Monitor, Title = "开启持续监测",
                Explanation = wireless ? "网关偶尔不回应，多半是无线信号或干扰。打开游戏模式记录一段时间，可以看出是不是 Wi-Fi 的问题。"
                    : "网关偶尔不回应。打开游戏模式记录一段时间，可以看出问题出在哪一段。" };
        return null;
    }

    internal static bool SystemProxyEnabled()
    {
        try
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings"))
            {
                object value = key == null ? null : key.GetValue("ProxyEnable");
                return value is int && (int)value == 1;
            }
        }
        catch { return false; }
    }

    // Connection names come from Windows but can be renamed by the user; only plain
    // names are passed on.
    internal static bool ValidAdapterName(string name)
    {
        return !String.IsNullOrWhiteSpace(name) && name.Length <= 128 && name.IndexOfAny(new[] { '"', '\r', '\n', '\0', '*', '?' }) < 0;
    }

    internal static string Arguments(string kind, string adapter)
    {
        return "--fix " + kind + " \"" + adapter + "\"";
    }

    // Starts the elevated copy and waits for it. Returns its exit code, Cancelled
    // when the user declines the prompt, or -1 on any other failure.
    internal static int RunElevated(string kind, string adapter, int timeoutMs, out string message)
    {
        message = "";
        if (kind != RenewIp || !ValidAdapterName(adapter)) { message = "这个修复无法自动执行"; return -1; }
        try
        {
            var info = new ProcessStartInfo(AppPaths.Executable, Arguments(kind, adapter))
            { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
            using (Process process = Process.Start(info))
            {
                if (!process.WaitForExit(timeoutMs)) { message = "修复超时"; return -1; }
                return process.ExitCode;
            }
        }
        catch (Win32Exception ex)
        {
            if (ex.NativeErrorCode == Cancelled) { message = "已取消管理员确认，没有做任何修改"; return Cancelled; }
            message = ex.Message;
            return -1;
        }
        catch (Exception ex) { message = ex.Message; return -1; }
    }

    // Runs inside the elevated copy ("--fix renew-ip <connection>"). Only the named
    // connection is released and renewed; other adapters and VPNs are untouched.
    internal static int RunLocal(string[] args)
    {
        if (args.Length != 3 || args[1] != RenewIp || !ValidAdapterName(args[2])) return 2;
        string ipconfig = Path.Combine(Environment.SystemDirectory, "ipconfig.exe");
        string output;
        int release = ProcessRunner.Run(ipconfig, "/release \"" + args[2] + "\"", 30000, out output);
        int renew = ProcessRunner.Run(ipconfig, "/renew \"" + args[2] + "\"", 60000, out output);
        AppLog.Write("一键修复：重新获取 IP 地址（" + args[2] + "），释放 " + (release == 0 ? "成功" : "退出码 " + release) +
            "，重新获取 " + (renew == 0 ? "成功" : "退出码 " + renew));
        return renew == 0 ? 0 : 1;
    }
}
