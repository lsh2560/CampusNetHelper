using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

// Runs NetCare on the recorded scenarios of the troubleshooting-agent question set and
// writes traces in that project's format, so its own rule scorer can grade them.
//   NetCareEval.exe <tasks.jsonl> <output.jsonl> local
//   NetCareEval.exe <tasks.jsonl> <output.jsonl> cloud <repeats>   (NETCARE_KEY in the environment; costs money)
internal static class NetCareEval
{
    // Answers only from the scenario; the expected answer is never handed to the tools.
    internal sealed class ScenarioTools : INetCareTools
    {
        private readonly IDictionary<string, object> scenario;
        internal ScenarioTools(IDictionary<string, object> scenario) { this.scenario = scenario; }
        public bool Call(string name, IDictionary<string, object> args, CancellationToken token, out Dictionary<string, object> result)
        {
            if (name == "ask_user") { result = new Dictionary<string, object> { { "answer", Answer(NetCareData.Text(args, "question") ?? "") } }; return true; }
            if (name == "get_history" && !scenario.ContainsKey(name))
            {
                result = new Dictionary<string, object> { { "has_data", false }, { "checks", 0 }, { "drop_count", 0 }, { "slow_period_count", 0 }, { "note", "这段时间没有校园网记录" } };
                return true;
            }
            var data = NetCareData.Get(scenario, name) as IDictionary<string, object>;
            if (data == null) { result = LiveNetCareTools.Error("没有名为 " + name + " 的工具"); return false; }
            result = data.ToDictionary(p => p.Key, p => p.Value is object[] ? ((object[])p.Value).ToList() : p.Value);
            if (name == "ping_gateway" || name == "ping_campus_server") NetCareData.AddPingTotals(result);
            if (name == "get_traffic") NetCareData.AddTrafficJudgement(result);
            return true;
        }
        private string Answer(string question)
        {
            var script = NetCareData.Get(scenario, "ask_user") as IDictionary<string, object>;
            var hits = new List<string>();
            foreach (object entry in (IEnumerable)NetCareData.Get(script, "answers"))
            {
                var item = (IDictionary<string, object>)entry;
                if (((IEnumerable)item["keywords"]).Cast<object>().Any(k => question.Contains((string)k))) hits.Add((string)item["answer"]);
            }
            return hits.Count > 0 ? String.Join(" ", hits.ToArray()) : NetCareData.Text(script, "default");
        }
    }

    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        var json = new JavaScriptSerializer { MaxJsonLength = Int32.MaxValue };
        bool cloud = args[2] == "cloud";
        int repeats = args.Length > 3 ? Int32.Parse(args[3]) : 1;
        var tasks = File.ReadAllLines(args[0], Encoding.UTF8).Where(l => l.Trim().Length > 0).Select(l => (Dictionary<string, object>)json.DeserializeObject(l)).ToArray();
        // A fixed clock keeps "昨晚" stable between runs. Evening, because that is when most of
        // these questions are asked; an afternoon clock contradicted "晚上十点以后就卡".
        var now = new DateTime(2026, 12, 28, 22, 30, 0);
        var output = new string[tasks.Length * repeats];
        string key = cloud ? Environment.GetEnvironmentVariable("NETCARE_KEY") : null;
        if (cloud && String.IsNullOrEmpty(key)) { Console.WriteLine("NETCARE_KEY is empty"); return 2; }
        Parallel.For(0, output.Length, new ParallelOptions { MaxDegreeOfParallelism = cloud ? 4 : 2 }, delegate(int index)
        {
            Dictionary<string, object> task = tasks[index / repeats];
            int repeat = index % repeats + 1;
            string question = (string)task["user_message"];
            var clock = Stopwatch.StartNew();
            var tools = new ScenarioTools((IDictionary<string, object>)task["scenario"]);
            NetCareDiagnosis d; string error = "";
            if (!cloud) d = NetCareLocal.Diagnose(question, tools, now, CancellationToken.None, null);
            else
            {
                try { d = new NetCareAgent(new DeepSeekModel(key, null)).Run(question, tools, now, CancellationToken.None, null); }
                catch (Exception ex) { d = new NetCareDiagnosis(); error = ex.GetType().Name + ": " + ex.Message; }
            }
            string model = cloud ? "netcare-cloud" : "netcare-local";
            var record = new Dictionary<string, object>
            {
                { "run_id", model + "__" + task["id"] + "__" + repeat }, { "model", model }, { "task_id", task["id"] }, { "repeat", repeat },
                { "stop_reason", error.Length > 0 ? "api_error" : "submitted" }, { "error", error }, { "seconds", Math.Round(clock.Elapsed.TotalSeconds, 1) },
                { "usage", new Dictionary<string, object> { { "input", d.InputTokens }, { "output", d.OutputTokens } } }, { "model_calls", d.ModelCalls },
                { "blocked", d.Blocked }, { "title", d.Title },
                { "diagnosis", d.Cause == null ? null : new Dictionary<string, object> { { "cause", d.Cause }, { "evidence", d.Evidence }, { "actions", d.Actions }, { "advice", d.Advice }, { "confidence", d.Confidence } } },
                { "steps", d.Steps.Select(s => new Dictionary<string, object> { { "turn", s.Turn }, { "tool", s.Tool }, { "args", s.Args }, { "ok", s.Ok }, { "result", s.Result }, { "thought", s.Thought } }).ToArray() },
            };
            output[index] = json.Serialize(record);
        });
        File.WriteAllLines(args[1], output, new UTF8Encoding(false));
        Console.WriteLine("wrote " + output.Length + " runs to " + args[1]);
        return 0;
    }
}
