using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

// One entry point for "am I logged in" and "log me in", whatever system the chosen
// school uses. Status is always read-only. The request formats follow the public
// behaviour of each vendor's own login page; docs/多校支持说明.md lists the sources.
internal static class SchoolPortal
{
    // 0 online, 10 login required, 20 anything else (same codes as CampusPortalClient).
    internal static int Probe(out string reason)
    {
        SchoolProfile school = SchoolStore.Current;
        if (!school.Chosen) { reason = "还没有选择学校"; return CampusPortalClient.StatusUnknown; }
        if (school.IsBuiltInUsc) return CampusPortalClient.Probe(out reason);
        return Probe(school, SchoolNetwork.LocalAddress(school), out reason);
    }

    internal static int Probe(SchoolProfile school, IPAddress local, out string reason)
    {
        reason = "";
        try
        {
            int state = Create(school, local, 10000, 30000).Status(out reason);
            if (state == CampusPortalClient.StatusUnknown && reason.Length == 0) reason = "登录页返回的状态不明确";
            return state;
        }
        catch (PortalException ex) { reason = ex.Message; }
        catch (PortalAuthenticationException ex) { reason = ex.Message; }
        catch (Exception ex) { reason = "认证组件异常（" + ex.GetType().Name + "）"; }
        return CampusPortalClient.StatusUnknown;
    }

    // True when the device was already online and nothing was submitted.
    internal static bool Login(string username, string password, string carrier)
    {
        SchoolProfile school = SchoolStore.Current;
        if (school.IsBuiltInUsc) return new CampusPortalClient().Login(username, password, carrier);
        return Create(school, SchoolNetwork.LocalAddress(school), 10000, 70000).Login(username, password, carrier);
    }

    internal static PortalAdapter Create(SchoolProfile school, IPAddress local, int timeoutMs, int operationMs)
    {
        PortalAdapter adapter;
        switch (school.system)
        {
            case SchoolSystems.AccountApi: adapter = new AccountApiPortal(); break;
            case SchoolSystems.Srun: adapter = new SrunPortal(); break;
            case SchoolSystems.DrCom: adapter = new DrComPortal(); break;
            case SchoolSystems.Ruijie: adapter = new RuijiePortal(); break;
            case SchoolSystems.Custom: adapter = new CustomPortal(); break;
            case SchoolSystems.Manual: adapter = new ManualPortal(); break;
            default: throw new PortalException("还没有选择学校");
        }
        adapter.School = school; adapter.Local = local; adapter.TimeoutMs = timeoutMs; adapter.OperationMs = operationMs;
        return adapter;
    }
}

internal abstract class PortalAdapter
{
    internal SchoolProfile School;
    internal IPAddress Local;
    internal int TimeoutMs, OperationMs, ConfirmPollMs = 1500, ConfirmTries = 4;

    internal abstract int Status(out string reason);
    protected abstract void Submit(string username, string password, string carrier);

    internal virtual bool Login(string username, string password, string carrier)
    {
        if (String.IsNullOrEmpty(username) || String.IsNullOrEmpty(password)) throw new PortalAuthenticationException("请先保存校园网账号和密码");
        string reason;
        int state = Status(out reason);
        if (state == CampusPortalClient.StatusOnline) return true;
        // Never submit a password unless the school's own page asks for a login.
        if (state != CampusPortalClient.StatusLoginRequired) throw new PortalException("当前认证状态不明确，未提交账号" + (reason.Length > 0 ? "（" + reason + "）" : ""));
        Submit(School.Account(username), password, carrier);
        for (int i = 0; i < ConfirmTries; i++)
        {
            Thread.Sleep(ConfirmPollMs);
            try { if (Status(out reason) == CampusPortalClient.StatusOnline) return false; }
            catch (PortalException) { }
        }
        throw new PortalException("账号已提交，但还没有确认上线，请稍后检查状态");
    }

    protected CampusPortalClient Client() { return Client(School.Origin); }
    protected CampusPortalClient Client(string origin)
    {
        return new CampusPortalClient(origin, TimeoutMs, OperationMs, 2000, Local) { Lenient = true };
    }

    // callback({...}) or plain JSON; null when it is neither.
    internal static object Jsonp(string text)
    {
        string value = (text ?? "").Trim();
        int open = value.IndexOf('('), close = value.LastIndexOf(')');
        if (!value.StartsWith("{", StringComparison.Ordinal) && open > 0 && close > open) value = value.Substring(open + 1, close - open - 1).Trim();
        return PortalJson.Parse(value) as IDictionary<string, object>;
    }

    internal static string Text(object map, string key)
    {
        object value = PortalJson.Get(map, key);
        return value == null ? "" : PortalJson.ToText(value).Trim();
    }

    protected static KeyValuePair<string, string> P(string name, string value) { return new KeyValuePair<string, string>(name, value ?? ""); }
    protected static string Query(string path, params KeyValuePair<string, string>[] pairs) { return path + (path.IndexOf('?') < 0 ? "?" : "&") + FormData.Encode(pairs); }
    protected static string Stamp() { return (DateTime.UtcNow.Ticks / 10000 % 1000000000).ToString(CultureInfo.InvariantCulture); }

    // The school's answer in words a student can act on. Anything that is not clearly
    // temporary stops automatic retries, so a wrong password can never lock the account.
    internal static Exception Refused(string message)
    {
        string raw = Regex.Replace(message ?? "", @"\s+", " ").Trim();
        if (raw.Length > 120) raw = raw.Substring(0, 120);
        string low = raw.ToLowerInvariant();
        string[] temporary = { "waitsec", "interval", "too fast", "speed_limit", "timeout", "time out", "超时", "稍后", "繁忙", "频繁", "challenge_expire", "no_response", "ac999", "503", "try again" };
        string plain = null;
        if (low.Contains("password") || low.Contains("ldap auth error") || low.Contains("密码") || low.Contains("userid error2")) plain = "密码不对";
        if (low.Contains("not found") || low.Contains("not exist") || low.Contains("不存在") || low.Contains("userid error1") || low.Contains("username_error")) plain = "账号不存在，请检查账号和账号后缀";
        if (low.Contains("arrear") || low.Contains("欠费") || low.Contains("余额")) plain = "账号欠费";
        if (low.Contains("disabled") || low.Contains("停用") || low.Contains("禁用") || low.Contains("暂停")) plain = "账号被停用";
        if (low.Contains("验证码") || low.Contains("captcha") || low.Contains("validcode")) plain = "学校要求验证码，请在登录页完成验证";
        if (low.Contains("上限") || low.Contains("already online") || low.Contains("online num") || low.Contains("终端数")) plain = "在线设备数到上限了，请先下线一台设备";
        // "Wrong password, try again" is a wrong password first: retrying it could lock the account.
        if (plain == null && temporary.Any(t => low.Contains(t))) return new PortalException("学校登录系统暂时没有放行：" + raw);
        if (raw.Length == 0) raw = "没有说明原因";
        return new PortalAuthenticationException("学校拒绝了这次登录：" + (plain == null ? raw : plain + "（" + raw + "）"));
    }
}

// The system 南华大学 uses, for any other school on the same product.
internal sealed class AccountApiPortal : PortalAdapter
{
    private CampusPortalClient Api() { return new CampusPortalClient(School.Origin, TimeoutMs, OperationMs, 2000, Local); }
    internal override int Status(out string reason)
    {
        reason = "";
        CampusPortalClient client = Api();
        client.Initialize();
        return CampusPortalClient.Classify(client.Status());
    }
    internal override bool Login(string username, string password, string carrier) { return Api().Login(School.Account(username), password, carrier); }
    protected override void Submit(string username, string password, string carrier) { }
}

// ------------------------------------------------------------------ 深澜 Srun

internal static class SrunCrypto
{
    private const string Alphabet = "LVoJPiCN2R8G90yg+hmFHuacZ1OWMnrsSTXkYpUq/3dlbfKwv6xztjI7DeBE45QA";
    private const string Standard = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";

    internal static string Base64(byte[] data)
    {
        return new string(Convert.ToBase64String(data).Select(c => c == '=' ? c : Alphabet[Standard.IndexOf(c)]).ToArray());
    }

    private static uint[] Words(byte[] data, bool length)
    {
        var words = new uint[(data.Length + 3) / 4 + (length ? 1 : 0)];
        for (int i = 0; i < data.Length; i++) words[i / 4] |= (uint)data[i] << (i % 4 * 8);
        if (length) words[words.Length - 1] = (uint)data.Length;
        return words;
    }

    // XXTEA-like mixing exactly as the vendor's page does it.
    internal static byte[] XEncode(byte[] text, byte[] key)
    {
        if (text.Length == 0) return new byte[0];
        uint[] v = Words(text, true), k = Words(key, false);
        if (k.Length < 4) Array.Resize(ref k, 4);
        int n = v.Length - 1;
        uint z = v[n], y = v[0], sum = 0;
        unchecked
        {
            for (int rounds = 6 + 52 / (n + 1); rounds > 0; rounds--)
            {
                sum += 0x9E3779B9;
                uint e = sum >> 2 & 3;
                for (int p = 0; p <= n; p++)
                {
                    y = v[p == n ? 0 : p + 1];
                    uint m = z >> 5 ^ y << 2;
                    m += y >> 3 ^ z << 4 ^ (sum ^ y);
                    m += k[p & 3 ^ (int)e] ^ z;
                    z = v[p] += m;
                }
            }
        }
        var output = new byte[v.Length * 4];
        for (int i = 0; i < output.Length; i++) output[i] = (byte)(v[i / 4] >> (i % 4 * 8));
        return output;
    }

    internal static string Hex(byte[] data) { return BitConverter.ToString(data).Replace("-", "").ToLowerInvariant(); }
    internal static string HmacMd5(string text, string key) { using (var h = new HMACMD5(Encoding.UTF8.GetBytes(key))) return Hex(h.ComputeHash(Encoding.UTF8.GetBytes(text))); }
    internal static string Sha1(string text) { using (var h = SHA1.Create()) return Hex(h.ComputeHash(Encoding.UTF8.GetBytes(text))); }

    // JSON.stringify of a plain string.
    private static string Quote(string text)
    {
        var b = new StringBuilder("\"");
        foreach (char c in text)
        {
            if (c == '"' || c == '\\') b.Append('\\').Append(c);
            else if (c < 0x20) b.Append("\\u").Append(((int)c).ToString("x4"));
            else b.Append(c);
        }
        return b.Append('"').ToString();
    }

    internal static string Info(string username, string password, string ip, string acId, string challenge)
    {
        string json = "{\"username\":" + Quote(username) + ",\"password\":" + Quote(password) + ",\"ip\":" + Quote(ip) + ",\"acid\":" + Quote(acId) + ",\"enc_ver\":\"srun_bx1\"}";
        return "{SRBX1}" + Base64(XEncode(Encoding.UTF8.GetBytes(json), Encoding.UTF8.GetBytes(challenge)));
    }

    internal static string Checksum(string username, string digest, string acId, string ip, string info, string challenge)
    {
        return Sha1(String.Concat(new[] { username, digest, acId, ip, "200", "1", info }.Select(part => challenge + part)));
    }
}

internal sealed class SrunPortal : PortalAdapter
{
    private static object Read(CampusPortalClient client, string url)
    {
        string text = client.Request(url, null).Text ?? "";
        object value = Jsonp(text);
        if (value == null && !text.TrimStart().StartsWith("not_online", StringComparison.Ordinal)) throw new PortalException("登录页返回的内容不是深澜系统的格式，请检查登录方式");
        return value;
    }

    internal override int Status(out string reason)
    {
        reason = "";
        object value = Read(Client(), Query("/cgi-bin/rad_user_info", P("callback", "wenlian"), P("_", Stamp())));
        if (value == null) return CampusPortalClient.StatusLoginRequired;
        string error = Text(value, "error");
        if (error.Length == 0) error = Text(value, "res");
        if (error == "ok") return CampusPortalClient.StatusOnline;
        if (error == "not_online_error" || error == "not_online") return CampusPortalClient.StatusLoginRequired;
        reason = "深澜系统返回：" + error;
        return CampusPortalClient.StatusUnknown;
    }

    // ac_id tells the server which area this computer is in; the login page carries it.
    internal static string FindAcId(string url, string html)
    {
        Match match = Regex.Match(url ?? "", @"[?&]ac_id=(\d{1,5})", RegexOptions.IgnoreCase);
        if (!match.Success) match = Regex.Match(html ?? "", @"<input[^>]*(?:name|id)=[""']?ac_id[""']?[^>]*value=[""']?(\d{1,5})", RegexOptions.IgnoreCase);
        if (!match.Success) match = Regex.Match(html ?? "", @"[?&""']ac_?id[""']?\s*[=:]\s*[""']?(\d{1,5})", RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value : null;
    }

    private string AcId()
    {
        if (!String.IsNullOrEmpty(School.acId)) return School.acId;
        try
        {
            CampusPortalClient.Page page = Client().Request("/", null);
            string found = FindAcId(page.Url.Query, page.Text);
            if (found != null) return found;
        }
        catch (PortalException) { }
        return FindAcId(School.portal, null) ?? "1";
    }

    protected override void Submit(string username, string password, string carrier)
    {
        string acId = AcId();
        CampusPortalClient client = Client();
        object first = Read(client, Query("/cgi-bin/get_challenge", P("callback", "wenlian"), P("username", username), P("ip", ""), P("_", Stamp())));
        string challenge = Text(first, "challenge"), ip = Text(first, "client_ip");
        if (ip.Length == 0) ip = Text(first, "online_ip");
        if (challenge.Length == 0 || ip.Length == 0) throw Refused(Message(first));
        string digest = SrunCrypto.HmacMd5(password, challenge);
        string info = SrunCrypto.Info(username, password, ip, acId, challenge);
        object result = Read(client, Query("/cgi-bin/srun_portal", P("callback", "wenlian"), P("action", "login"), P("username", username),
            P("password", "{MD5}" + digest), P("os", "Windows 10"), P("name", "Windows"), P("double_stack", "0"),
            P("chksum", SrunCrypto.Checksum(username, digest, acId, ip, info, challenge)), P("info", info), P("ac_id", acId), P("ip", ip), P("n", "200"), P("type", "1"), P("_", Stamp())));
        string error = Text(result, "error"), res = Text(result, "res");
        if (error == "ok" || res == "ok" || error == "ip_already_online_error") return;
        throw Refused(Message(result));
    }

    private static string Message(object value)
    {
        string message = Text(value, "error_msg"), error = Text(value, "error");
        if (message.Length == 0) message = Text(value, "ploy_msg");
        return message.Length == 0 ? error : error.Length == 0 || error == "login_error" ? message : message + " / " + error;
    }
}

// ------------------------------------------------------------- Dr.COM 城市热点

internal sealed class DrComPortal : PortalAdapter
{
    internal const string DefaultPrefix = ",0,";
    private string userIp = "", userMac = "000000000000";

    internal override int Status(out string reason)
    {
        reason = "";
        string text = Client().Request(Query("/drcom/chkstatus", P("callback", "dr1002"), P("jsVersion", "4.X"), P("v", Stamp()), P("lang", "zh")), null).Text ?? "";
        object value = Jsonp(text);
        string result = value != null ? Text(value, "result") : Regex.Match(text, @"""result""\s*:\s*""?(\w+)").Groups[1].Value;
        foreach (string key in new[] { "v46ip", "v4ip", "ss5" })
        {
            IPAddress address;
            string ip = value != null ? Text(value, key) : Regex.Match(text, "\"" + key + "\"\\s*:\\s*\"([\\d.]+)\"").Groups[1].Value;
            if (IPAddress.TryParse(ip, out address) && ip != "0.0.0.0" && ip.Split('.').Length == 4) { userIp = ip; break; }
        }
        string mac = Regex.Replace(value != null ? Text(value, "ss4") : "", "[-:]", "");
        if (Regex.IsMatch(mac, "^[0-9a-fA-F]{12}\\z")) userMac = mac;
        if (result == "1" || result == "ok") return CampusPortalClient.StatusOnline;
        if (result == "0") return CampusPortalClient.StatusLoginRequired;
        reason = "登录页返回的内容不是 Dr.COM 系统的格式";
        return CampusPortalClient.StatusUnknown;
    }

    private string EportalOrigin()
    {
        Uri uri = School.PortalUri;
        return uri.Port == 801 || uri.IsLoopback && uri.Port != 80 ? School.Origin : "http://" + uri.Host + ":801";
    }

    private bool HasEportal()
    {
        try { return Jsonp(Client(EportalOrigin()).Request(Query("/eportal/portal/page/loadConfig", P("callback", "dr1001"), P("wlan_user_ip", userIp), P("lang", "zh")), null).Text) != null; }
        catch (PortalException) { return false; }
    }

    protected override void Submit(string username, string password, string carrier)
    {
        bool eportal = School.drcomMode == "eportal" || School.drcomMode != "web" && HasEportal();
        if (eportal) SubmitEportal(username, password); else SubmitWeb(username, password);
    }

    private void SubmitEportal(string username, string password)
    {
        string text = Client(EportalOrigin()).Request(Query("/eportal/portal/login", P("callback", "dr1003"), P("login_method", "1"), P("user_account", username),
            P("user_password", password), P("wlan_user_ip", userIp), P("wlan_user_ipv6", ""), P("wlan_user_mac", userMac), P("wlan_ac_ip", ""), P("wlan_ac_name", ""),
            P("jsVersion", "4.2.1"), P("terminal_type", "1"), P("lang", "zh-cn"), P("v", Stamp()), P("lang", "zh")), null).Text;
        object value = Jsonp(text);
        if (value == null) throw new PortalException("Dr.COM 登录接口返回了无法识别的内容");
        string result = Text(value, "result"), message = Readable(Text(value, "msg"));
        if (result == "1" || result == "ok" || Text(value, "ret_code") == "2" || message.Contains("已经在线")) return;
        throw Refused(message);
    }

    private void SubmitWeb(string username, string password)
    {
        string text = Client().Request(Query("/drcom/login", P("callback", "dr1003"), P("DDDDD", username), P("upass", password), P("0MKKey", "123456"), P("R1", "0"), P("R2", ""),
            P("R3", String.IsNullOrEmpty(School.lineCode) ? "0" : School.lineCode), P("R6", "0"), P("para", "00"), P("v6ip", ""), P("terminal_type", "1"), P("lang", "zh-cn"), P("jsVersion", "4.1.3"), P("v", Stamp()), P("lang", "zh")), null).Text;
        object value = Jsonp(text);
        string result = value != null ? Text(value, "result") : Regex.Match(text ?? "", @"""result""\s*:\s*""?(\w+)").Groups[1].Value;
        if (result == "1" || result == "ok") return;
        if (value == null && result.Length == 0) throw new PortalException("Dr.COM 登录接口返回了无法识别的内容");
        string message = Text(value, "msga");
        throw Refused(message.Length > 0 ? message : Readable(Text(value, "msg")));
    }

    // Some versions send the reason as Base64.
    internal static string Readable(string message)
    {
        if (message.Length < 8 || message.Length % 4 != 0 || !Regex.IsMatch(message, "^[A-Za-z0-9+/]+={0,2}\\z")) return message;
        try
        {
            string text = new UTF8Encoding(false, true).GetString(Convert.FromBase64String(message));
            return text.Length > 0 && text.All(c => c >= 0x20) ? text : message;
        }
        catch { return message; }
    }
}

// --------------------------------------------------------------- 锐捷 ePortal

internal sealed class RuijiePortal : PortalAdapter
{
    private Uri loginPage;

    internal override int Status(out string reason)
    {
        return CaptiveCheck.ForPortal(School, Local, Math.Min(TimeoutMs, 6000), out reason, out loginPage);
    }

    // Textbook RSA without padding, big-endian, padded with zeros to the key length.
    internal static string Encrypt(string text, string exponentHex, string modulusHex)
    {
        BigInteger modulus = Number(modulusHex), exponent = Number(exponentHex);
        byte[] message = Encoding.UTF8.GetBytes(text);
        BigInteger value = new BigInteger(message.Reverse().Concat(new byte[] { 0 }).ToArray());
        if (modulus <= 1 || value >= modulus) throw new PortalException("学校返回的加密参数不可用");
        string hex = BigInteger.ModPow(value, exponent, modulus).ToString("x", CultureInfo.InvariantCulture).TrimStart('0');
        return hex.PadLeft((modulusHex.TrimStart('0').Length + 1) / 2 * 2, '0');
    }

    private static BigInteger Number(string hex)
    {
        BigInteger value;
        return BigInteger.TryParse("0" + (hex ?? "").Trim(), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value) ? value : BigInteger.Zero;
    }

    protected override void Submit(string username, string password, string carrier)
    {
        string query = loginPage == null ? "" : loginPage.Query.TrimStart('?');
        if (query.Length == 0) throw new PortalException("没有从登录页取得本机的登录参数，未提交账号");
        CampusPortalClient client = Client();
        client.Referer = loginPage.AbsoluteUri;
        string encrypt = "false";
        object info = Jsonp(client.Request("/eportal/InterFace.do?method=pageInfo", new[] { P("queryString", Uri.EscapeDataString(query)) }).Text);
        if (Text(info, "passwordEncrypt") == "true")
        {
            Match mac = Regex.Match(query, @"(?:^|&)mac=([^&]*)");
            password = Encrypt(password + ">" + (mac.Success && mac.Groups[1].Value.Length > 0 ? mac.Groups[1].Value : "111111111"), Text(info, "publicKeyExponent"), Text(info, "publicKeyModulus"));
            encrypt = "true";
        }
        // The vendor's page encodes every value once more than the form itself does.
        object result = Jsonp(client.Request("/eportal/InterFace.do?method=login", new[] { P("userId", Uri.EscapeDataString(username)), P("password", Uri.EscapeDataString(password)),
            P("service", Uri.EscapeDataString(School.service ?? "")), P("queryString", Uri.EscapeDataString(query)), P("operatorPwd", ""), P("operatorUserId", ""), P("validcode", ""), P("passwordEncrypt", encrypt) }).Text);
        if (result == null) throw new PortalException("锐捷登录接口返回了无法识别的内容");
        if (Text(result, "result") == "success") return;
        string captcha = Text(result, "validCodeUrl");
        if (captcha.Length > 0 && captcha != "null") throw new PortalAuthenticationException("学校要求验证码，请在登录页完成验证");
        throw Refused(Text(result, "message"));
    }
}

// ------------------------------------------------- user-supplied request template

internal sealed class CustomPortal : PortalAdapter
{
    internal override int Status(out string reason)
    {
        if (School.UsesCaptiveCheck)
        {
            Uri page;
            return CaptiveCheck.ForPortal(School, Local, Math.Min(TimeoutMs, 6000), out reason, out page);
        }
        reason = "";
        return Fetch(Fill(School.statusUrl, "", "", true), null).IndexOf(School.onlineText, StringComparison.OrdinalIgnoreCase) >= 0
            ? CampusPortalClient.StatusOnline : CampusPortalClient.StatusLoginRequired;
    }

    private string Fetch(string url, string body)
    {
        Uri target = new Uri(School.PortalUri, url);
        CampusPortalClient client = Client(target.Scheme + "://" + target.Authority);
        client.Referer = School.portal;
        return (body == null ? client.Request(target.AbsoluteUri, null) : client.PostRaw(target.AbsoluteUri, body)).Text ?? "";
    }

    internal static string EncodePassword(string password, string coding)
    {
        if (coding == "base64") return Convert.ToBase64String(Encoding.UTF8.GetBytes(password));
        if (coding == "md5") using (var h = MD5.Create()) return SrunCrypto.Hex(h.ComputeHash(Encoding.UTF8.GetBytes(password)));
        return password;
    }

    private string Fill(string template, string username, string password, bool encode)
    {
        string mac = "";
        try { mac = (PortalProbe.Link().Mac ?? "").Replace(":", "").ToLowerInvariant(); } catch { }
        Func<string, string> e = value => encode ? Uri.EscapeDataString(value) : value;
        return (template ?? "").Replace("{username}", e(username)).Replace("{password}", e(password))
            .Replace("{ip}", Local == null ? "" : Local.ToString()).Replace("{mac}", mac).Replace("{time}", Stamp());
    }

    protected override void Submit(string username, string password, string carrier)
    {
        string secret = EncodePassword(password, School.passwordCoding);
        bool json = (School.loginBody ?? "").TrimStart().StartsWith("{", StringComparison.Ordinal);
        string body = School.loginMethod != "POST" ? null
            : json ? Fill(School.loginBody, JsonPart(username), JsonPart(secret), false) : Fill(School.loginBody, username, secret, true);
        string text = Fetch(Fill(School.loginUrl, username, secret, true), body);
        // Without a success text the status check that follows decides.
        if (String.IsNullOrEmpty(School.successText) || text.IndexOf(School.successText, StringComparison.OrdinalIgnoreCase) >= 0) return;
        string plain = Regex.Replace(Regex.Replace(text, "<[^>]+>", " "), @"\s+", " ").Trim();
        throw Refused(plain.Replace(password, "***").Replace(secret, "***"));
    }

    private static string JsonPart(string value) { return value.Replace("\\", "\\\\").Replace("\"", "\\\""); }
}

// ------------------------------------------- schools where only a person can log in

internal sealed class ManualPortal : PortalAdapter
{
    internal override int Status(out string reason)
    {
        Uri page;
        return CaptiveCheck.ForPortal(School, Local, Math.Min(TimeoutMs, 6000), out reason, out page);
    }
    internal override bool Login(string username, string password, string carrier) { throw new PortalException("这个学校设置为手动登录，请在登录页登录"); }
    protected override void Submit(string username, string password, string carrier) { }
}

// ------------------------------------------------------------- captive check

internal enum CaptiveState { Open, Captive, Unreachable }

internal sealed class CaptiveResult
{
    internal CaptiveState State;
    internal Uri Page;       // the login page the network sent us to
    internal string Html;    // the intercepted answer
}

internal sealed class CaptiveEndpoint
{
    internal string Url, Expected;   // Expected null: an empty 204 answer
    internal bool OnlyCaptive;       // a silent address: only an interception counts
}

// The same question Windows itself asks after joining a network: does a plain page come
// back untouched, or does the network answer with its own login page?
internal static class CaptiveCheck
{
    internal static CaptiveEndpoint[] Endpoints = {
        new CaptiveEndpoint { Url = "http://www.msftconnecttest.com/connecttest.txt", Expected = "Microsoft Connect Test" },
        new CaptiveEndpoint { Url = "http://connect.rom.miui.com/generate_204" },
        new CaptiveEndpoint { Url = "http://123.123.123.123/", OnlyCaptive = true },
    };

    private static readonly Regex Script = new Regex(@"(?:location(?:\.href)?\s*=\s*|location\.(?:replace|assign)\s*\(\s*|window\.open\s*\(\s*)[""']([^""']{4,2000})[""']", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Meta = new Regex(@"http-equiv\s*=\s*[""']?refresh[""']?[^>]*?url\s*=\s*[""']?([^""'>\s]{4,2000})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal sealed class Answer { internal int Status; internal string Location, Text; internal Uri Url; }

    // One GET with no redirect, cookie, proxy or credential.
    internal static Answer Fetch(Uri url, IPAddress local, int timeoutMs)
    {
        if (url.Scheme == Uri.UriSchemeHttps) ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        var request = (HttpWebRequest)WebRequest.Create(url);
        request.Proxy = null; request.AllowAutoRedirect = false; request.KeepAlive = false;
        request.Timeout = request.ReadWriteTimeout = timeoutMs;
        request.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) CampusNetHelper";
        IPAddress source = url.IsLoopback ? null : local;
        request.ServicePoint.BindIPEndPointDelegate = source == null ? null : (BindIPEndPoint)delegate(ServicePoint point, IPEndPoint remote, int retry)
        { return retry == 0 && remote.AddressFamily == source.AddressFamily ? new IPEndPoint(source, 0) : null; };
        using (new Timer(delegate { try { request.Abort(); } catch { } }, null, timeoutMs, Timeout.Infinite))
        {
            HttpWebResponse response;
            try { response = (HttpWebResponse)request.GetResponse(); }
            catch (WebException ex) { response = ex.Response as HttpWebResponse; if (response == null) throw; }
            using (response)
            using (Stream stream = response.GetResponseStream())
            using (var buffer = new MemoryStream())
            {
                var chunk = new byte[8192]; int read;
                while (buffer.Length < 262144 && (read = stream.Read(chunk, 0, chunk.Length)) > 0) buffer.Write(chunk, 0, read);
                return new Answer { Status = (int)response.StatusCode, Location = response.Headers["Location"], Url = url, Text = CampusPortalClient.Decode(buffer.ToArray()) };
            }
        }
    }

    // Where the answer sends the browser next, by header, script or meta refresh.
    internal static Uri Next(Answer answer)
    {
        string target = null;
        if (answer.Status >= 300 && answer.Status < 400) target = answer.Location;
        else if (answer.Text != null)
        {
            Match match = Script.Match(answer.Text);
            if (!match.Success) match = Meta.Match(answer.Text);
            if (match.Success) target = WebUtility.HtmlDecode(match.Groups[1].Value);
        }
        Uri next;
        return !String.IsNullOrEmpty(target) && Uri.TryCreate(answer.Url, CampusPortalClient.BrowserLocation(target), out next) &&
            (next.Scheme == Uri.UriSchemeHttp || next.Scheme == Uri.UriSchemeHttps) ? next : null;
    }

    internal static CaptiveResult Run(IPAddress local, int timeoutMs)
    {
        foreach (CaptiveEndpoint endpoint in Endpoints)
        {
            Answer answer;
            var url = new Uri(endpoint.Url);
            try { answer = Fetch(url, local, timeoutMs); }
            catch { continue; }
            if (!endpoint.OnlyCaptive && (endpoint.Expected == null ? answer.Status == 204 : answer.Status == 200 && (answer.Text ?? "").Trim() == endpoint.Expected))
                return new CaptiveResult { State = CaptiveState.Open };
            Uri next = Next(answer);
            if (next != null && !String.Equals(next.Host, url.Host, StringComparison.OrdinalIgnoreCase) || next != null && url.IsLoopback)
                return new CaptiveResult { State = CaptiveState.Captive, Page = next, Html = answer.Text };
            // The login form itself came back in place of the page we asked for.
            if (!endpoint.OnlyCaptive && answer.Status == 200 && Regex.IsMatch(answer.Text ?? "", @"type\s*=\s*[""']?password", RegexOptions.IgnoreCase))
                return new CaptiveResult { State = CaptiveState.Captive, Html = answer.Text };
        }
        return new CaptiveResult { State = CaptiveState.Unreachable };
    }

    // Login required only counts when the network sends us to this school's own page.
    internal static int ForPortal(SchoolProfile school, IPAddress local, int timeoutMs, out string reason, out Uri page)
    {
        reason = ""; page = null;
        CaptiveResult result = Run(local, timeoutMs);
        if (result.State == CaptiveState.Open) return CampusPortalClient.StatusOnline;
        if (result.State == CaptiveState.Unreachable) { reason = "访问不了外网，也没有跳到登录页"; return CampusPortalClient.StatusUnknown; }
        page = result.Page;
        Uri portal = school.PortalUri;
        if (portal == null || school.system == SchoolSystems.Manual) return CampusPortalClient.StatusLoginRequired;
        // Some gateways send the browser through one address before the real login page.
        for (int hop = 0; page != null && hop < 4 && !String.Equals(page.Host, portal.Host, StringComparison.OrdinalIgnoreCase); hop++)
        {
            Uri next = null;
            try { next = Next(Fetch(page, local, timeoutMs)); } catch { }
            page = next;
        }
        if (page != null) return CampusPortalClient.StatusLoginRequired;
        reason = "网络跳到了别的登录页，不是配置里的地址";
        return CampusPortalClient.StatusUnknown;
    }
}

// -------------------------------------------------------------- auto detection

internal sealed class SchoolDetection
{
    internal SchoolProfile Profile;      // null when nothing was recognised
    internal string Message = "";
    internal bool AlreadyOnline;
    internal readonly List<string> Steps = new List<string>();
}

// Finds the login page and recognises the system behind it. Read-only: it asks each
// product's own public status address and never sends an account.
internal static class SchoolDetector
{
    internal static SchoolDetection Run(string typed, IPAddress local, int timeoutMs)
    {
        var result = new SchoolDetection();
        Uri start = null;
        string normal = SchoolProfile.NormalizePortal(typed);
        if (normal == null) { result.Message = "登录页地址格式不对，直接从浏览器地址栏复制过来就行。"; return result; }
        if (normal.Length > 0) start = new Uri(normal);
        else
        {
            CaptiveResult captive = CaptiveCheck.Run(local, timeoutMs);
            if (captive.State == CaptiveState.Open)
            {
                result.AlreadyOnline = true;
                result.Message = "现在已经能上网，所以找不到登录页。请把学校登录页的地址粘贴到上面，再点一次「自动识别」。";
                return result;
            }
            if (captive.State == CaptiveState.Unreachable || captive.Page == null)
            {
                result.Message = "没有找到登录页。先确认连上了校园网 Wi-Fi 或网线；还是不行，就把登录页地址粘贴到上面再试。";
                return result;
            }
            start = captive.Page;
            result.Steps.Add("找到登录页 " + start.Authority);
        }

        var pages = new List<Uri> { start };
        string html = "";
        Uri page = start;
        for (int hop = 0; hop < 5; hop++)
        {
            CaptiveCheck.Answer answer;
            try { answer = CaptiveCheck.Fetch(page, local, timeoutMs); }
            catch
            {
                if (hop == 0) { result.Message = "打不开 " + start.Authority + "。请确认已经连上校园网，地址没有输错。"; return result; }
                break;
            }
            html = answer.Text ?? "";
            Uri next = CaptiveCheck.Next(answer);
            // A finished login page also contains "location =" for later; only follow a short hand-over page.
            if (next == null || answer.Status == 200 && Regex.IsMatch(html, @"type\s*=\s*[""']?password", RegexOptions.IgnoreCase) || pages.Any(p => p == next)) break;
            page = next; pages.Add(page);
        }
        if (typed != null && normal.Length > 0) result.Steps.Add("打开了登录页 " + page.Authority);

        foreach (Uri candidate in pages.AsEnumerable().Reverse().GroupBy(p => p.Scheme + "://" + p.Authority).Select(g => g.First()))
        {
            string origin = candidate.Scheme + "://" + candidate.Authority.ToLowerInvariant();
            SchoolProfile preset = SchoolPresets.All().FirstOrDefault(p => p.Origin == origin);
            string system = preset != null ? preset.system : Recognise(origin, local, timeoutMs, html, candidate);
            if (system == null) continue;
            result.Profile = preset ?? new SchoolProfile { system = system, portal = candidate.GetLeftPart(UriPartial.Path) };
            if (system == SchoolSystems.Srun) result.Profile.acId = pages.Select(p => SrunPortal.FindAcId(p.Query, null)).FirstOrDefault(v => v != null) ?? SrunPortal.FindAcId(null, html);
            if (system == SchoolSystems.DrCom) { result.Profile.drcomMode = "auto"; result.Profile.portal = candidate.Scheme + "://" + candidate.Host + (candidate.IsDefaultPort || candidate.Port == 801 ? "" : ":" + candidate.Port) + "/"; }
            result.Steps.Add("认出登录系统：" + SchoolSystems.Name(system));
            result.Message = preset != null ? "这是" + preset.name + "的校园网，配置已经填好。" : "认出来了：" + SchoolSystems.Name(system) + "。填上学校名称和账号就可以用。";
            return result;
        }
        result.Message = "找到了登录页 " + page.Authority + "，但认不出是什么系统。可以先选「只诊断，不自动登录」，或者选「其他系统」自己填接口。";
        result.Steps.Add("没有认出登录系统");
        result.Profile = new SchoolProfile { system = SchoolSystems.Manual, portal = page.GetLeftPart(UriPartial.Path) };
        return result;
    }

    private static string Recognise(string origin, IPAddress local, int timeoutMs, string html, Uri page)
    {
        // Most likely product first, so a school's server sees as few requests as possible.
        var order = new List<string> { SchoolSystems.Srun, SchoolSystems.DrCom, SchoolSystems.Ruijie, SchoolSystems.AccountApi };
        string hint = (page.AbsoluteUri + " " + html).ToLowerInvariant();
        string likely = hint.Contains("/eportal/index.jsp") || hint.Contains("interface.do") ? SchoolSystems.Ruijie : hint.Contains("srun") || hint.Contains("ac_id") ? SchoolSystems.Srun
            : hint.Contains("dr.com") || hint.Contains("drcom") || hint.Contains("a79.htm") ? SchoolSystems.DrCom : hint.Contains("/tpl/default") ? SchoolSystems.AccountApi : null;
        if (likely != null) { order.Remove(likely); order.Insert(0, likely); }
        return order.FirstOrDefault(system => Answers(system, origin, local, timeoutMs));
    }

    private static bool Answers(string system, string origin, IPAddress local, int timeoutMs)
    {
        try
        {
            if (system == SchoolSystems.Srun)
            {
                object value = Get(origin + "/cgi-bin/rad_user_info?callback=wenlian", local, timeoutMs);
                string error = PortalAdapter.Text(value, "error");
                return error == "ok" || error.StartsWith("not_online", StringComparison.Ordinal);
            }
            if (system == SchoolSystems.DrCom)
            {
                var uri = new Uri(origin);
                string root = uri.Port == 801 ? uri.Scheme + "://" + uri.Host : origin;
                string result = PortalAdapter.Text(Get(root + "/drcom/chkstatus?callback=dr1002&jsVersion=4.X&v=1234&lang=zh", local, timeoutMs), "result");
                return result == "0" || result == "1";
            }
            if (system == SchoolSystems.Ruijie)
            {
                string result = PortalAdapter.Text(Get(origin + "/eportal/InterFace.do?method=getOnlineUserInfo&userIndex=", local, timeoutMs), "result");
                return result == "success" || result == "fail" || result == "wait";
            }
            return PortalAdapter.Text(Get(origin + "/api/csrf-token", local, timeoutMs), "csrf_token").Length > 0;
        }
        catch { return false; }
    }

    private static object Get(string url, IPAddress local, int timeoutMs)
    {
        CaptiveCheck.Answer answer = CaptiveCheck.Fetch(new Uri(url), local, timeoutMs);
        return answer.Status == 200 ? PortalAdapter.Jsonp(answer.Text) : null;
    }
}
