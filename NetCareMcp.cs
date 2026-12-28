using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

// Model Context Protocol over stdin/stdout ("CampusNetHelper.exe --mcp"), so AI tools such
// as Claude Code can look at the campus network with NetCare's own checks. Read-only: there
// is no repair, no sign-in and no settings change here, and results are masked as usual.
internal sealed class NetCareMcp
{
    internal static readonly string[] Versions = { "2025-06-18", "2025-03-26", "2024-11-05" };
    private const int MaxLine = 1024 * 1024;
    private readonly Func<NetCareSources> sources;
    private readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = MaxLine };
    private LiveNetCareTools tools;
    private DateTime measured;

    internal NetCareMcp(Func<NetCareSources> sources) { this.sources = sources; }

    internal static int Run()
    {
        var utf8 = new UTF8Encoding(false);
        using (var input = new StreamReader(Console.OpenStandardInput(), utf8))
        using (var output = new StreamWriter(Console.OpenStandardOutput(), utf8) { NewLine = "\n", AutoFlush = true })
            new NetCareMcp(delegate { return new NetCareSources(); }).Serve(input, output);
        return 0;
    }

    // One JSON message per line, until the client closes the pipe.
    internal void Serve(TextReader input, TextWriter output)
    {
        string line;
        while ((line = input.ReadLine()) != null)
        {
            if (line.Trim().Length == 0) continue;
            string reply = Handle(line);
            if (reply != null) output.WriteLine(reply);
        }
    }

    internal string Handle(string line)
    {
        Dictionary<string, object> message = null;
        try { if (line.Length <= MaxLine) message = json.DeserializeObject(line) as Dictionary<string, object>; } catch { }
        if (message == null) return Fail(null, -32700, "消息不是有效的 JSON 对象");
        object id = NetCareData.Get(message, "id");
        string method = NetCareData.Text(message, "method");
        if (!message.ContainsKey("id")) return null;                    // a notification gets no reply
        if (String.IsNullOrEmpty(method)) return Fail(id, -32600, "缺少 method");
        var parameters = NetCareData.Get(message, "params") as Dictionary<string, object> ?? new Dictionary<string, object>();
        try
        {
            switch (method)
            {
                case "initialize":
                    string wanted = NetCareData.Text(parameters, "protocolVersion");
                    return Reply(id, Map("protocolVersion", Versions.Contains(wanted) ? wanted : Versions[0], "capabilities", Map("tools", new Dictionary<string, object>()),
                        "serverInfo", Map("name", "netcare", "title", "稳连 NetCare", "version", typeof(NetCareMcp).Assembly.GetName().Version.ToString(3)),
                        "instructions", SchoolStore.Current.DisplayName + "校园网诊断，只读。想直接要结论用 diagnose；想自己分析就用各个检测工具。宿舍网关通常不回应 Ping，不代表断网。"));
                case "ping": return Reply(id, new Dictionary<string, object>());
                case "tools/list": return Reply(id, Map("tools", List()));
                case "tools/call": return Reply(id, Call(NetCareData.Text(parameters, "name") ?? "", NetCareData.Get(parameters, "arguments") as Dictionary<string, object>));
                default: return Fail(id, -32601, "不支持 " + method);
            }
        }
        catch (Exception ex) { AppLog.Write("NetCare MCP：" + ex.GetType().Name); return Fail(id, -32603, "检测没有完成"); }
    }

    private static object[] List()
    {
        var list = new List<object>();
        foreach (Dictionary<string, object> entry in NetCarePrompt.Tools())
        {
            var function = (Dictionary<string, object>)entry["function"];
            string name = (string)function["name"];
            if (!Offered(name)) continue;
            list.Add(Map("name", name, "description", function["description"], "inputSchema", function["parameters"], "annotations", Map("readOnlyHint", true)));
        }
        list.Add(Map("name", "diagnose", "description", "用 NetCare 的本地规则诊断一次，返回原因、依据和建议，大约 10–15 秒。不会修改任何设置。",
            "inputSchema", Map("type", "object", "properties", Map("question", Map("type", "string", "description", "用户遇到的问题，用原话"))), "annotations", Map("readOnlyHint", true)));
        return list.ToArray();
    }

    // Asking the user is the client's own job; submitting only means something inside NetCare.
    private static bool Offered(string name) { return NetCareAgent.ToolNames.Contains(name) && name != "ask_user"; }

    private Dictionary<string, object> Call(string name, Dictionary<string, object> args)
    {
        // Checks made within a minute share one sampling window, like inside one diagnosis.
        if (tools == null || DateTime.UtcNow - measured > TimeSpan.FromMinutes(1)) { tools = new LiveNetCareTools(sources()); measured = DateTime.UtcNow; }
        Dictionary<string, object> result; bool ok = true;
        if (name == "diagnose")
        {
            string question = NetCareData.Text(args, "question");
            NetCareDiagnosis d = NetCareLocal.Diagnose(String.IsNullOrWhiteSpace(question) ? "检查一下现在的网络有没有问题" : question, new LiveNetCareTools(sources()), sources().Now(), CancellationToken.None, null);
            result = Map("cause", d.Cause, "title", d.Title, "confidence", NetCareCatalog.ConfidenceText(d.Confidence), "evidence", d.Evidence.Select(NetCareText.Evidence).ToArray(),
                "advice", d.Advice, "actions", d.Actions.Select(NetCareCatalog.ActionText).ToArray());
        }
        else if (Offered(name)) ok = tools.Call(name, args, CancellationToken.None, out result);
        else { ok = false; result = LiveNetCareTools.Error("没有名为 " + name + " 的工具"); }
        return Map("content", new object[] { Map("type", "text", "text", json.Serialize(result)) }, "isError", !ok);
    }

    private static Dictionary<string, object> Map(params object[] pairs)
    {
        var map = new Dictionary<string, object>();
        for (int i = 0; i + 1 < pairs.Length; i += 2) map[(string)pairs[i]] = pairs[i + 1];
        return map;
    }
    private string Reply(object id, object result) { return json.Serialize(Map("jsonrpc", "2.0", "id", id, "result", result)); }
    private string Fail(object id, int code, string text) { return json.Serialize(Map("jsonrpc", "2.0", "id", id, "error", Map("code", code, "message", text))); }
}
