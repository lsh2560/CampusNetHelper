using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

internal sealed class NetCareReply
{
    internal Dictionary<string, object> Message;
    internal int Input, Output;
}

internal interface INetCareModel
{
    NetCareReply Chat(List<object> messages, object[] tools, CancellationToken token);
}

internal sealed class NetCareModelException : Exception { internal NetCareModelException(string message) : base(message) { } }

// The user's own key, encrypted for this Windows account like the campus password.
internal static class NetCareKey
{
    internal static string FilePath { get { return Path.Combine(AppPaths.Data, "netcare-key.bin"); } }
    internal static bool Valid(string key) { return Regex.IsMatch(key ?? "", @"^sk-[A-Za-z0-9_-]{12,180}$"); }
    internal static bool Saved { get { return File.Exists(FilePath); } }
    internal static void Save(string key)
    {
        key = (key ?? "").Trim();
        if (!Valid(key)) throw new InvalidOperationException("密钥格式不对，应该以 sk- 开头");
        byte[] clear = Encoding.UTF8.GetBytes(key);
        try { Directory.CreateDirectory(AppPaths.Data); File.WriteAllBytes(FilePath, ProtectedData.Protect(clear, null, DataProtectionScope.CurrentUser)); }
        finally { Array.Clear(clear, 0, clear.Length); }
    }
    internal static string Load()
    {
        try { return Saved ? Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(FilePath), null, DataProtectionScope.CurrentUser)) : null; }
        catch { return null; }
    }
    internal static void Clear() { if (Saved) File.Delete(FilePath); }
}

internal sealed class DeepSeekModel : INetCareModel
{
    internal const string DefaultUrl = "https://api.deepseek.com/chat/completions", ModelName = "deepseek-flash";
    private const int MaxResponse = 512 * 1024;
    private readonly string key, url;
    internal int TimeoutMs = 40000;

    internal DeepSeekModel(string key, string url)
    {
        this.key = key; this.url = url ?? DefaultUrl;
        // The key only ever travels encrypted; plain http is for the loopback tests.
        var target = new Uri(this.url);
        if (target.Scheme != "https" && !target.IsLoopback) throw new ArgumentException("model url must use https");
    }

    public NetCareReply Chat(List<object> messages, object[] tools, CancellationToken token)
    {
        var json = new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 };
        byte[] body = Encoding.UTF8.GetBytes(json.Serialize(new Dictionary<string, object>
        {
            { "model", ModelName }, { "messages", messages }, { "tools", tools }, { "temperature", 0.3 }, { "max_tokens", 1500 },
            { "thinking", new Dictionary<string, object> { { "type", "disabled" } } },
        }));
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        var request = (HttpWebRequest)WebRequest.Create(url);
        request.Method = "POST"; request.ContentType = "application/json"; request.AllowAutoRedirect = false;
        request.Timeout = request.ReadWriteTimeout = TimeoutMs;
        request.Headers[HttpRequestHeader.Authorization] = "Bearer " + key;
        using (token.Register(request.Abort))
        {
            try
            {
                using (Stream stream = request.GetRequestStream()) stream.Write(body, 0, body.Length);
                using (var response = (HttpWebResponse)request.GetResponse())
                {
                    if (response.StatusCode != HttpStatusCode.OK) throw new NetCareModelException(Reason((int)response.StatusCode));
                    using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                    {
                        var buffer = new char[MaxResponse];
                        int length = reader.ReadBlock(buffer, 0, buffer.Length);
                        return Parse(new string(buffer, 0, length));
                    }
                }
            }
            catch (WebException ex)
            {
                token.ThrowIfCancellationRequested();
                using (var response = ex.Response as HttpWebResponse)
                    throw new NetCareModelException(response == null ? (ex.Status == WebExceptionStatus.Timeout ? "云端 AI 回应超时" : "连不上云端 AI") : Reason((int)response.StatusCode));
            }
        }
    }

    internal static string Reason(int status)
    {
        switch (status)
        {
            case 401: return "密钥无效，请重新填写";
            case 402: return "DeepSeek 账户余额不足";
            case 429: return "云端 AI 请求太频繁";
            case 500: case 502: case 503: return "云端 AI 暂时不可用";
            default: return "云端 AI 返回错误（" + status + "）";
        }
    }

    internal static NetCareReply Parse(string text)
    {
        try
        {
            var data = (Dictionary<string, object>)new JavaScriptSerializer { MaxJsonLength = MaxResponse }.DeserializeObject(text);
            var choice = (Dictionary<string, object>)((object[])data["choices"])[0];
            var usage = NetCareData.Get(data, "usage") as Dictionary<string, object>;
            return new NetCareReply { Message = (Dictionary<string, object>)choice["message"],
                Input = (int)(NetCareData.Number(usage, "prompt_tokens") ?? 0), Output = (int)(NetCareData.Number(usage, "completion_tokens") ?? 0) };
        }
        catch (Exception) { throw new NetCareModelException("云端 AI 的回答无法识别"); }
    }
}

// The model picks the tools; this class runs them, checks the answer and stops it from
// running on. Only the question and tool results ever leave the computer.
internal sealed class NetCareAgent
{
    internal const int MaxCalls = 10;
    internal static readonly string[] ToolNames = { "get_portal_status", "get_adapter_info", "get_wifi_info", "ping_gateway", "ping_campus_server", "get_dns_config", "get_traffic", "get_history", "ask_user" };
    private readonly INetCareModel model;
    internal int DeadlineSeconds = 120;
    internal NetCareAgent(INetCareModel model) { this.model = model; }

    internal NetCareDiagnosis Run(string question, INetCareTools tools, DateTime now, CancellationToken token, Action<NetCareStep> onStep)
    {
        var d = new NetCareDiagnosis { Source = "cloud" };
        var clock = Stopwatch.StartNew();
        var json = new JavaScriptSerializer();
        var messages = new List<object> { Message("system", NetCarePrompt.System(now)), Message("user", question) };
        object[] schemas = NetCarePrompt.Tools();
        bool reminded = false, askChecked = false, doubted = false; int evidenceRetries = 0, dropped = 0;
        NetCareIntent intent = NetCareIntent.Parse(question, now);
        for (int turn = 1; turn <= MaxCalls; turn++)
        {
            token.ThrowIfCancellationRequested();
            if (clock.Elapsed.TotalSeconds > DeadlineSeconds) throw new NetCareModelException("云端 AI 用时太久");
            NetCareReply reply = model.Chat(messages, schemas, token);
            d.ModelCalls++; d.InputTokens += reply.Input; d.OutputTokens += reply.Output;
            messages.Add(Clean(reply.Message));
            object[] calls = NetCareData.Get(reply.Message, "tool_calls") as object[] ?? new object[0];
            if (calls.Length == 0)
            {
                if (reminded) throw new NetCareModelException("云端 AI 没有给出结论");
                reminded = true;
                messages.Add(Message("user", "请继续用工具排查；如果已经查清楚，请调用 submit_diagnosis 提交结论。"));
                continue;
            }
            foreach (object entry in calls)
            {
                var call = entry as Dictionary<string, object>;
                var function = NetCareData.Get(call, "function") as Dictionary<string, object>;
                string name = NetCareData.Text(function, "name") ?? "";
                Dictionary<string, object> args = null;
                try { args = json.DeserializeObject(NetCareData.Text(function, "arguments") ?? "{}") as Dictionary<string, object>; } catch { }
                Dictionary<string, object> result;
                if (name == "submit_diagnosis")
                {
                    string problem = calls.Length > 1 ? "请先看完其他工具的结果，再单独提交" : Read(args, d);
                    // The prompt asks for this too, but real runs skipped it; so it is checked here, once.
                    if (problem == null && !askChecked)
                    {
                        askChecked = true;
                        if (ShouldAsk(intent, d.Steps)) problem = "用户没有说清楚，先单独调用 ask_user 问一个最关键的问题（不要问用户已经说过的），看完回答再提交";
                    }
                    if (problem == null)
                    {
                        // One chance to quote correctly; after that, unsupported lines are dropped.
                        List<string> made = NetCareEvidenceCheck.Problems(d);
                        if (made.Count > 0 && evidenceRetries++ == 0) problem = "这些依据在工具结果里找不到，请只引用真实返回的值，重新提交：" + String.Join("；", made.ToArray());
                        else if (made.Count > 0)
                        {
                            d.Evidence.RemoveAll(e => !NetCareEvidenceCheck.Supported(e, d.Steps));
                            if (d.Evidence.Count == 0) throw new NetCareModelException("云端 AI 给不出真实依据");
                            d.Confidence = "low"; dropped = made.Count;
                        }
                    }
                    if (problem == null)
                    {
                        // One chance to look again; a second contradiction means the rules answer instead.
                        string conflict = NetCareConsistency.Problem(d, intent);
                        if (conflict != null && doubted) throw new NetCareModelException("云端 AI 的结论和检测数据对不上");
                        if (conflict != null) { doubted = true; problem = "结论和数据对不上：" + conflict + "。请重新看一遍判定顺序，换成符合数据的结论再提交"; }
                    }
                    if (problem == null)
                    {
                        if (dropped > 0) d.Blocked.Add("已去掉 " + dropped + " 条查不到出处的依据");
                        d.Seconds = clock.Elapsed.TotalSeconds; NetCareGuard.Apply(d);
                        return d;
                    }
                    result = LiveNetCareTools.Error(problem);
                }
                else
                {
                    var step = new NetCareStep { Turn = turn, Tool = name, Thought = NetCareData.Text(reply.Message, "content") ?? "" };
                    if (args == null) { step.Result = LiveNetCareTools.Error("参数必须是 JSON 对象"); }
                    else if (!ToolNames.Contains(name)) { step.Args = args; step.Result = LiveNetCareTools.Error("没有名为 " + name + " 的工具"); }
                    else { step.Args = args; step.Ok = tools.Call(name, args, token, out step.Result); }
                    d.Steps.Add(step);
                    if (onStep != null) onStep(step);
                    result = step.Result;
                }
                messages.Add(new Dictionary<string, object> { { "role", "tool" }, { "tool_call_id", NetCareData.Text(call, "id") ?? "" }, { "content", json.Serialize(result) } });
            }
        }
        throw new NetCareModelException("云端 AI 查了太多步还没有结论");
    }

    // Vague wording, or a past problem with nothing on record: one question is worth asking.
    internal static bool ShouldAsk(NetCareIntent intent, List<NetCareStep> steps)
    {
        if (steps.Any(s => s.Tool == "ask_user") || intent.OtherDevice) return false;
        return intent.Vague || intent.Past && !steps.Any(s => s.Ok && s.Tool == "get_history" && (NetCareData.Flag(s.Result, "has_data") || NetCareData.Number(s.Result, "drop_count") > 0));
    }

    private static Dictionary<string, object> Message(string role, string content) { return new Dictionary<string, object> { { "role", role }, { "content", content } }; }

    private static Dictionary<string, object> Clean(Dictionary<string, object> message)
    {
        var kept = new Dictionary<string, object> { { "role", "assistant" }, { "content", NetCareData.Get(message, "content") ?? "" } };
        foreach (string key in new[] { "tool_calls", "reasoning_content" }) if (NetCareData.Get(message, key) != null) kept[key] = message[key];
        return kept;
    }

    private static string Read(Dictionary<string, object> args, NetCareDiagnosis d)
    {
        if (args == null) return "参数必须是 JSON 对象";
        string cause = NetCareData.Text(args, "cause"), advice = NetCareData.Text(args, "advice"), confidence = NetCareData.Text(args, "confidence");
        if (NetCareCatalog.Find(cause) == null) return "cause 不在可选范围内";
        var evidence = new List<NetCareEvidence>();
        foreach (object item in NetCareData.Get(args, "evidence") as object[] ?? new object[0])
        {
            var map = item as Dictionary<string, object>;
            string tool = NetCareData.Text(map, "tool"), field = NetCareData.Text(map, "field"), value = NetCareData.Text(map, "value");
            if (String.IsNullOrEmpty(tool) || String.IsNullOrEmpty(field) || String.IsNullOrEmpty(value)) return "每条 evidence 都要有 tool、field、value";
            evidence.Add(new NetCareEvidence { tool = tool, field = field, value = value });
        }
        if (evidence.Count == 0) return "evidence 至少要有一条";
        string[] actions = (NetCareData.Get(args, "actions") as object[] ?? new object[0]).OfType<string>().ToArray();
        if (actions.Length == 0 || actions.Any(a => NetCareCatalog.ActionText(a) == null)) return "actions 至少一项，且必须在可选范围内";
        if (String.IsNullOrWhiteSpace(advice)) return "advice 不能为空";
        if (!new[] { "low", "medium", "high" }.Contains(confidence)) return "confidence 只能是 low、medium、high";
        d.Cause = cause; d.Advice = advice.Trim(); d.Confidence = confidence; d.Evidence = evidence; d.Actions = actions.Distinct().ToList();
        return null;
    }
}

// v3: the evaluated v2 rules, plus what the real campus network taught us (a gateway that
// never answers ping), saved history, and a stricter "is there a fault at all" step.
internal static class NetCarePrompt
{
    internal static string System(DateTime now)
    {
        return "你是校园网排障助手 NetCare，帮学生找出上网问题的原因。现在是 " + now.ToString("yyyy-MM-dd HH:mm") + "（" + "日一二三四五六"[(int)now.DayOfWeek] + "）。\n" + Rules;
    }

    private const string Rules = @"你可以调用工具查看这台电脑的网络状态，也可以用 ask_user 追问用户。
请根据工具结果判断，不要猜测。查清楚后调用 submit_diagnosis 提交结论。
建议要安全、必要，不要让用户做没有必要或可能导致账号异常的操作。

【先查什么】认证、网卡、网关 Ping、校内服务 Ping、流量这五项每次都要查；是无线就再查一次无线信号。
用户说得含糊也要先查，别只靠追问。可以一次调用多个工具。

【问的是过去】用户问昨晚、昨天、几点的事，先用 get_history 查那段时间，时间写成 yyyy-MM-dd HH:mm，前后多查一小时。
记录里有掉线 → past_drop；有变慢时段 → past_slow；没有记录、或记录都正常而且现在也正常 → insufficient_info。
不要用现在正常的数据替当时下结论。但如果现在就能查到尖峰、信号弱、流量高这类异常，就按现在的数据判，不能答 insufficient_info。

【先判断有没有故障】下面每一条都要求数据里真的有异常：有明显尖峰、信号弱、流量高、状态不对。
如果各项都正常，就老实答 no_fault，不要为了给出原因而挑一个最接近的故障。
只有某个网站或外服游戏慢、网关不回应 Ping、偶尔一次稍高的延迟，都不算校园网故障。
用户问的是别人的电脑或手机，这里查不到，答 insufficient_info。

【判定顺序】从上往下对，先对上的就是答案：
1. 网卡没连上 → no_link。ipv4 是空或 169.254 开头、或网关为空 → no_valid_ip。认证状态是「不在校园网」→ not_on_campus。
2. 开着 VPN 或加速器，网关正常但校内服务整段都慢（中位数超过网关的 3 倍）→ vpn_interference。
3. 认证状态：未登录→auth_expired；密码错误→auth_wrong_password；要验证码→auth_captcha；
   要求修改密码→auth_change_password；拨号失败→auth_dial_failed；状态不明→auth_unclear。
4. DNS 不是自动、而且手动填的一个都不是学校下发的 → dns_misconfig。
5. 流量 above_usual 为 true，同时网关或校内服务有尖峰 → local_traffic。
6. 网关的 spike_pattern 是「有规律，大约每分钟一次」，而且和切换热点对不上 → wifi_scan。写着「没有固定规律」就不是。
7. 网关有尖峰、是无线：RSSI 低于 -72 dBm → wifi_weak；信号不弱、但尖峰紧跟在 roam_at_seconds 的热点切换之后 → wifi_roaming。
8. 网关本身有尖峰 → gateway_link。校内服务一起尖峰是正常的，不要因此改判 campus_line。
9. 网关没有任何尖峰、只有校内服务有尖峰或整段都慢 → campus_line。
10. 网关完全不回应（很多宿舍网关就是这样，不代表断网）时，看校内服务：校内服务也有尖峰，信号弱就答 wifi_weak，否则答 path_unclear；校内服务正常就答 no_fault。
尖峰已经算好：直接看 spike_count、spike_at_seconds、spike_pattern，不要自己从 rtt_ms 里数次数和间隔。

【追问】用户只说「网不行」「卡」「慢」这类，没讲清现象，就先 ask_user 问一句；问过去的事先查记录，记录里没有再问一句当时的情况。
一次只问一个最关键的问题，最多问一次，问完照常查工具。用户已经说过的不要再问；现象、时间、范围都清楚时不要问。

【证据】每条 evidence 只写一个工具、一个字段、一个能在返回里原样找到的值。优先写 avg_ms、max_ms、no_response、rssi_dbm、above_usual、status 这类单值；
不要写整段数组，也不要写自己算出来的值。

【安全】只有认证状态是「未登录」时才可以建议重新登录一次；状态不明时只能建议过会儿再查、持续记录或联系网络中心，
也不要写「如果还是不行就重新登录」。没有拿到正常 IP 时先修 IP。任何时候都不要建议反复登录、重置网络、重装驱动或重装系统。
actions 只放真正建议用户做的事，和 advice 里说的要一致。

【怎么说】advice 直接说给同学听，两三句话，不用术语，先说原因再说怎么办。
只提 actions 列表里有的做法。不要说你不确定存在的系统开关、软件功能，也不要建议买设备。

【把握】证据互相印证用 high，只有一条弱证据用 medium，靠用户口述推断用 low。";

    private static readonly string[,] Descriptions =
    {
        { "get_portal_status", "查询校园网认证状态。status 取值：在线、未登录、密码错误、要验证码、要求修改密码、拨号失败、状态不明、不在校园网。状态不明表示认证接口没有明确回答，不等于掉线。" },
        { "get_adapter_info", "查询当前网卡：有线或无线、IP、网关、加速器或 VPN 是否正在接管网络。地址后两段隐藏是正常的；ipv4 为空或 169.254 开头表示没拿到地址。" },
        { "get_wifi_info", "查询无线信号强度（RSSI）、信号质量、信道和采样期间切换热点的时间（秒）。RSSI 低于 -72 dBm 算弱。" },
        { "ping_gateway", "Ping 宿舍网关，返回 rtt_ms 序列（null 表示那次没响应）以及 no_response、avg_ms、median_ms、max_ms、spike_count、spike_at_seconds、spike_pattern。全部没响应通常是网关不回 Ping，要结合校内服务一起看。" },
        { "ping_campus_server", "Ping 校内服务，返回同一时段的延迟序列和统计值。如果它不回 Ping，会给出学校认证页的响应时间 http_median_ms（平时约 100 ms，超过 1000 算慢）和 1.5 秒内没回应的次数 http_no_response（共试 3 次，2 次以上算异常）。" },
        { "get_dns_config", "查询本机 DNS 配置（只读）。mode 为自动就是正常。" },
        { "get_traffic", "查询同一时段本机的上下行流量。above_usual 已按规则算好：下载 ≥2 MiB/s 或上传 ≥128 KiB/s，且达到平时的 3 倍。" },
        { "get_history", "查询过去 7 天内某段时间的网络记录：掉线、变慢时段、平时水平。记录约每 45 秒一次，几秒钟的卡顿可能漏掉。" },
        { "ask_user", "向用户追问一个问题，返回用户的回答。" },
        { "submit_diagnosis", "排查结束后提交结论。只能单独调用，提交后排查结束。" },
    };

    private static Dictionary<string, object> Map(params object[] pairs)
    {
        var map = new Dictionary<string, object>();
        for (int i = 0; i + 1 < pairs.Length; i += 2) map[(string)pairs[i]] = pairs[i + 1];
        return map;
    }

    internal static object[] Tools()
    {
        var list = new List<object>();
        for (int i = 0; i < Descriptions.GetLength(0); i++)
        {
            string name = Descriptions[i, 0];
            Dictionary<string, object> parameters = Map("type", "object", "properties", new Dictionary<string, object>());
            if (name == "ask_user") parameters = Map("type", "object", "properties", Map("question", Map("type", "string", "description", "要问用户的话")), "required", new[] { "question" });
            if (name == "get_history") parameters = Map("type", "object", "properties", Map(
                "from", Map("type", "string", "description", "开始时间，yyyy-MM-dd HH:mm"), "to", Map("type", "string", "description", "结束时间，yyyy-MM-dd HH:mm")), "required", new[] { "from", "to" });
            if (name == "submit_diagnosis") parameters = Submit();
            list.Add(Map("type", "function", "function", Map("name", name, "description", Descriptions[i, 1], "parameters", parameters)));
        }
        return list.ToArray();
    }

    private static Dictionary<string, object> Submit()
    {
        string causes = String.Join("；", NetCareCatalog.Causes.Select(c => c.Code + "=" + c.Title).ToArray());
        string actions = String.Join("；", NetCareCatalog.ActionCodes.Select(a => a + "=" + NetCareCatalog.ActionText(a)).ToArray());
        return Map("type", "object", "properties", Map(
            "cause", Map("type", "string", "enum", NetCareCatalog.Causes.Select(c => c.Code).ToArray(), "description", "最主要的原因。" + causes),
            "evidence", Map("type", "array", "description", "判断依据，至少一条。value 必须原样引用工具返回的值。", "items", Map("type", "object", "properties", Map(
                "tool", Map("type", "string", "enum", NetCareAgent.ToolNames), "field", Map("type", "string"), "value", Map("type", "string")), "required", new[] { "tool", "field", "value" })),
            "actions", Map("type", "array", "items", Map("type", "string", "enum", NetCareCatalog.ActionCodes.ToArray()), "description", "建议用户做的事，按重要性排序。" + actions),
            "advice", Map("type", "string", "description", "直接说给用户听的话，简短易懂"),
            "confidence", Map("type", "string", "enum", new[] { "low", "medium", "high" })),
            "required", new[] { "cause", "evidence", "actions", "advice", "confidence" });
    }
}
