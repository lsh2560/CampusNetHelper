using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

// Every campus login system against a loopback server that behaves like the real one:
// it decrypts what it receives and only lets the right account in. No school is contacted.
internal static class SchoolVerify
{
    private static int passed;
    private static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception("FAIL: " + name);
        passed++;
        Console.WriteLine("PASS: " + name);
    }
    private static void Same(object actual, object expected, string name)
    {
        if (!Object.Equals(actual, expected)) throw new Exception("FAIL: " + name + "\n  actual   " + actual + "\n  expected " + expected);
        passed++;
        Console.WriteLine("PASS: " + name);
    }

    // ------------------------------------------------------------ fake server

    internal sealed class Call
    {
        internal string Method, Path, Query, Body, Referer;
        internal List<KeyValuePair<string, string>> Args { get { return FormData.Parse(Method == "POST" ? Body : Query); } }
        internal string this[string name] { get { return FormData.Get(Args, name); } }
    }

    internal sealed class Server : IDisposable
    {
        private readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
        private readonly Func<Call, string> answer;      // "302 url", "404", or a body
        internal readonly List<Call> Calls = new List<Call>();
        internal Encoding Encoding = new UTF8Encoding(false);
        internal string Origin { get { return "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port; } }

        internal Server(Func<Call, string> answer)
        {
            this.answer = answer;
            listener.Start();
            new Thread(delegate()
            {
                while (true)
                {
                    TcpClient client;
                    try { client = listener.AcceptTcpClient(); } catch { return; }
                    ThreadPool.QueueUserWorkItem(delegate { try { Handle(client); } catch { } finally { client.Close(); } });
                }
            }) { IsBackground = true }.Start();
        }

        private void Handle(TcpClient client)
        {
            NetworkStream stream = client.GetStream(); stream.ReadTimeout = 5000;
            var head = new List<byte>(); int b;
            while ((b = stream.ReadByte()) >= 0) { head.Add((byte)b); int n = head.Count; if (n > 3 && head[n - 1] == 10 && head[n - 2] == 13 && head[n - 3] == 10) break; }
            string text = Encoding.ASCII.GetString(head.ToArray());
            string[] first = text.Split('\r')[0].Split(' ');
            Match length = Regex.Match(text, @"Content-Length: (\d+)", RegexOptions.IgnoreCase);
            var body = new byte[length.Success ? Int32.Parse(length.Groups[1].Value) : 0];
            for (int read = 0; read < body.Length; ) read += stream.Read(body, read, body.Length - read);
            int q = first[1].IndexOf('?');
            var call = new Call { Method = first[0], Path = q < 0 ? first[1] : first[1].Substring(0, q), Query = q < 0 ? "" : first[1].Substring(q + 1), Body = Encoding.UTF8.GetString(body), Referer = Regex.Match(text, @"Referer: ([^\r]*)").Groups[1].Value };
            lock (Calls) Calls.Add(call);
            string reply = answer(call) ?? "404";
            string status = "200 OK", headers = "";
            if (reply.StartsWith("302 ")) { status = "302 Found"; headers = "Location: " + reply.Substring(4) + "\r\n"; reply = ""; }
            else if (reply == "404") status = "404 Not Found";
            else if (reply == "204") { status = "204 No Content"; reply = ""; }
            byte[] data = Encoding2.GetBytes(reply);
            byte[] top = System.Text.Encoding.ASCII.GetBytes("HTTP/1.1 " + status + "\r\n" + headers + "Content-Type: text/html\r\nContent-Length: " + data.Length + "\r\nConnection: close\r\n\r\n");
            stream.Write(top, 0, top.Length); stream.Write(data, 0, data.Length); stream.Flush();
        }
        private Encoding Encoding2 { get { return Encoding; } }
        internal Call Last(string path) { lock (Calls) return Calls.LastOrDefault(c => c.Path == path); }
        internal int Count(string path) { lock (Calls) return Calls.Count(c => c.Path == path); }
        public void Dispose() { listener.Stop(); }
    }

    private static PortalAdapter Adapter(SchoolProfile school)
    {
        PortalAdapter adapter = SchoolPortal.Create(school, null, 3000, 20000);
        adapter.ConfirmPollMs = 10;
        return adapter;
    }

    private static string Thrown<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T ex) { return ex.Message; }
        catch (Exception ex) { throw new Exception("FAIL: expected " + typeof(T).Name + " but got " + ex.GetType().Name + ": " + ex.Message); }
        throw new Exception("FAIL: expected " + typeof(T).Name);
    }

    // ------------------------------------------------------------- 深澜 Srun

    // The server side of xEncode, written separately so an encoder mistake cannot cancel out.
    private static byte[] XDecode(byte[] data, byte[] key)
    {
        var v = new uint[data.Length / 4]; Buffer.BlockCopy(data, 0, v, 0, data.Length);
        var k = new uint[4]; Buffer.BlockCopy(key, 0, k, 0, Math.Min(16, key.Length));
        int n = v.Length - 1; int rounds = 6 + 52 / (n + 1);
        unchecked
        {
            uint sum = (uint)rounds * 0x9E3779B9, y = v[0], z;
            while (sum != 0)
            {
                uint e = (sum >> 2) & 3;
                for (int p = n; p > 0; p--) { z = v[p - 1]; y = v[p] -= ((z >> 5) ^ (y << 2)) + (((y >> 3) ^ (z << 4)) ^ (sum ^ y)) + (k[(p & 3) ^ e] ^ z); }
                z = v[n]; y = v[0] -= ((z >> 5) ^ (y << 2)) + (((y >> 3) ^ (z << 4)) ^ (sum ^ y)) + (k[0 ^ e] ^ z);
                sum -= 0x9E3779B9;
            }
        }
        var output = new byte[v.Length * 4]; Buffer.BlockCopy(v, 0, output, 0, output.Length);
        return output.Take((int)v[n]).ToArray();
    }

    private static byte[] SrunBytes(string text)
    {
        const string a = "LVoJPiCN2R8G90yg+hmFHuacZ1OWMnrsSTXkYpUq/3dlbfKwv6xztjI7DeBE45QA", s = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
        return Convert.FromBase64String(new string(text.Select(c => c == '=' ? c : s[a.IndexOf(c)]).ToArray()));
    }

    private const string SrunChallenge = "32f23b9c2229fd034f6d5160d8b4536496af550efc45113635689d2d8f12ffad";
    private static bool srunOnline;
    private static string srunWhy = "", srunFailure;
    // Behaves like a Srun server: decrypts the login, checks every signature, lets one account in.
    private static string SrunServer(Call c)
    {
        if (c.Path == "/") return "302 /index_12.html?ac_id=12&theme=pro";
        if (c.Path == "/index_12.html") return "<html><title>srun_portal</title><input type='password'></html>";
        if (c.Path == "/cgi-bin/rad_user_info") return c["callback"] + "({\"error\":\"" + (srunOnline ? "ok" : "not_online_error") + "\",\"client_ip\":\"10.20.30.40\"})";
        if (c.Path == "/cgi-bin/get_challenge") return c["callback"] + "({\"challenge\":\"" + SrunChallenge + "\",\"client_ip\":\"10.20.30.40\",\"error\":\"ok\"})";
        if (c.Path != "/cgi-bin/srun_portal") return null;
        if (srunFailure != null) return c["callback"] + "(" + srunFailure + ")";
        string json = Encoding.UTF8.GetString(XDecode(SrunBytes(c["info"].Substring(7)), Encoding.ASCII.GetBytes(SrunChallenge)));
        object info = PortalJson.Parse(json);
        string digest = c["password"].Substring(5);
        string sum = SrunCrypto.Sha1(SrunChallenge + c["username"] + SrunChallenge + digest + SrunChallenge + c["ac_id"] + SrunChallenge + c["ip"] + SrunChallenge + "200" + SrunChallenge + "1" + SrunChallenge + c["info"]);
        srunWhy = json;
        if (PortalAdapter.Text(info, "password") != "p@ss \"中&=+" || PortalAdapter.Text(info, "username") != "2023001@cmcc" || c["chksum"] != sum || c["ac_id"] != "12" || PortalAdapter.Text(info, "acid") != "12" || c["ip"] != "10.20.30.40")
            return c["callback"] + "({\"error\":\"login_error\",\"error_msg\":\"E2553: Password is error.\"})";
        srunOnline = true;
        return c["callback"] + "({\"error\":\"ok\",\"suc_msg\":\"login_ok\"})";
    }

    private static void Srun()
    {
        // Published golden values of the independent "srunc" project (docs.rs/crate/srunc).
        byte[] token = Encoding.ASCII.GetBytes("aa0edd0fff7dd9f1f0ae4e981ec0114c7b0bf6f67c4895bed4f4ac634e97ecf2");
        Same(SrunCrypto.Base64(new byte[] { 1, (byte)'a', (byte)'A', (byte)'b', (byte)'B', (byte)'_', (byte)'+', (byte)'=', (byte)'-', 0x11 }), "LaiVZYRs8ztfP+==", "srun alphabet matches the published vector");
        Same(SrunCrypto.Base64(SrunCrypto.XEncode(Encoding.ASCII.GetBytes("1"), token)), "NmsaR0fCm5H=", "xEncode matches the published one-character vector");
        Same(SrunCrypto.Base64(SrunCrypto.XEncode(Encoding.ASCII.GetBytes("agfawegwq12834eqrge"), token)), "DAxHygvRUjlDyJjmvChIzuavMsjy7B9L", "xEncode matches the published long vector");
        Same(SrunCrypto.Base64(SrunCrypto.XEncode(Encoding.ASCII.GetBytes("9$02%8r89)(&22{}we[f]|s"), token)), "kCG+xmvGAhCV717Y80Fk0o1YJ8SYvBdnUmQoqS==", "xEncode matches the published symbol vector");
        const string published = "{SRBX1}Btl+2HhG5Mr1GhsSBpa7Izl9M2U8Y846GmMzaSJ+xDYgR1GVXZRn67zxbQkaTXHtwBJ0E6H+ChJMyb9BM+qwni/EWJoXx0aMXpdUikuAjYmEKsHG";
        const string challenge = "32f23b9c2229fd034f6d5160d8b4536496af550efc45113635689d2d8f12ffad";
        // The sample lists its JSON fields alphabetically; the vendor's page (and this program) starts with the account. Servers read either.
        const string sample = "{\"acid\":\"1\",\"enc_ver\":\"srun_bx1\",\"ip\":\"\",\"password\":\"pass\",\"username\":\"hello\"}";
        Same("{SRBX1}" + SrunCrypto.Base64(SrunCrypto.XEncode(Encoding.ASCII.GetBytes(sample), Encoding.ASCII.GetBytes(challenge))), published, "login info encoding matches the published vector");
        Same(Encoding.UTF8.GetString(XDecode(SrunBytes(SrunCrypto.Info("hello", "pass", "", "1", challenge).Substring(7)), Encoding.ASCII.GetBytes(challenge))), "{\"username\":\"hello\",\"password\":\"pass\",\"ip\":\"\",\"acid\":\"1\",\"enc_ver\":\"srun_bx1\"}", "login info field order follows the vendor's page");
        Same(SrunCrypto.Checksum("hello", "1a1dc91c907325c69271ddf0c944bc72", "1", "", published, challenge), "8fd747a5b37c63f695b23fa2bd0339b1a961aa49", "checksum matches the published vector");

        srunOnline = false; srunFailure = null;
        using (var server = new Server(SrunServer))
        {
            var profile = new SchoolProfile { name = "测试大学", system = SchoolSystems.Srun, portal = server.Origin + "/srun_portal_pc?ac_id=3", accountSuffix = "@cmcc" };
            string reason;
            Same(SchoolPortal.Probe(profile, null, out reason), 10, "srun reports login required");
            Check(!Adapter(profile).Login("2023001", "p@ss \"中&=+", "auto"), "srun login accepted by a server that decrypts and verifies it: " + srunWhy);
            Same(SchoolPortal.Probe(profile, null, out reason), 0, "srun reports online after login");
            int before = server.Count("/cgi-bin/srun_portal");
            Check(Adapter(profile).Login("2023001", "p@ss \"中&=+", "auto") && server.Count("/cgi-bin/srun_portal") == before, "srun already online: nothing submitted");
            srunOnline = false;
            Check(Thrown<PortalAuthenticationException>(delegate { Adapter(profile).Login("2023001", "wrong", "auto"); }).Contains("密码不对"), "srun wrong password stops automatic retries");
            srunFailure = "{\"error\":\"login_error\",\"error_msg\":\"E2532: The two authentication interval cannot be less than 10 seconds.\"}";
            Check(Thrown<PortalException>(delegate { Adapter(profile).Login("2023001", "x", "auto"); }).Contains("暂时"), "srun rate message is temporary, not a rejection");
            srunFailure = "{\"error\":\"login_error\",\"error_msg\":\"E2616: Arrearages users.\"}";
            Check(Thrown<PortalAuthenticationException>(delegate { Adapter(profile).Login("2023001", "x", "auto"); }).Contains("欠费"), "srun arrears explained");
            SchoolDetection found = SchoolDetector.Run(server.Origin, null, 3000);
            Check(found.Profile != null && found.Profile.system == SchoolSystems.Srun && found.Profile.acId == "12", "srun recognised, ac_id read from the redirect");
            Check(server.Calls.All(c => c.Path != "/cgi-bin/srun_portal" || c.Method == "GET"), "srun uses the vendor's GET interface");
        }
    }

    // ------------------------------------------------------------ Dr.COM

    private static void DrCom()
    {
        bool online = false, eportal = true; string failure = null;
        Func<Call, string> school = delegate(Call c)
        {
            if (c.Path == "/") return "<html><head><title>Dr.COM上网登录页</title></head><script src='a41.js'></script></html>";
            if (c.Path == "/drcom/chkstatus") return c["callback"] + "({\"result\":" + (online ? 1 : 0) + ",\"v46ip\":\"10.9.8.7\",\"ss4\":\"aabbccddeeff\",\"NID\":\"张诚\"})  ";
            if (c.Path == "/eportal/portal/page/loadConfig") return eportal ? c["callback"] + "({\"code\":1,\"data\":{\"login_method\":\"1\"}});" : null;
            if (c.Path == "/eportal/portal/login")
            {
                if (failure != null) return "dr1003({\"result\":0,\"msg\":\"" + failure + "\",\"ret_code\":1});";
                if (c["user_account"] != ",0,2023001@unicom" || c["user_password"] != "p&=+ #1" || c["wlan_user_ip"] != "10.9.8.7" || c["wlan_user_mac"] != "aabbccddeeff") return "dr1003({\"result\":0,\"msg\":\"" + Convert.ToBase64String(Encoding.UTF8.GetBytes("ldap auth error")) + "\",\"ret_code\":1});";
                online = true; return "dr1003({\"result\":1,\"msg\":\"Portal协议认证成功！\"});";
            }
            if (c.Path == "/drcom/login")
            {
                if (failure != null) return "dr1003({\"result\":0,\"msg\":1,\"msga\":\"" + failure + "\"})";
                if (c["DDDDD"] != "2023001" || c["upass"] != "p&=+ #1" || c["R3"] != "2" || c["0MKKey"] != "123456") return "dr1003({\"result\":0,\"msg\":1,\"msga\":\"userid error2\"})";
                online = true; return "dr1003({\"result\":1,\"uid\":\"2023001\"})";
            }
            return null;
        };
        using (var server = new Server(school) { Encoding = Encoding.GetEncoding(936) })
        {
            var profile = new SchoolProfile { name = "测试大学", system = SchoolSystems.DrCom, portal = server.Origin + "/", drcomMode = "auto", accountPrefix = ",0,", accountSuffix = "@unicom" };
            string reason;
            Same(SchoolPortal.Probe(profile, null, out reason), 10, "Dr.COM GBK status answer read as login required");
            Check(!Adapter(profile).Login("2023001", "p&=+ #1", "auto") && online, "Dr.COM ePortal login accepted with prefix, suffix, address and symbols");
            online = false;
            Check(Thrown<PortalAuthenticationException>(delegate { Adapter(profile).Login("2023001", "bad", "auto"); }).Contains("密码不对"), "Dr.COM Base64 reason decoded and explained");
            failure = "AC认证失败，请稍后再试";
            Thrown<PortalException>(delegate { Adapter(profile).Login("2023001", "p&=+ #1", "auto"); });
            Check(true, "Dr.COM temporary failure may be retried");
            failure = null; eportal = false;
            var web = profile.Copy(); web.accountPrefix = ""; web.accountSuffix = null; web.lineCode = "2";
            Check(!Adapter(web).Login("2023001", "p&=+ #1", "auto") && online, "Dr.COM falls back to the port-80 login with a line code");
            online = false; failure = "error5 waitsec <3";
            Check(Thrown<PortalException>(delegate { Adapter(web).Login("2023001", "p&=+ #1", "auto"); }).Contains("暂时"), "Dr.COM wait message is temporary");
            SchoolDetection found = SchoolDetector.Run(server.Origin + "/", null, 3000);
            Check(found.Profile != null && found.Profile.system == SchoolSystems.DrCom, "Dr.COM recognised");
        }
        Same(DrComPortal.Readable("bGRhcCBhdXRoIGVycm9y"), "ldap auth error", "Base64 reason decoded");
        Check(PortalAdapter.Refused("密码错误，请重试 try again") is PortalAuthenticationException && PortalAdapter.Refused("系统繁忙") is PortalException && PortalAdapter.Refused("") is PortalAuthenticationException, "wrong passwords and unexplained refusals are never retried automatically");
        Same(DrComPortal.Readable("账号不存在"), "账号不存在", "plain reason kept");
    }

    // --------------------------------------------------------------- 锐捷

    private static void Ruijie()
    {
        // A 512-bit textbook key, so the fake server can really decrypt.
        BigInteger p = BigInteger.Parse("0F1D2B7C0A3E5D4C6B7A8998A7B6C5D4E3F2010F1E2D3C4B5A69788796A5B4C3F", NumberStyles.HexNumber), q = BigInteger.Parse("0E9C1B2A394857667584930211203F4E5D6C7B8A99A8B7C6D5E4F30213243546F", NumberStyles.HexNumber);
        p = NextPrime(p); q = NextPrime(q);
        BigInteger n = p * q, e = 65537, phi = (p - 1) * (q - 1), d = Inverse(e, phi);
        string modulus = n.ToString("x").TrimStart('0');
        bool online = false, encrypt = true; string failure = null;
        const string query = "wlanuserip=abc123&wlanacname=NAS&mac=001122334455&nasip=1.2.3.4&url=http%3A%2F%2Fx.y%2F";
        Server portal = null;
        Func<Call, string> school = delegate(Call c)
        {
            if (c.Path == "/eportal/index.jsp") return "<html><input type=\"password\"><script>var a; window.location = 'later.jsp'</script></html>";
            if (c.Path != "/eportal/InterFace.do") return null;
            string method = FormData.Get(FormData.Parse(c.Query), "method");
            if (method == "getOnlineUserInfo") return "{\"userIndex\":null,\"result\":\"fail\",\"message\":\"\"}";
            if (method == "pageInfo") return "{\"passwordEncrypt\":\"" + (encrypt ? "true" : "false") + "\",\"publicKeyExponent\":\"10001\",\"publicKeyModulus\":\"" + modulus + "\"}";
            if (method != "login") return null;
            if (failure != null) return failure;
            string secret = Uri.UnescapeDataString(c["password"]);
            if (encrypt)
            {
                BigInteger clear = BigInteger.ModPow(BigInteger.Parse("0" + secret, NumberStyles.HexNumber), d, n);
                secret = Encoding.UTF8.GetString(clear.ToByteArray().Reverse().SkipWhile(b => b == 0).ToArray());
            }
            bool right = secret == (encrypt ? "p%@ss+1>001122334455" : "p%@ss+1") && Uri.UnescapeDataString(c["userId"]) == "2023001" && Uri.UnescapeDataString(c["queryString"]) == query &&
                Uri.UnescapeDataString(c["service"]) == "校园网" && c["passwordEncrypt"] == (encrypt ? "true" : "false") && c.Referer.Contains("/eportal/index.jsp");
            if (right) online = true;
            return right ? "{\"userIndex\":\"1\",\"result\":\"success\",\"message\":\"\"}" : "{\"result\":\"fail\",\"message\":\"密码不匹配,请输入正确的密码!\"}";
        };
        using (portal = new Server(school))
        using (var public1 = new Server(c => online ? "Microsoft Connect Test" : "<script>top.self.location.href='" + portal.Origin + "/eportal/index.jsp?" + query + "'</script>"))
        using (Endpoints(public1.Origin + "/connecttest.txt", "Microsoft Connect Test"))
        {
            var profile = new SchoolProfile { name = "测试大学", system = SchoolSystems.Ruijie, portal = portal.Origin + "/eportal/index.jsp", service = "校园网" };
            string reason;
            Same(SchoolPortal.Probe(profile, null, out reason), 10, "Ruijie: interception to this school's page means login required");
            Check(!Adapter(profile).Login("2023001", "p%@ss+1", "auto") && online, "Ruijie RSA login decrypted and accepted by the server");
            Same(SchoolPortal.Probe(profile, null, out reason), 0, "Ruijie online after login");
            online = false; encrypt = false;
            Check(!Adapter(profile).Login("2023001", "p%@ss+1", "auto") && online, "Ruijie plain login accepted with double encoding");
            online = false;
            Check(Thrown<PortalAuthenticationException>(delegate { Adapter(profile).Login("2023001", "bad", "auto"); }).Contains("密码不对"), "Ruijie wrong password explained");
            failure = "{\"result\":\"fail\",\"message\":\"验证码错误\",\"validCodeUrl\":\"/eportal/code.jpg\"}";
            Check(Thrown<PortalAuthenticationException>(delegate { Adapter(profile).Login("2023001", "x", "auto"); }).Contains("验证码"), "Ruijie captcha handed to the person");
            failure = null;
            SchoolDetection found = SchoolDetector.Run("", null, 3000);
            Check(found.Profile != null && found.Profile.system == SchoolSystems.Ruijie && found.Profile.portal == portal.Origin + "/eportal/index.jsp", "Ruijie recognised without typing any address");
            // Another network's login page must never receive this school's password.
            var other = profile.Copy(); other.portal = "http://10.255.255.1/eportal/index.jsp";
            Same(SchoolPortal.Probe(other, null, out reason), 20, "a different login page is not this school");
            int logins = portal.Calls.Count(c => c.Query.Contains("method=login"));
            Check(Thrown<PortalException>(delegate { Adapter(other).Login("2023001", "p%@ss+1", "auto"); }).Contains("未提交") && portal.Calls.Count(c => c.Query.Contains("method=login")) == logins, "no password sent to a different login page");
        }
        Same(RuijiePortal.Encrypt("a", "3", "ffffffffffffffffffffffffffffff61"), (97 * 97 * 97).ToString("x").PadLeft(32, '0'), "RSA output padded to the key length");
    }

    private static BigInteger NextPrime(BigInteger value)
    {
        if (value.IsEven) value += 1;
        while (!new[] { 2, 3, 5, 7, 11, 13, 17, 19, 23, 29, 31, 37 }.All(a => Witness(value, a))) value += 2;
        return value;
    }
    private static bool Witness(BigInteger n, int a)
    {
        BigInteger d = n - 1; int s = 0;
        while (d.IsEven) { d /= 2; s++; }
        BigInteger x = BigInteger.ModPow(a, d, n);
        if (x == 1 || x == n - 1) return true;
        for (int i = 1; i < s; i++) { x = x * x % n; if (x == n - 1) return true; }
        return false;
    }
    private static BigInteger Inverse(BigInteger a, BigInteger m)
    {
        BigInteger r0 = m, r1 = a, t0 = 0, t1 = 1;
        while (r1 != 0) { BigInteger k = r0 / r1, r = r0 - k * r1, t = t0 - k * t1; r0 = r1; r1 = r; t0 = t1; t1 = t; }
        return t0 < 0 ? t0 + m : t0;
    }

    private sealed class Restore : IDisposable
    {
        internal CaptiveEndpoint[] Before;
        public void Dispose() { CaptiveCheck.Endpoints = Before; }
    }
    private static IDisposable Endpoints(string url, string expected)
    {
        var restore = new Restore { Before = CaptiveCheck.Endpoints };
        CaptiveCheck.Endpoints = new[] { new CaptiveEndpoint { Url = url, Expected = expected } };
        return restore;
    }

    // ------------------------------------------------- custom, manual, captive

    private static void CustomAndManual()
    {
        bool online = false;
        Func<Call, string> school = delegate(Call c)
        {
            if (c.Path == "/login.html") return "<form><input type=password></form>";
            if (c.Path == "/state") return online ? "欢迎你，已登录" : "请登录";
            if (c.Path == "/do")
            {
                bool right = c.Method == "POST" ? c.Body.StartsWith("{") ? c.Body == "{\"u\":\"2023001\",\"p\":\"p\\\"1&\"}" : c["u"] == "2023001" && c["p"] == "p\"1&" : c["u"] == "2023001" && c["p"] == Convert.ToBase64String(Encoding.UTF8.GetBytes("p\"1&"));
                if (right) online = true;
                return right ? "{\"code\":0,\"text\":\"登录成功\"}" : "<b>账号或密码错误 " + c["p"] + "</b>";
            }
            return null;
        };
        using (var server = new Server(school))
        {
            var profile = new SchoolProfile { name = "自填大学", system = SchoolSystems.Custom, portal = server.Origin + "/login.html", loginUrl = "/do", loginMethod = "POST", loginBody = "u={username}&p={password}&ip={ip}",
                successText = "登录成功", statusUrl = "/state", onlineText = "已登录" };
            Same(profile.Problem(), null, "custom configuration complete");
            string reason;
            Same(SchoolPortal.Probe(profile, null, out reason), 10, "custom status page says login required");
            Check(!Adapter(profile).Login("2023001", "p\"1&", "auto") && online, "custom form login");
            online = false; profile.loginBody = "{\"u\":\"{username}\",\"p\":\"{password}\"}";
            Check(!Adapter(profile).Login("2023001", "p\"1&", "auto") && online, "custom JSON login");
            online = false; profile.loginMethod = "GET"; profile.loginBody = ""; profile.loginUrl = "/do?u={username}&p={password}"; profile.passwordCoding = "base64";
            Check(!Adapter(profile).Login("2023001", "p\"1&", "auto") && online, "custom GET login with Base64 password");
            online = false; profile.passwordCoding = "plain";
            string refused = Thrown<PortalAuthenticationException>(delegate { Adapter(profile).Login("2023001", "secret-word", "auto"); });
            Check(refused.Contains("密码不对") && !refused.Contains("secret-word"), "the school's answer never repeats the password in the log");
            SchoolDetection found = SchoolDetector.Run(server.Origin + "/login.html", null, 3000);
            Check(found.Profile != null && found.Profile.system == SchoolSystems.Manual && found.Message.Contains("认不出"), "an unknown system falls back to diagnosis only");
        }
        using (var public1 = new Server(c => c.Path == "/ok" ? "204" : c.Path == "/page" ? "<html>ad</html>" : "302 http://10.1.1.1/login"))
        {
            var manual = new SchoolProfile { name = "手动大学", system = SchoolSystems.Manual };
            Same(manual.Problem(), null, "diagnosis-only needs only a name");
            string reason;
            using (Endpoints(public1.Origin + "/ok", null)) Same(SchoolPortal.Probe(manual, null, out reason), 0, "204 answer means online");
            using (Endpoints(public1.Origin + "/x", null)) Same(SchoolPortal.Probe(manual, null, out reason), 10, "interception means login required");
            using (Endpoints(public1.Origin + "/page", null)) Same(SchoolPortal.Probe(manual, null, out reason), 20, "an unexplained page proves nothing");
            using (Endpoints("http://127.0.0.1:1/", null)) Same(SchoolPortal.Probe(manual, null, out reason), 20, "no answer proves nothing");
            using (Endpoints(public1.Origin + "/ok", null))
            {
                SchoolDetection found = SchoolDetector.Run("", null, 2000);
                Check(found.AlreadyOnline && found.Profile == null && found.Message.Contains("粘贴"), "already online: asks for the address instead of guessing");
            }
        }
        Check(SchoolDetector.Run("http://127.0.0.1:1/", null, 1000).Message.Contains("打不开"), "unreachable address explained");
        CaptiveCheck.Answer meta = new CaptiveCheck.Answer { Status = 200, Url = new Uri("http://a.b/c"), Text = "<meta http-equiv=\"refresh\" content=\"0; url=http://10.0.0.1/p?a=1&amp;b=2\">" };
        Same(CaptiveCheck.Next(meta).AbsoluteUri, "http://10.0.0.1/p?a=1&b=2", "meta refresh followed");
    }

    // The system 南华大学 uses must be recognised at another address too.
    private static void SameProductElsewhere()
    {
        using (var server = new Server(delegate(Call c)
        {
            if (c.Path == "/") return "302 /tpl/default/login.html?switchip=1.1.1.1";
            if (c.Path == "/tpl/default/login.html") return "<input type='password'>";
            if (c.Path == "/api/csrf-token") return "{\"csrf_token\":\"t\"}";
            if (c.Path == "/api/r/default") return "ok";
            if (c.Path == "/api/account/status") return "{\"code\":1,\"msg\":\"用户不在线\"}";
            return null;
        }))
        {
            SchoolDetection found = SchoolDetector.Run(server.Origin.Substring(7), null, 3000);
            Check(found.Profile != null && found.Profile.system == SchoolSystems.AccountApi, "same product at another school recognised from a bare address");
            found.Profile.name = "同款大学"; string reason;
            Same(SchoolPortal.Probe(found.Profile, null, out reason), 10, "same product status read");
        }
    }

    // ------------------------------------------------------------ configuration

    private static void Configuration(string output)
    {
        string data = Path.Combine(output, "school-data-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        AppPaths.Data = data; AppPaths.Secret = Path.Combine(data, "credential.json"); AppPaths.Settings = Path.Combine(data, "settings.json"); AppPaths.Log = Path.Combine(data, "run.log");
        AppPaths.MonitorStatus = Path.Combine(data, "monitor-status.json"); AppPaths.OutageHistory = Path.Combine(data, "outage-history.json"); AppPaths.Startup = Path.Combine(data, "startup.vbs");
        try
        {
            Check(!SchoolStore.Configured, "a new installation has no school yet");
            string reason;
            Check(SchoolPortal.Probe(out reason) == 20 && reason.Contains("没有选择学校") && CampusTargets.Portal == "" && !CampusTargets.Allowed(""), "no school: nothing is contacted");
            Check(new CampusOnlyProbe().PortalHttp(CancellationToken.None).Contains("没有填写") && new CampusOnlyProbe().Ping("", CancellationToken.None).State.Contains("没有填写"), "no school: checks are skipped with a reason");
            Same(CommandLine.PageName("学校"), DashboardWindow.SchoolPage, "command line opens the school page");

            File.WriteAllText(AppPaths.Secret, "{\"username\":\"old\",\"password\":\"eA==\"}");
            Check(SchoolStore.Current.IsBuiltInUsc && CampusTargets.Portal == "210.43.112.9", "an account saved before v0.14 keeps using 南华大学");
            Check(SchoolNetwork.IsCampusAddress(IPAddress.Parse("10.15.3.4")) && !SchoolNetwork.IsCampusAddress(IPAddress.Parse("10.16.0.1")), "南华大学 address ranges unchanged");
            Check(CredentialStore.BelongsTo(CredentialStore.Read(), SchoolStore.Current), "the old password still belongs to 南华大学");

            var srun = new SchoolProfile { name = "测试大学", system = SchoolSystems.Srun, portal = "http://10.1.1.1/srun_portal_pc?ac_id=5" };
            SchoolStore.Save(srun);
            Check(SchoolStore.Current.name == "测试大学" && SchoolStore.Current.Origin == "http://10.1.1.1", "saved school takes effect at once");
            int calls = 0; Action<int> sleep = delegate { };
            Func<string, string, string, bool> login = delegate { calls++; return false; };
            Same(CampusLogin.Run(true, login, sleep), CampusLogin.NeedsPerson, "changing school refuses the old password");
            Same(calls, 0, "the old password never reaches the new address");
            try { CredentialStore.SaveKeepingPassword("old"); Check(false, "old password reused"); } catch (InvalidOperationException) { Check(true, "keeping the old password for a new school is refused"); }
            CredentialStore.Save("2023001", "pw");
            Same(CampusLogin.Run(true, login, sleep), CampusLogin.Success, "a password saved for the new school is used"); Same(calls, 1, "one submission");
            Func<string, string, string, bool> reject = delegate { calls++; throw new PortalAuthenticationException("no"); };
            Same(CampusLogin.Run(true, reject, sleep), CampusLogin.NeedsPerson, "rejected"); Same(CampusLogin.Run(true, login, sleep), CampusLogin.NeedsPerson, "rejection blocks"); Same(calls, 2, "blocked without contact");
            srun.accountSuffix = "@cmcc"; SchoolStore.Save(srun);
            Same(CampusLogin.Run(true, login, sleep), CampusLogin.Success, "a corrected configuration lifts the block");
            SchoolStore.Save(new SchoolProfile { name = "手动大学", system = SchoolSystems.Manual });
            Same(CampusLogin.Run(true, login, sleep), CampusLogin.NeedsPerson, "diagnosis-only school never submits"); Same(calls, 3, "no submission in diagnosis-only mode");
            File.WriteAllText(SchoolStore.FilePath, "{broken");
            Check(!SchoolStore.Configured, "a damaged configuration is not guessed");
            File.Delete(SchoolStore.FilePath);
        }
        finally { try { Directory.Delete(data, true); } catch { } }

        SchoolProfile usc = SchoolPresets.Usc();
        Check(usc.Problem() == null && usc.Caution() == null && usc.IsBuiltInUsc, "built-in school valid");
        string code = "你好 " + usc.ShareCode().Insert(40, "\r\n") + "\n";
        Same(SchoolProfile.FromShareCode(code).Fingerprint(), usc.Fingerprint(), "share code survives chat line breaks");
        Check(!usc.ShareCode().Contains("password") && !Encoding.UTF8.GetString(Convert.FromBase64String(usc.ShareCode().Split(':')[1])).Contains("username\":"), "share code has no account");
        foreach (string bad in new[] { "", "abc", "稳连学校配置:####", "稳连学校配置:" + Convert.ToBase64String(Encoding.UTF8.GetBytes("{\"system\":\"evil\"}")) }) Thrown<InvalidDataException>(delegate { SchoolProfile.FromShareCode(bad); });
        Check(true, "unusable share codes rejected");
        Same(SchoolProfile.NormalizePortal(" 10.1.1.1 "), "http://10.1.1.1/", "bare address accepted");
        Check(SchoolProfile.NormalizePortal("ftp://a") == null && SchoolProfile.NormalizePortal("http://u:p@10.1.1.1") == null && SchoolProfile.NormalizePortal("") == "", "unusable addresses rejected");
        foreach (var item in new Dictionary<string, SchoolProfile> {
            { "没有学校名", new SchoolProfile { system = "srun", portal = "http://10.1.1.1" } }, { "没有地址", new SchoolProfile { name = "a", system = "srun" } },
            { "未知系统", new SchoolProfile { name = "a", system = "x", portal = "http://10.1.1.1" } }, { "地址段错", new SchoolProfile { name = "a", system = "srun", portal = "http://10.1.1.1", networks = "10.1.1.1" } },
            { "DNS 错", new SchoolProfile { name = "a", system = "srun", portal = "http://10.1.1.1", dns = "1.1.1" } }, { "域名错", new SchoolProfile { name = "a", system = "srun", portal = "http://10.1.1.1", domain = "a b" } },
            { "接口在别的服务器", new SchoolProfile { name = "a", system = "custom", portal = "http://10.1.1.1", loginMethod = "POST", loginUrl = "http://evil.example/x", loginBody = "{username}{password}" } },
            { "缺占位符", new SchoolProfile { name = "a", system = "custom", portal = "http://10.1.1.1", loginMethod = "POST", loginUrl = "/x", loginBody = "u={username}" } } })
            Check(item.Value.Problem() != null, "rejected: " + item.Key);
        Func<string, string> caution = portal => new SchoolProfile { name = "a", system = "srun", portal = portal }.Caution();
        Check(caution("http://10.1.1.1") == null && caution("https://net.abc.edu.cn/") == null && caution("http://abc.edu.cn.evil.com/") != null && caution("http://8.8.8.8/") != null, "unusual password destinations need a second confirmation");
        var notices = new OutageNotices();
        Check(notices.Manual() != null && notices.Manual() == null && notices.Online() != null, "manual schools get one reminder per drop");
    }

    // ------------------------------------------------------------ the "我的学校" page

    private const System.Reflection.BindingFlags Hidden = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
    private static T Field<T>(object owner, string name) { return (T)owner.GetType().GetField(name, Hidden).GetValue(owner); }
    private static bool Wait(Func<bool> done)
    {
        for (int i = 0; i < 1000 && !done(); i++) { System.Windows.Forms.Application.DoEvents(); Thread.Sleep(10); }
        return done();
    }

    // A student at another school, from first start to a finished login, in the real window.
    private static void Window(string output)
    {
        string data = Path.Combine(output, "school-window-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        AppPaths.Data = data; AppPaths.Secret = Path.Combine(data, "credential.json"); AppPaths.Settings = Path.Combine(data, "settings.json"); AppPaths.Log = Path.Combine(data, "run.log");
        AppPaths.MonitorStatus = Path.Combine(data, "monitor-status.json"); AppPaths.OutageHistory = Path.Combine(data, "outage-history.json"); AppPaths.Startup = Path.Combine(data, "startup.vbs");
        srunOnline = false; srunFailure = null;
        try
        {
            using (var server = new Server(SrunServer))
            using (var w = new DashboardWindow(false))
            {
                w.StartPosition = System.Windows.Forms.FormStartPosition.Manual; w.Location = new System.Drawing.Point(-20000, -20000); w.Show();
                System.Windows.Forms.Application.DoEvents();
                typeof(DashboardWindow).GetMethod("RefreshStatus", Hidden).Invoke(w, null);
                Same(Field<System.Windows.Forms.Label>(w, "statusTitle").Text, "先选择你的学校", "first start says what to do");
                FlatAction main = Field<FlatAction>(w, "loginButton");
                Same(main.Text, "选择学校", "the main button leads to the school page");
                main.PerformClick(); System.Windows.Forms.Application.DoEvents();
                Same(Field<string>(w, "currentPage"), DashboardWindow.SchoolPage, "school page opened");
                AntdUI.Input portal = Field<AntdUI.Input>(w, "schoolPortal"), name = Field<AntdUI.Input>(w, "schoolName"), user = Field<AntdUI.Input>(w, "schoolUser"), password = Field<AntdUI.Input>(w, "schoolPassword");
                FlatAction detect = Field<FlatAction>(w, "schoolDetect"), confirm = Field<FlatAction>(w, "schoolConfirm");
                portal.Text = server.Origin; detect.PerformClick();
                Check(Wait(() => detect.Enabled) && Field<System.Windows.Forms.Label>(w, "schoolFound").Text.Contains("认出来了"), "the page recognises the login system: " + Field<System.Windows.Forms.Label>(w, "schoolFound").Text);
                Same(Field<System.Windows.Forms.ComboBox>(w, "schoolSystem").Text, SchoolSystems.Name(SchoolSystems.Srun), "login system filled in");
                confirm.PerformClick();
                Check(!SchoolStore.Configured, "nothing is saved without a school name");
                name.Text = "测试大学"; confirm.PerformClick();
                Check(!SchoolStore.Configured && !File.Exists(AppPaths.Secret), "nothing is saved without an account");
                user.Text = "2023001"; password.Text = "p@ss \"中&=+";
                var suffix = Field<System.Collections.IList>(w, "schoolFields").Cast<object>().First(f => Field<string>(f, "Key") == "accountSuffix");
                Field<System.Windows.Forms.Control>(suffix, "Input").Text = "@cmcc";
                confirm.PerformClick();
                Check(Wait(() => confirm.Enabled && srunOnline), "confirm saves the school and logs in: " + srunWhy);
                Check(SchoolStore.Current.name == "测试大学" && SchoolStore.Current.acId == "12" && password.Text.Length == 0, "school saved, password box cleared");
                Check(!File.ReadAllText(SchoolStore.FilePath).Contains("2023001") && !File.ReadAllText(AppPaths.Secret).Contains("p@ss"), "school file has no account, password is encrypted");
                Check(Wait(() => Field<System.Windows.Forms.Label[]>(w, "schoolSteps").All(l => ((CheckLine)l).State == 1)), "all four steps are ticked");
                Same(Field<SchoolChip>(w, "schoolChip").Title, "测试大学", "sidebar shows the school");

                // Another student pastes the shared configuration.
                string code = SchoolStore.Current.ShareCode();
                w.SchoolPasteCode("随便说点什么 " + code);
                Check(portal.Text.StartsWith(server.Origin) && name.Text == "测试大学", "pasted configuration fills the form");
                user.Text = "someone"; password.Text = "secret"; 
                typeof(DashboardWindow).GetMethod("ShowPage", Hidden).Invoke(w, new object[] { DashboardWindow.SettingsPage });
                Check(password.Text.Length == 0, "leaving the page clears the password");
                System.Windows.Forms.Control[] line = w.Controls.Find("SettingsSchoolTitle", true);
                Check(line.Length == 1 && line[0].Text == "测试大学", "settings show the school");

                // A school that cannot be automated still gets the diagnosis.
                typeof(DashboardWindow).GetMethod("ShowPage", Hidden).Invoke(w, new object[] { DashboardWindow.SchoolPage });
                Field<System.Windows.Forms.ComboBox>(w, "schoolSystem").SelectedIndex = 5; name.Text = "手动大学";
                Check(!user.Enabled && !password.Enabled, "diagnosis-only needs no account");
                confirm.PerformClick();
                Check(SchoolStore.Current.system == SchoolSystems.Manual && Field<System.Windows.Forms.Label[]>(w, "schoolSteps").All(l => ((CheckLine)l).State == 1), "diagnosis-only school saved");
                w.Close();
            }
            Theme();
        }
        finally { try { Directory.Delete(data, true); } catch { } }
    }

    // Switching the look closes and reopens the window in place, the way Program.Main does it.
    private static void Theme()
    {
        AppSettings.Save(new SettingsRecord { autoLogin = false, priorityMode = "Off", minimizeToTray = true, theme = "light" });
        UiTheme.Apply(false);
        string page = DashboardWindow.CheckupPage; var bounds = System.Drawing.Rectangle.Empty; int opened = 0;
        do
        {
            UiTheme.Apply(UiTheme.Resolve(AppSettings.Load().theme));
            var window = new DashboardWindow(false);
            window.StartPosition = System.Windows.Forms.FormStartPosition.Manual; window.Location = new System.Drawing.Point(-20000, -20000);
            window.RestorePlacement(); window.RequestPage(page);
            var timer = new System.Windows.Forms.Timer { Interval = 600 };
            timer.Tick += delegate
            {
                timer.Stop(); opened++;
                if (opened == 1)
                {
                    Same(Field<string>(window, "currentPage"), DashboardWindow.CheckupPage, "requested page opened");
                    window.Size = UiScale.Sz(1100, 700); bounds = window.Bounds;
                    typeof(DashboardWindow).GetMethod("ChangeTheme", Hidden).Invoke(window, new object[] { "dark" });
                }
                else
                {
                    Check(SurfaceColor.Dark && window.BackColor == SurfaceColor.Canvas, "the new window is dark");
                    Check(window.Bounds == bounds && Field<string>(window, "currentPage") == DashboardWindow.CheckupPage, "same place, same page after switching");
                    typeof(DashboardWindow).GetMethod("SaveKeepOnline", Hidden).Invoke(window, new object[] { null, null, 60, null });
                    Check(AppSettings.Load().theme == "dark" && AppSettings.Load().minimizeToTray, "other settings keep the theme");
                    // An ordinary close only hides this window: "留在托盘" is on.
                    window.Close(); Check(!window.IsDisposed && !window.Visible, "an ordinary close still goes to the tray");
                    window.Dispose(); System.Windows.Forms.Application.ExitThread();
                }
            };
            timer.Start();
            System.Windows.Forms.Application.Run(window);
            page = DashboardWindow.TakeReopenPage();
        } while (page != null && opened < 3);
        Same(opened, 2, "one switch reopens the window once");
        UiTheme.Apply(false);
    }

    private static double Light(System.Drawing.Color c)
    {
        Func<int, double> f = v => { double x = v / 255.0; return x <= .03928 ? x / 12.92 : Math.Pow((x + .055) / 1.055, 2.4); };
        return .2126 * f(c.R) + .7152 * f(c.G) + .0722 * f(c.B);
    }
    private static double Contrast(System.Drawing.Color a, System.Drawing.Color b) { double x = Light(a), y = Light(b); return (Math.Max(x, y) + .05) / (Math.Min(x, y) + .05); }

    // Text has to be readable in both themes and on every colour of the status card.
    private static void Colours()
    {
        foreach (bool dark in new[] { false, true })
        {
            UiTheme.Apply(dark);
            string theme = dark ? "dark" : "light";
            foreach (System.Drawing.Color surface in new[] { SurfaceColor.Card, SurfaceColor.Canvas })
            {
                foreach (System.Drawing.Color text in new[] { SurfaceColor.Ink, SurfaceColor.Muted, SurfaceColor.NavText, SurfaceColor.Blue, SurfaceColor.Green, SurfaceColor.Amber, SurfaceColor.Red })
                    Check(Contrast(text, surface) >= 4.5, theme + " text contrast " + Contrast(text, surface).ToString("0.0"));
                Check(Contrast(SurfaceColor.Faint, surface) >= 3, theme + " axis and hint contrast " + Contrast(SurfaceColor.Faint, surface).ToString("0.0"));
            }
            Check(Contrast(System.Drawing.Color.White, SurfaceColor.Accent) >= 4.5, theme + " button text contrast " + Contrast(System.Drawing.Color.White, SurfaceColor.Accent).ToString("0.0"));
        }
        UiTheme.Apply(false);
        foreach (string state in new[] { "online", "auth-required", "limited", "disconnected", "setup", "checking", "unknown" })
            foreach (System.Drawing.Color tone in DashboardWindow.HeroColors(state))
                Check(Contrast(System.Drawing.Color.FromArgb(222, 233, 255), tone) >= 4.5, "status card text contrast, " + state + " " + Contrast(System.Drawing.Color.FromArgb(222, 233, 255), tone).ToString("0.0"));
        Check(UiTheme.Resolve("dark") && !UiTheme.Resolve("light"), "theme choice respected");
    }

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            string output = Path.GetFullPath(args.Length > 0 ? args[0] : "output");
            Directory.CreateDirectory(output);
            Srun(); DrCom(); Ruijie(); CustomAndManual(); SameProductElsewhere(); Configuration(output); Colours(); Window(output);
            Console.WriteLine(passed + " checks passed");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message + "\n" + ex.StackTrace); return 1; }
    }
}
