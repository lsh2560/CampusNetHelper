using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Text;

// One background check: gateway round trip, how long the campus portal took to
// answer, and what it said. Kept on this machine, one small CSV per day.
internal sealed class QualitySample
{
    public long Ticks;          // UTC
    public int GatewayMs = -1;  // -1: no reply
    public int PortalMs = -1;   // -1: not probed
    public string State;        // ok | auth | unknown | down

    internal const string Ok = "ok", Auth = "auth", Unknown = "unknown", Down = "down";

    internal string ToLine()
    {
        return Ticks.ToString(CultureInfo.InvariantCulture) + "," + GatewayMs.ToString(CultureInfo.InvariantCulture) + "," +
            PortalMs.ToString(CultureInfo.InvariantCulture) + "," + State;
    }

    internal static QualitySample Parse(string line)
    {
        if (String.IsNullOrWhiteSpace(line)) return null;
        string[] parts = line.Trim().Split(',');
        long ticks; int gateway, portal;
        if (parts.Length != 4 || !Int64.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out ticks) ||
            !Int32.TryParse(parts[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out gateway) ||
            !Int32.TryParse(parts[2], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out portal)) return null;
        if (ticks <= 0 || ticks > DateTime.MaxValue.Ticks) return null;
        string state = parts[3];
        if (state != Ok && state != Auth && state != Unknown && state != Down) return null;
        return new QualitySample { Ticks = ticks, GatewayMs = Math.Max(-1, gateway), PortalMs = Math.Max(-1, portal), State = state };
    }
}

internal static class QualityHistory
{
    internal const int KeepDays = 7;

    internal static string FileFor(string folder, DateTime utc)
    {
        return Path.Combine(folder, "quality-" + utc.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".csv");
    }

    // Written only by the background monitor; failures are logged, never thrown.
    public static void Append(string folder, QualitySample sample)
    {
        try
        {
            Directory.CreateDirectory(folder);
            DateTime utc = new DateTime(sample.Ticks, DateTimeKind.Utc);
            string path = FileFor(folder, utc);
            bool fresh = !File.Exists(path);
            File.AppendAllText(path, sample.ToLine() + "\n", new UTF8Encoding(false));
            if (fresh) Prune(folder, utc);
        }
        catch (Exception ex) { AppLog.Write("网络质量记录无法保存：" + ex.Message); }
    }

    internal static void Prune(string folder, DateTime nowUtc)
    {
        string oldest = "quality-" + nowUtc.AddDays(-KeepDays).ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".csv";
        foreach (string file in Directory.GetFiles(folder, "quality-*.csv"))
            if (String.CompareOrdinal(Path.GetFileName(file), oldest) < 0)
                try { File.Delete(file); } catch { }
    }

    public static List<QualitySample> Load(string folder, DateTime fromUtc, DateTime toUtc)
    {
        var list = new List<QualitySample>();
        if (!Directory.Exists(folder)) return list;
        for (DateTime day = fromUtc.Date; day <= toUtc.Date; day = day.AddDays(1))
        {
            string path = FileFor(folder, day);
            if (!File.Exists(path)) continue;
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        QualitySample sample = QualitySample.Parse(line);
                        if (sample != null && sample.Ticks >= fromUtc.Ticks && sample.Ticks <= toUtc.Ticks) list.Add(sample);
                    }
                }
            }
            catch { /* The monitor may be appending; the next refresh reads it. */ }
        }
        return list.OrderBy(s => s.Ticks).ToList();
    }

    // Round trip to the default gateway; -1 when it does not answer within 1 s.
    public static int PingGateway(string gateway)
    {
        IPAddress address;
        if (String.IsNullOrEmpty(gateway) || !IPAddress.TryParse(gateway, out address)) return -1;
        try
        {
            using (var ping = new Ping())
            {
                PingReply reply = ping.Send(address, 1000);
                return reply.Status == IPStatus.Success ? (int)Math.Min(int.MaxValue, reply.RoundtripTime) : -1;
            }
        }
        catch { return -1; }
    }
}

// Quarter-hour buckets over the last 24 hours, for the home page strip.
internal sealed class QualityBucket
{
    public int Samples, Pings, Lost, Bad;
    public int GatewayMedian = -1, PortalAverage = -1;
    public string Level = "none";   // none | good | slow | bad
}

internal sealed class QualitySummary
{
    internal const int Buckets = 96, BucketMinutes = 15;
    internal const int SlowGatewayMs = 40, SlowPortalMs = 2000;
    public readonly QualityBucket[] Slots = new QualityBucket[Buckets];
    public DateTime StartLocal;
    public int Samples, OnlineSamples, Pings, Lost;
    public int GatewayMedian = -1, PortalAverage = -1;
    public double OnlineRate = -1, LossRate = -1;
    // Many campus gateways drop every ping. When none replied in the whole window,
    // silence is not loss: slots are judged by the portal response alone.
    public bool GatewaySilent;
    public string Headline;

    public static QualitySummary From(IList<QualitySample> samples, DateTime nowLocal)
    {
        var s = new QualitySummary();
        // The strip ends with the quarter hour that contains "now".
        DateTime end = new DateTime(nowLocal.Year, nowLocal.Month, nowLocal.Day, nowLocal.Hour, nowLocal.Minute / BucketMinutes * BucketMinutes, 0, nowLocal.Kind).AddMinutes(BucketMinutes);
        s.StartLocal = end.AddMinutes(-Buckets * BucketMinutes);
        var gateways = new List<int>[Buckets];
        var portals = new List<int>[Buckets];
        for (int i = 0; i < Buckets; i++) { s.Slots[i] = new QualityBucket(); gateways[i] = new List<int>(); portals[i] = new List<int>(); }
        var allGateways = new List<int>(); var allPortals = new List<int>();
        foreach (QualitySample sample in samples ?? new List<QualitySample>())
        {
            DateTime local = new DateTime(sample.Ticks, DateTimeKind.Utc).ToLocalTime();
            if (local < s.StartLocal || local >= end) continue;
            int index = (int)((local - s.StartLocal).TotalMinutes / BucketMinutes);
            if (index < 0 || index >= Buckets) continue;
            QualityBucket b = s.Slots[index];
            b.Samples++; s.Samples++;
            if (sample.State == QualitySample.Ok) s.OnlineSamples++;
            if (sample.State == QualitySample.Auth || sample.State == QualitySample.Down) b.Bad++;
            if (sample.State != QualitySample.Down)
            {
                b.Pings++; s.Pings++;
                if (sample.GatewayMs < 0) { b.Lost++; s.Lost++; }
                else { gateways[index].Add(sample.GatewayMs); allGateways.Add(sample.GatewayMs); }
            }
            if (sample.PortalMs >= 0 && sample.State != QualitySample.Down) { portals[index].Add(sample.PortalMs); allPortals.Add(sample.PortalMs); }
        }
        s.GatewaySilent = s.Pings > 0 && allGateways.Count == 0;
        for (int i = 0; i < Buckets; i++)
        {
            QualityBucket b = s.Slots[i];
            if (b.Samples == 0) continue;
            b.GatewayMedian = Median(gateways[i]);
            b.PortalAverage = portals[i].Count == 0 ? -1 : (int)Math.Round(portals[i].Average());
            bool lossy = !s.GatewaySilent && b.Pings > 0 && b.Lost * 5 >= b.Pings;   // 20 % or more
            if (b.Bad > 0) b.Level = "bad";
            else if (lossy || b.GatewayMedian > SlowGatewayMs || b.PortalAverage > SlowPortalMs) b.Level = "slow";
            else b.Level = "good";
        }
        s.GatewayMedian = Median(allGateways);
        s.PortalAverage = allPortals.Count == 0 ? -1 : (int)Math.Round(allPortals.Average());
        if (s.Samples > 0) s.OnlineRate = s.OnlineSamples / (double)s.Samples;
        if (s.Pings > 0 && !s.GatewaySilent) s.LossRate = s.Lost / (double)s.Pings;
        int bad = s.Slots.Count(b => b.Level == "bad"), slow = s.Slots.Count(b => b.Level == "slow");
        if (s.Samples == 0) s.Headline = "近 24 小时还没有记录。";
        else if (bad == 0 && slow == 0) s.Headline = "近 24 小时网络稳定，没有掉线或明显变慢。";
        else s.Headline = "近 24 小时有 " + (bad > 0 ? bad + " 个时段掉线或断网" : "") + (bad > 0 && slow > 0 ? "、" : "") +
            (slow > 0 ? slow + " 个时段变慢或丢包" : "") + "，把鼠标移到色块上可查看详情。";
        if (s.GatewaySilent) s.Headline += "宿舍网关不回应 Ping，延迟和丢包无法测量，只按认证页响应判断。";
        return s;
    }

    internal static int Median(List<int> values)
    {
        if (values == null || values.Count == 0) return -1;
        var sorted = values.OrderBy(v => v).ToList();
        int mid = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[mid] : (int)Math.Round((sorted[mid - 1] + sorted[mid]) / 2.0, MidpointRounding.AwayFromZero);
    }

    internal static string Percent(double rate)
    {
        if (rate < 0) return "—";
        if (rate >= 1) return "100%";
        if (rate <= 0) return "0%";
        // Rounded down, so 99.96 % never reads as a perfect 100 %.
        return (Math.Floor(rate * 1000) / 10).ToString("0.0", CultureInfo.InvariantCulture) + "%";
    }
}
