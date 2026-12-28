using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

// Everything that differs between schools, kept in one small file (school.json) that a
// user can fill in, copy to a classmate, or let the program detect. It never holds an
// account or a password.
internal sealed class SchoolProfile
{
    public string name { get; set; }
    public string system { get; set; }          // one of SchoolSystems
    public string portal { get; set; }          // login page, http(s)://host[:port]/...
    public string networks { get; set; }        // optional: 10.14.0.0/16, 10.15.0.0/16
    public string dns { get; set; }             // optional campus DNS server
    public string domain { get; set; }          // optional campus domain for split DNS
    public string accountPrefix { get; set; }   // text placed before the account, e.g. ",0,"
    public string accountSuffix { get; set; }   // text placed after it, e.g. "@cmcc"
    public string acId { get; set; }            // Srun: empty = read from the login page
    public string drcomMode { get; set; }       // Dr.COM: auto / eportal / web
    public string lineCode { get; set; }        // Dr.COM web: R3 line number
    public string service { get; set; }         // Ruijie service name, often empty
    public string loginUrl { get; set; }        // custom
    public string loginMethod { get; set; }     // custom: GET / POST
    public string loginBody { get; set; }       // custom: POST body with {username} {password}
    public string successText { get; set; }     // custom
    public string statusUrl { get; set; }       // custom, optional
    public string onlineText { get; set; }      // custom, with statusUrl
    public string passwordCoding { get; set; }  // custom: plain / base64 / md5

    [ScriptIgnore] public bool Chosen { get { return !String.IsNullOrEmpty(system); } }
    [ScriptIgnore] public bool CanLogin { get { return Chosen && system != SchoolSystems.Manual; } }
    // These systems have no public "am I logged in" answer, so the ordinary Windows
    // connectivity test is used instead.
    [ScriptIgnore] public bool UsesCaptiveCheck
    {
        get { return system == SchoolSystems.Ruijie || system == SchoolSystems.Manual || system == SchoolSystems.Custom && String.IsNullOrEmpty(statusUrl); }
    }
    [ScriptIgnore] public Uri PortalUri
    {
        get { Uri uri; return Uri.TryCreate(portal ?? "", UriKind.Absolute, out uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) ? uri : null; }
    }
    [ScriptIgnore] public string Origin { get { Uri uri = PortalUri; return uri == null ? "" : uri.Scheme + "://" + uri.Authority.ToLowerInvariant(); } }
    [ScriptIgnore] public string DisplayName { get { return String.IsNullOrWhiteSpace(name) ? "未选择学校" : name; } }
    [ScriptIgnore] public bool IsBuiltInUsc { get { return system == SchoolSystems.AccountApi && Origin == CampusPortalClient.DefaultOrigin; } }

    // A saved password is only ever sent to the address it was saved for.
    [ScriptIgnore] public string AccountKey { get { return CanLogin ? Origin : null; } }

    internal SchoolProfile Copy()
    {
        var json = new JavaScriptSerializer();
        return json.Deserialize<SchoolProfile>(json.Serialize(this));
    }

    internal string Account(string username) { return (accountPrefix ?? "") + username + (accountSuffix ?? ""); }

    internal string Fingerprint()
    {
        using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(this)))).Replace("-", "").Substring(0, 16);
    }

    // ---- validation ----

    // Accepts what people paste: "10.1.1.1", or the whole address-bar text.
    internal static string NormalizePortal(string text)
    {
        string value = (text ?? "").Trim();
        if (value.Length == 0) return "";
        if (value.IndexOf("://", StringComparison.Ordinal) < 0) value = "http://" + value;
        Uri uri;
        if (!Uri.TryCreate(value, UriKind.Absolute, out uri) || uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps || uri.Host.Length == 0 || uri.UserInfo.Length > 0) return null;
        return uri.AbsoluteUri;
    }

    internal static List<KeyValuePair<uint, int>> ParseNetworks(string text)
    {
        var list = new List<KeyValuePair<uint, int>>();
        foreach (string part in Regex.Split(text ?? "", @"[\s,，;；、]+").Where(p => p.Length > 0))
        {
            string[] pair = part.Split('/');
            IPAddress address; int bits = 0;
            if (pair.Length != 2 || pair[0].Split('.').Length != 4 || !IPAddress.TryParse(pair[0], out address) || address.AddressFamily != AddressFamily.InterNetwork ||
                !Int32.TryParse(pair[1], out bits) || bits < 8 || bits > 32) return null;
            list.Add(new KeyValuePair<uint, int>(Number(address), bits));
        }
        return list;
    }

    private static uint Number(IPAddress address)
    {
        byte[] b = address.GetAddressBytes();
        return (uint)b[0] << 24 | (uint)b[1] << 16 | (uint)b[2] << 8 | b[3];
    }

    internal bool InNetworks(IPAddress address)
    {
        if (address == null || address.AddressFamily != AddressFamily.InterNetwork) return false;
        List<KeyValuePair<uint, int>> list = ParseNetworks(networks);
        if (list == null) return false;
        uint value = Number(address);
        return list.Any(n => value >> (32 - n.Value) == n.Key >> (32 - n.Value));
    }

    // One plain sentence about the first thing that must be fixed, or null when usable.
    internal string Problem()
    {
        if (String.IsNullOrWhiteSpace(name)) return "请填写学校名称。";
        if (name.Length > 40) return "学校名称太长了。";
        if (!SchoolSystems.Known(system)) return "请选择登录方式。";
        if (ParseNetworks(networks) == null) return "校园网地址段格式不对，应该像 10.14.0.0/16 这样。不知道就留空。";
        IPAddress server;
        if (!String.IsNullOrEmpty(dns) && (!Regex.IsMatch(dns, @"^\d{1,3}(\.\d{1,3}){3}\z") || !IPAddress.TryParse(dns, out server))) return "校内 DNS 应该是一个 IP 地址。不知道就留空。";
        if (!String.IsNullOrEmpty(domain) && !Regex.IsMatch(domain, @"^[A-Za-z0-9-]+(\.[A-Za-z0-9-]+)+\z")) return "校内域名应该像 xxx.edu.cn 这样。不知道就留空。";
        if (system == SchoolSystems.Manual) return !String.IsNullOrEmpty(portal) && PortalUri == null ? "登录页地址格式不对。" : null;
        if (PortalUri == null) return "请填写学校的登录页地址，例如 http://10.1.1.1 。";
        if (!String.IsNullOrEmpty(acId) && !Regex.IsMatch(acId, @"^\d{1,5}\z")) return "ac_id 应该是数字。不知道就留空。";
        if (!String.IsNullOrEmpty(lineCode) && !Regex.IsMatch(lineCode, @"^\d{1,3}\z")) return "线路代码应该是数字。不知道就留空。";
        return system == SchoolSystems.Custom ? CustomProblem() : null;
    }

    private string CustomProblem()
    {
        Uri login, status;
        if (!Uri.TryCreate(PortalUri, loginUrl ?? "", out login) || String.IsNullOrWhiteSpace(loginUrl)) return "请填写登录接口地址。";
        if (!String.Equals(login.Host, PortalUri.Host, StringComparison.OrdinalIgnoreCase) || login.Scheme != Uri.UriSchemeHttp && login.Scheme != Uri.UriSchemeHttps)
            return "登录接口必须和登录页在同一台服务器上，避免密码发到别处。";
        if (loginMethod != "GET" && loginMethod != "POST") return "请选择提交方式。";
        string template = loginUrl + "\n" + loginBody;
        if (template.IndexOf("{username}", StringComparison.Ordinal) < 0 || template.IndexOf("{password}", StringComparison.Ordinal) < 0)
            return "登录接口里要用 {username} 和 {password} 标出账号和密码的位置。";
        if (!String.IsNullOrEmpty(statusUrl))
        {
            if (!Uri.TryCreate(PortalUri, statusUrl, out status) || !String.Equals(status.Host, PortalUri.Host, StringComparison.OrdinalIgnoreCase)) return "状态接口必须和登录页在同一台服务器上。";
            if (String.IsNullOrEmpty(onlineText)) return "填了状态接口，就要填「已登录时会出现的文字」。";
        }
        return null;
    }

    // Shared configurations come from other people: anything that is not a private
    // address or a school domain is worth a second look before a password goes there.
    internal string Caution()
    {
        if (!CanLogin || PortalUri == null || IsBuiltInUsc) return null;
        string host = PortalUri.Host.ToLowerInvariant();
        IPAddress address;
        bool usual = IPAddress.TryParse(host, out address) ? CampusTargets.PrivateAddress(host) || IPAddress.IsLoopback(address)
            : host.EndsWith(".edu.cn", StringComparison.Ordinal) || host.EndsWith(".edu", StringComparison.Ordinal);
        return usual ? null : "登录页地址 " + PortalUri.Authority + " 不是校园网内网地址，也不是学校域名（.edu.cn）。\n\n你的校园网密码会发到这个地址。确定是你们学校的登录页吗？";
    }

    // ---- sharing ----

    private const string ShareMark = "稳连学校配置:";

    internal string ShareCode()
    {
        return ShareMark + Convert.ToBase64String(Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(this)));
    }

    internal static SchoolProfile FromShareCode(string text)
    {
        string value = Regex.Replace(text ?? "", @"\s+", "");
        int at = value.IndexOf(ShareMark, StringComparison.Ordinal);
        if (at < 0) throw new InvalidDataException("剪贴板里没有稳连的学校配置。请先让同学点「复制配置给同学」，再把内容复制过来。");
        try
        {
            string body = Regex.Match(value.Substring(at + ShareMark.Length), "^[A-Za-z0-9+/=]+").Value;
            if (body.Length > 20000) throw new InvalidDataException();
            var profile = new JavaScriptSerializer().Deserialize<SchoolProfile>(Encoding.UTF8.GetString(Convert.FromBase64String(body)));
            if (profile == null || !SchoolSystems.Known(profile.system)) throw new InvalidDataException();
            return profile;
        }
        catch (Exception) { throw new InvalidDataException("这份学校配置不完整，请让同学重新复制一次。"); }
    }
}

internal static class SchoolSystems
{
    internal const string AccountApi = "account-api", Srun = "srun", DrCom = "drcom", Ruijie = "ruijie", Custom = "custom", Manual = "manual";
    internal static readonly string[] All = { AccountApi, Srun, DrCom, Ruijie, Custom, Manual };
    internal static bool Known(string system) { return Array.IndexOf(All, system) >= 0; }

    internal static string Name(string system)
    {
        switch (system)
        {
            case AccountApi: return "南华大学同款";
            case Srun: return "深澜 Srun";
            case DrCom: return "Dr.COM（城市热点）";
            case Ruijie: return "锐捷 ePortal";
            case Custom: return "其他系统（自己填接口）";
            case Manual: return "只诊断，不自动登录";
            default: return "未选择";
        }
    }

    internal static string Hint(string system)
    {
        switch (system)
        {
            case AccountApi: return "登录页地址里有 /tpl/default/ 的，一般是这种。";
            case Srun: return "登录页地址里有 srun_portal 或 ac_id 的，一般是这种。";
            case DrCom: return "登录页标题写着 Dr.COM，或地址里有 a79.htm、:801/eportal 的，一般是这种。";
            case Ruijie: return "登录页地址里有 /eportal/index.jsp 的，一般是这种。";
            case Custom: return "会用浏览器开发者工具的同学可以抓一次登录请求，照着填。填好后能分享给全校同学。";
            case Manual: return "必须装学校客户端、要短信或扫码登录的学校选这个：稳连不提交密码，只查网络问题，掉线时提醒你。";
            default: return "不知道选哪个，就点上面的「自动识别」。";
        }
    }
}

internal static class SchoolPresets
{
    // Only schools whose login was actually used with this program belong here.
    internal static SchoolProfile Usc()
    {
        return new SchoolProfile { name = "南华大学", system = SchoolSystems.AccountApi, portal = CampusPortalClient.DefaultOrigin + "/",
            networks = "10.14.0.0/16, 10.15.0.0/16", dns = "210.43.112.1", domain = "usc.edu.cn" };
    }

    internal static SchoolProfile[] All() { return new[] { Usc() }; }
}

internal static class SchoolStore
{
    internal static string FilePath { get { return Path.Combine(AppPaths.Data, "school.json"); } }
    private static readonly object gate = new object();
    private static string cachedKey;
    private static SchoolProfile cached;
    private static readonly SchoolProfile None = new SchoolProfile();

    // Installations from before v0.14 only knew one school, so an existing account means
    // that school. A fresh installation has none until the user picks one.
    internal static bool Configured { get { return Current.Chosen; } }

    internal static SchoolProfile Current
    {
        get
        {
            string key;
            try
            {
                var file = new FileInfo(FilePath);
                key = FilePath + "|" + (file.Exists ? file.LastWriteTimeUtc.Ticks + "|" + file.Length : "none|" + File.Exists(AppPaths.Secret));
            }
            catch { key = null; }
            lock (gate)
            {
                if (key != null && key == cachedKey) return cached;
                cached = Load(); cachedKey = key;
                return cached;
            }
        }
    }

    private static SchoolProfile Load()
    {
        if (!File.Exists(FilePath)) return File.Exists(AppPaths.Secret) ? SchoolPresets.Usc() : None;
        try
        {
            var profile = new JavaScriptSerializer().Deserialize<SchoolProfile>(File.ReadAllText(FilePath, Encoding.UTF8));
            if (profile != null && profile.Problem() == null) return profile;
            AppLog.Write("学校配置不完整，请到「我的学校」重新确认");
        }
        catch (Exception ex) { AppLog.Write("学校配置无法读取：" + ex.GetType().Name); }
        return None;
    }

    internal static void Save(SchoolProfile profile)
    {
        string problem = profile.Problem();
        if (problem != null) throw new InvalidDataException(problem);
        AtomicFile.Write(FilePath, new JavaScriptSerializer().Serialize(profile));
        lock (gate) cachedKey = null;
    }
}

// Where the current school's network is, as seen from this computer.
internal static class SchoolNetwork
{
    private static readonly object gate = new object();
    private static string resolvedHost, resolvedAddress;
    private static int resolvedTick;

    internal static bool IsCampusAddress(IPAddress address) { return SchoolStore.Current.InNetworks(address); }

    // The login server's IPv4 address as text, "" when none is configured or it cannot be resolved.
    internal static string PortalAddress()
    {
        Uri uri = SchoolStore.Current.PortalUri;
        if (uri == null) return "";
        IPAddress literal;
        if (IPAddress.TryParse(uri.Host, out literal)) return literal.AddressFamily == AddressFamily.InterNetwork ? literal.ToString() : "";
        lock (gate)
            if (resolvedHost == uri.Host && unchecked(Environment.TickCount - resolvedTick) < (resolvedAddress.Length > 0 ? 600000 : 60000)) return resolvedAddress;
        string found = "";
        try
        {
            IPAddress address = PortalProbe.ResolveHost(uri.Host).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
            if (address != null) found = address.ToString();
        }
        catch { }
        lock (gate) { resolvedHost = uri.Host; resolvedAddress = found; resolvedTick = Environment.TickCount; }
        return found;
    }

    // For the window: the address as configured, or an already resolved one. Never waits.
    internal static string PortalName { get { Uri uri = SchoolStore.Current.PortalUri; return uri == null ? "" : uri.Host; } }
    internal static bool IsPortal(string address)
    {
        if (String.IsNullOrEmpty(address)) return false;
        string name = PortalName;
        lock (gate) return address == name || resolvedHost == name && address == resolvedAddress;
    }

    // Portal traffic leaves from the campus adapter, so a VPN or game accelerator that owns
    // the default route neither hides the login page nor sees the request.
    internal static IPAddress LocalAddress(SchoolProfile profile)
    {
        Uri uri = profile.PortalUri;
        if (uri != null && uri.IsLoopback) return null;
        try
        {
            LinkSnapshot link = PortalProbe.Link();
            IPAddress address;
            return link != null && link.State == LinkState.Ready && (CampusTargets.CampusAddress(link.Ip) || CampusTargets.PrivateAddress(link.Ip)) && IPAddress.TryParse(link.Ip, out address) ? address : null;
        }
        catch { return null; }
    }

    internal static bool PortalReachable(int timeoutMs)
    {
        Uri uri = SchoolStore.Current.PortalUri;
        string address = PortalAddress();
        if (uri == null || address.Length == 0) return false;
        using (var client = new TcpClient(AddressFamily.InterNetwork))
        {
            try
            {
                IAsyncResult pending = client.BeginConnect(IPAddress.Parse(address), uri.Port, null, null);
                if (!pending.AsyncWaitHandle.WaitOne(timeoutMs)) return false;
                client.EndConnect(pending);
                return true;
            }
            catch { return false; }
        }
    }

    // Being online is not proof of being on campus when the only check is a public one.
    internal static bool OnCampus(string address, PortalState state)
    {
        SchoolProfile school = SchoolStore.Current;
        IPAddress ip;
        if (IPAddress.TryParse(address ?? "", out ip) && school.InNetworks(ip)) return true;
        if (state == PortalState.Unknown) return false;
        return state == PortalState.AuthenticationRequired || !school.UsesCaptiveCheck || PortalReachable(1500);
    }
}
