using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

// One authentication drop: from the confirmed "认证会话失效" to the next confirmed
// "在线". A drop whose end was not seen (sleep, monitor stopped) keeps endUnknown,
// so it still counts as a drop but not towards recovery times.
internal sealed class OutageRecord
{
    public long startUtc { get; set; }
    public long endUtc { get; set; }
    public bool autoRecovered { get; set; }
    public bool endUnknown { get; set; }
}

// Kept on this machine only, written by the background monitor (a single process,
// guarded by its own mutex) and read by the window.
internal sealed class OutageHistory
{
    internal const int KeepDays = 90, KeepRecords = 2000;
    private readonly string path;
    private readonly List<OutageRecord> records;
    private OutageRecord open;
    private bool openAuto;

    public OutageHistory(string path)
    {
        this.path = path;
        records = Load(path);
        // A drop left open by an earlier run ended while nobody was watching.
        bool changed = false;
        foreach (OutageRecord record in records)
            if (record.endUtc == 0 && !record.endUnknown) { record.endUnknown = true; record.endUtc = record.startUtc; changed = true; }
        if (changed) Save();
    }

    public bool InOutage { get { return open != null; } }
    internal IList<OutageRecord> Records { get { return records; } }

    public void Begin(DateTime utc)
    {
        if (open != null) return;
        open = new OutageRecord { startUtc = utc.Ticks };
        openAuto = false;
        records.Add(open);
        Prune(utc);
        Save();
    }

    // The monitor's own login succeeded; the drop ends at the next confirmed "在线".
    public void MarkAutoRecovery() { if (open != null) openAuto = true; }

    public void End(DateTime utc)
    {
        if (open == null) return;
        open.endUtc = Math.Max(open.startUtc, utc.Ticks);
        open.autoRecovered = openAuto;
        open = null;
        Save();
    }

    // Sleep or shutdown: the gap would be counted as outage time otherwise.
    public void Abandon()
    {
        if (open == null) return;
        open.endUnknown = true;
        open.endUtc = open.startUtc;
        open = null;
        Save();
    }

    private void Prune(DateTime utc)
    {
        long oldest = utc.AddDays(-KeepDays).Ticks;
        records.RemoveAll(r => r != open && r.startUtc < oldest);
        if (records.Count > KeepRecords) records.RemoveRange(0, records.Count - KeepRecords);
    }

    private void Save()
    {
        try { AtomicFile.Write(path, new JavaScriptSerializer().Serialize(records)); }
        catch (Exception ex) { AppLog.Write("掉线记录无法保存：" + ex.Message); }
    }

    public static List<OutageRecord> Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return new List<OutageRecord>();
            var list = new JavaScriptSerializer().Deserialize<List<OutageRecord>>(File.ReadAllText(path, Encoding.UTF8));
            if (list == null) return new List<OutageRecord>();
            list.RemoveAll(r => r == null || r.startUtc <= 0 || r.startUtc > DateTime.MaxValue.Ticks || r.endUtc < 0 || r.endUtc > DateTime.MaxValue.Ticks);
            return list.OrderBy(r => r.startUtc).ToList();
        }
        catch { return new List<OutageRecord>(); }
    }
}

internal sealed class OutageSummary
{
    internal const int WindowDays = 28;
    public int Today, Week, Window, AutoRecovered;
    public double AverageSeconds = -1, LongestSeconds = -1;
    // Rows are Monday..Sunday, columns are local hours.
    public readonly int[,] Heat = new int[7, 24];
    public int HeatMax;
    public int PeakHour = -1, PeakHourCount;
    public string Headline;

    internal static readonly string[] DayNames = { "周一", "周二", "周三", "周四", "周五", "周六", "周日" };

    internal static int Row(DayOfWeek day) { return ((int)day + 6) % 7; }

    public static OutageSummary From(IEnumerable<OutageRecord> records, DateTime nowLocal)
    {
        var summary = new OutageSummary();
        DateTime today = nowLocal.Date;
        DateTime weekStart = today.AddDays(-6), windowStart = today.AddDays(-(WindowDays - 1));
        var durations = new List<double>();
        var hours = new int[24];
        foreach (OutageRecord record in records ?? Enumerable.Empty<OutageRecord>())
        {
            DateTime start = new DateTime(record.startUtc, DateTimeKind.Utc).ToLocalTime();
            if (start < windowStart || start > nowLocal.AddMinutes(5)) continue;
            summary.Window++;
            if (start >= weekStart) summary.Week++;
            if (start.Date == today) summary.Today++;
            int row = Row(start.DayOfWeek), hour = start.Hour;
            summary.Heat[row, hour]++;
            hours[hour]++;
            summary.HeatMax = Math.Max(summary.HeatMax, summary.Heat[row, hour]);
            if (record.endUnknown || record.endUtc == 0) continue;
            if (record.autoRecovered) summary.AutoRecovered++;
            durations.Add(TimeSpan.FromTicks(record.endUtc - record.startUtc).TotalSeconds);
        }
        if (durations.Count > 0) { summary.AverageSeconds = durations.Average(); summary.LongestSeconds = durations.Max(); }
        for (int h = 0; h < 24; h++)
            if (hours[h] > summary.PeakHourCount) { summary.PeakHourCount = hours[h]; summary.PeakHour = h; }

        if (summary.Window == 0) summary.Headline = "近 4 周没有检测到认证掉线。";
        else if (summary.PeakHourCount >= 3 && summary.PeakHourCount * 3 >= summary.Window)
            summary.Headline = "近 4 周掉线 " + summary.Window + " 次，多发生在每天 " + summary.PeakHour.ToString("00") + ":00–" +
                ((summary.PeakHour + 1) % 24).ToString("00") + ":00，共 " + summary.PeakHourCount + " 次。可以留意这个时段，或反映给网络中心。";
        else summary.Headline = "近 4 周掉线 " + summary.Window + " 次，没有明显集中的时段。";
        return summary;
    }

    internal static string Duration(double seconds)
    {
        if (seconds < 0) return "—";
        long total = (long)Math.Round(seconds);
        if (total < 60) return total + " 秒";
        if (total < 3600) return (total / 60) + " 分 " + (total % 60).ToString("00") + " 秒";
        return (total / 3600) + " 小时 " + (total % 3600 / 60).ToString("00") + " 分";
    }
}
