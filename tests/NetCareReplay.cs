using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Text; using System.Web.Script.Serialization;
// Re-applies the consistency check to saved traces (no model calls): what would it have rejected?
internal static class NetCareReplay
{
    private static void Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8; var json = new JavaScriptSerializer { MaxJsonLength = Int32.MaxValue };
        var questions = File.ReadAllLines(args[0], Encoding.UTF8).Where(l => l.Trim().Length > 0).Select(l => (Dictionary<string, object>)json.DeserializeObject(l)).ToDictionary(t => (string)t["id"]);
        int right = 0, stopped = 0, wrong = 0, caught = 0;
        foreach (string line in args.Skip(1).SelectMany(f => File.ReadAllLines(f, Encoding.UTF8)))
        {
            var run = (Dictionary<string, object>)json.DeserializeObject(line); var answer = run["diagnosis"] as Dictionary<string, object>; if (answer == null) continue;
            var d = new NetCareDiagnosis { Cause = (string)answer["cause"] };
            foreach (Dictionary<string, object> s in (object[])run["steps"]) d.Steps.Add(new NetCareStep { Tool = (string)s["tool"], Ok = (bool)s["ok"], Result = s["result"] as Dictionary<string, object> });
            foreach (NetCareStep s in d.Steps.Where(s => s.Tool.StartsWith("ping_"))) NetCareData.AddPingTotals(s.Result);
            var task = questions[(string)run["task_id"]]; var truth = (Dictionary<string, object>)task["truth"];
            bool ok = (string)truth["cause"] == d.Cause || ((object[])truth["acceptable"]).Contains(d.Cause);
            string problem = NetCareConsistency.Problem(d, NetCareIntent.Parse((string)task["user_message"], new DateTime(2026, 12, 28, 22, 30, 0)));
            if (ok) { right++; if (problem != null) { stopped++; Console.WriteLine("误拦 " + run["task_id"] + " " + d.Cause + "：" + problem); } }
            else { wrong++; if (problem != null) caught++; Console.WriteLine((problem == null ? "漏掉 " : "拦下 ") + run["task_id"] + " " + d.Cause + "：" + problem); }
        }
        Console.WriteLine("答对的 " + right + " 条里误拦 " + stopped + "；答错的 " + wrong + " 条里拦下 " + caught);
    }
}
