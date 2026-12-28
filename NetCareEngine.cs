using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

// Chooses between the cloud model and local rules, and always ends with an answer.
internal sealed class NetCareEngine
{
    internal Func<NetCareSources> Sources = delegate { return new NetCareSources(); };
    internal Func<string, INetCareModel> Model = delegate(string key) { return new DeepSeekModel(key, null); };

    // Without a sign-in there is no internet, so the cloud is only asked when it can be
    // reached and could know more than the rules do.
    internal static string LocalReason(string status, bool past)
    {
        switch (status)
        {
            case "在线": case "状态不明": return null;
            case "不在校园网": return past ? null : "没有连校园网";
            default: return "还没登录校园网，连不上云端 AI";
        }
    }

    internal NetCareDiagnosis Run(string question, string key, CancellationToken token, Action<NetCareStep> onStep)
    {
        var clock = Stopwatch.StartNew();
        NetCareSources sources = Sources();
        var tools = new LiveNetCareTools(sources);
        DateTime now = sources.Now();
        NetCareDiagnosis d = null;
        string fallback = "";
        int input = 0, output = 0, calls = 0;
        if (!String.IsNullOrEmpty(key))
        {
            Dictionary<string, object> portal;
            tools.Call("get_portal_status", null, token, out portal);
            fallback = LocalReason(NetCareData.Text(portal, "status"), NetCareIntent.Parse(question, now).Past) ?? "";
            if (fallback.Length == 0)
            {
                var counting = new CountingModel(Model(key));
                try { d = new NetCareAgent(counting).Run(question, tools, now, token, onStep); }
                catch (OperationCanceledException) { throw; }
                catch (NetCareModelException ex) { fallback = ex.Message; }
                catch (Exception ex) { AppLog.Write("NetCare 云端诊断异常：" + ex.GetType().Name); fallback = "云端 AI 没有完成"; }
                input = counting.Input; output = counting.Output; calls = counting.Calls;
            }
        }
        if (d == null)
        {
            // The checks already made are cached, so falling back costs almost no extra time.
            d = NetCareLocal.Diagnose(question, tools, now, token, onStep);
            d.Fallback = fallback; d.InputTokens = input; d.OutputTokens = output; d.ModelCalls = calls;
        }
        d.Seconds = clock.Elapsed.TotalSeconds;
        return d;
    }

    // A failed cloud attempt may still have cost tokens; they are counted either way.
    private sealed class CountingModel : INetCareModel
    {
        private readonly INetCareModel inner; internal int Input, Output, Calls;
        internal CountingModel(INetCareModel inner) { this.inner = inner; }
        public NetCareReply Chat(List<object> messages, object[] tools, CancellationToken token)
        {
            NetCareReply reply = inner.Chat(messages, tools, token);
            Calls++; Input += reply.Input; Output += reply.Output;
            return reply;
        }
    }
}

public sealed class NetCareRecordStep
{
    public string tool { get; set; }
    public bool ok { get; set; }
    public Dictionary<string, object> args { get; set; }
    public Dictionary<string, object> result { get; set; }
}

public sealed class NetCareRecord
{
    public string id { get; set; }
    public long utc { get; set; }
    public string question { get; set; }
    public string trigger { get; set; }      // user | auto
    public string source { get; set; }       // local | cloud
    public string cause { get; set; }
    public string title { get; set; }
    public string advice { get; set; }
    public string confidence { get; set; }
    public List<string> evidence { get; set; }
    public List<string> actions { get; set; }
    public List<string> blocked { get; set; }
    public string fallback { get; set; }
    public double seconds { get; set; }
    public int inputTokens { get; set; }
    public int outputTokens { get; set; }
    public string repair { get; set; }       // what the user chose to run, and how the recheck went
    public string feedback { get; set; }     // solved | unsolved | wrong
    public string reason { get; set; }       // what it really was, in the person's own words
    public string version { get; set; }
    public List<NetCareRecordStep> steps { get; set; }   // the readings, so a real case can be replayed as a test question

    internal static NetCareRecord From(NetCareDiagnosis d, string question, string trigger, DateTime utc)
    {
        return new NetCareRecord
        {
            id = Guid.NewGuid().ToString("N"), utc = utc.Ticks, question = question, trigger = trigger, source = d.Source, cause = d.Cause, title = d.Title, advice = d.Advice,
            confidence = d.Confidence, evidence = d.Evidence.Select(NetCareText.Evidence).ToList(), actions = d.Actions.ToList(), blocked = d.Blocked.ToList(), fallback = d.Fallback,
            seconds = Math.Round(d.Seconds, 1), inputTokens = d.InputTokens, outputTokens = d.OutputTokens,
            version = typeof(NetCareRecord).Assembly.GetName().Version.ToString(3),
            steps = d.Steps.Select(s => new NetCareRecordStep { tool = s.Tool, ok = s.Ok, args = new Dictionary<string, object>(s.Args), result = s.Result }).ToList(),
        };
    }
}

// Diagnoses stay on this computer. Written by the window and by the background monitor.
internal static class NetCareStore
{
    internal const int Keep = 200;
    internal static string FilePath { get { return Path.Combine(AppPaths.Data, "netcare-history.json"); } }

    internal static List<NetCareRecord> Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return new List<NetCareRecord>();
            var list = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 }.Deserialize<List<NetCareRecord>>(File.ReadAllText(FilePath, Encoding.UTF8)) ?? new List<NetCareRecord>();
            list.RemoveAll(r => r == null || r.utc <= 0 || r.utc > DateTime.MaxValue.Ticks || String.IsNullOrEmpty(r.id));
            return list;
        }
        catch { return new List<NetCareRecord>(); }
    }

    internal static void Add(NetCareRecord record) { Change(delegate(List<NetCareRecord> list) { list.Add(record); }); }
    internal static void Update(string id, Action<NetCareRecord> change)
    {
        Change(delegate(List<NetCareRecord> list) { NetCareRecord found = list.FirstOrDefault(r => r.id == id); if (found != null) change(found); });
    }
    internal static void Clear() { Change(delegate(List<NetCareRecord> list) { list.Clear(); }); }

    private static void Change(Action<List<NetCareRecord>> change)
    {
        try
        {
            using (var mutex = new Mutex(false, RuntimeNames.Name("NetCareStore")))
            {
                bool owned = false;
                try
                {
                    try { owned = mutex.WaitOne(3000); } catch (AbandonedMutexException) { owned = true; }
                    if (!owned) return;
                    List<NetCareRecord> list = Load();
                    change(list);
                    if (list.Count > Keep) list.RemoveRange(0, list.Count - Keep);
                    Directory.CreateDirectory(AppPaths.Data);
                    AtomicFile.Write(FilePath, new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 }.Serialize(list));
                }
                finally { if (owned) mutex.ReleaseMutex(); }
            }
        }
        catch (Exception ex) { AppLog.Write("NetCare 记录无法保存：" + ex.Message); }
    }

    // One file a classmate can send. Everything in it was already masked when it was measured;
    // the accelerator's name is dropped too, since nobody needs it to judge a diagnosis.
    internal static string Export(IList<NetCareRecord> list)
    {
        var json = new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 };
        var copy = json.Deserialize<List<NetCareRecord>>(json.Serialize(list));
        foreach (NetCareRecord r in copy)
        {
            string name = null;
            foreach (NetCareRecordStep s in r.steps ?? new List<NetCareRecordStep>())
                if (s.result != null && s.result.ContainsKey("vpn_name") && s.result["vpn_name"] != null) { name = s.result["vpn_name"].ToString(); s.result["vpn_name"] = "已隐藏"; }
            if (!String.IsNullOrEmpty(name) && r.evidence != null) r.evidence = r.evidence.Select(e => e.Replace(name, "已隐藏")).ToList();
            if (!String.IsNullOrEmpty(name) && r.advice != null) r.advice = r.advice.Replace(name, "已隐藏");
        }
        return json.Serialize(new Dictionary<string, object> { { "format", "netcare-feedback-1" }, { "exported", DateTime.Now.ToString("yyyy-MM-dd HH:mm") }, { "records", copy } });
    }

    internal static string Summary(IList<NetCareRecord> list)
    {
        int asked = list.Count(r => r.trigger != "auto"), solved = list.Count(r => r.feedback == "solved"), rated = list.Count(r => !String.IsNullOrEmpty(r.feedback));
        if (list.Count == 0) return "还没有诊断记录。";
        return "共诊断 " + list.Count + " 次（其中主动发现 " + (list.Count - asked) + " 次）" + (rated == 0 ? "，还没有反馈。" : "，" + rated + " 次有反馈，" + solved + " 次解决了问题。");
    }
}

internal sealed class NetCareAlert
{
    internal string Kind, Question;
    internal int Count;
    internal DateTime From, To;
}

// Watches the background checks and speaks up only when something is clearly worse than
// this computer's own normal, and only once in a while.
internal sealed class NetCareWatch
{
    internal const int Needed = 3, BaselineMin = 20;
    internal static readonly TimeSpan Quiet = TimeSpan.FromHours(2), Together = TimeSpan.FromMinutes(6);
    private readonly Queue<double> usual = new Queue<double>();
    private readonly List<QualitySample> slow = new List<QualitySample>();
    private readonly List<DateTime> drops = new List<DateTime>();
    private readonly Dictionary<string, DateTime> told = new Dictionary<string, DateTime>();
    private string lastState;

    internal void Seed(IEnumerable<QualitySample> samples)
    {
        foreach (QualitySample s in samples) if (s.State == QualitySample.Ok && s.PortalMs >= 0) Learn(s.PortalMs);
    }
    private void Learn(double ms) { usual.Enqueue(ms); if (usual.Count > 400) usual.Dequeue(); }

    internal NetCareAlert Observe(QualitySample s)
    {
        DateTime at = new DateTime(s.Ticks, DateTimeKind.Utc);
        NetCareAlert alert = null;
        if (s.State == QualitySample.Ok && s.PortalMs >= 0)
        {
            double limit = NetCareHistory.SlowLimit(usual.Count >= BaselineMin ? NetCareData.Median(usual) : null);
            if (usual.Count >= BaselineMin && s.PortalMs >= limit)
            {
                if (slow.Count > 0 && at - new DateTime(slow.Last().Ticks, DateTimeKind.Utc) > Together) slow.Clear();
                slow.Add(s);
                if (slow.Count >= Needed && Allowed("slow", at))
                    alert = new NetCareAlert { Kind = "slow", Count = slow.Count, From = new DateTime(slow[0].Ticks, DateTimeKind.Utc), To = at,
                        Question = "后台发现网络变慢：学校认证页连续 " + slow.Count + " 次响应超过 " + limit.ToString("0") + " 毫秒，网页和游戏可能会卡" };
            }
            else { slow.Clear(); Learn(s.PortalMs); }
        }
        if (s.State == QualitySample.Auth && lastState == QualitySample.Ok)
        {
            drops.Add(at); drops.RemoveAll(t => at - t > TimeSpan.FromHours(1));
            if (drops.Count >= Needed && Allowed("drops", at))
                alert = new NetCareAlert { Kind = "drops", Count = drops.Count, From = drops[0].AddMinutes(-2), To = at, Question = "后台发现 1 小时内掉线 " + drops.Count + " 次" };
        }
        if (s.State == QualitySample.Ok || s.State == QualitySample.Auth) lastState = s.State;
        return alert;
    }

    private bool Allowed(string kind, DateTime at)
    {
        DateTime last;
        if (told.TryGetValue(kind, out last) && at - last < Quiet) return false;
        told[kind] = at;
        return true;
    }

    // A first look with local rules only: no cost, nothing sent anywhere. Null when the
    // problem is already gone, so a passing hiccup does not become a notification.
    internal static NetCareDiagnosis FirstLook(NetCareAlert alert, NetCareSources sources, CancellationToken token)
    {
        sources.Ask = null;
        DateTime now = sources.Now();
        bool dropped = alert.Kind == "drops";
        // The alert says exactly what happened, so its wording is not parsed like a person's question.
        var intent = new NetCareIntent { Past = dropped, From = alert.From.ToLocalTime(), To = now };
        NetCareDiagnosis d = NetCareLocal.Diagnose(alert.Question, new LiveNetCareTools(sources), now, token, null, intent);
        if (dropped && d.Cause == "past_drop")
        {
            d.Headline = "1 小时内掉线 " + alert.Count + " 次";
            d.Advice = "稳连每次掉线后都会自动重连。如果经常这样，把报修报告发给网络中心。";
            d.Actions = new List<string> { "contact_network_center" };
        }
        return d.Cause == "no_fault" || d.Cause == "insufficient_info" || d.Cause == "not_on_campus" ? null : d;
    }
}
