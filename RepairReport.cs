using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

// A Markdown report to send to the campus network centre: the current connection,
// the last checkup, the 24-hour quality strip and recent drops. It never contains
// the account, password or MAC address, and shows only the end of the BSSID.
internal static class RepairReport
{
    internal const int MaxSlots = 24, MaxDrops = 20;

    public static string Build(DateTime nowLocal, string version, LinkSnapshot link, WifiStatus wifi, DiagnosisSnapshot diagnosis,
        QualitySummary quality, IList<OutageRecord> drops)
    {
        var text = new StringBuilder();
        text.AppendLine("# 校园网问题报告");
        text.AppendLine();
        text.AppendLine("生成时间：" + nowLocal.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " · 稳连 " + version);
        text.AppendLine();

        text.AppendLine("## 当前连接");
        text.AppendLine();
        if (link == null) text.AppendLine("- 无法读取网卡信息");
        else
        {
            text.AppendLine("- 网卡：" + (link.AdapterName ?? "未发现") + (link.Wireless ? "（无线）" : "（有线）") + " · " +
                (link.State == LinkState.Ready ? "已连接" : link.State == LinkState.NoIp ? "没有取得有效地址" : "未连接"));
            if (link.Ip != null) text.AppendLine("- IP：" + link.Ip + " · 网关：" + (link.Gateway ?? "未获取"));
        }
        if (wifi != null)
            text.AppendLine("- Wi-Fi：" + (wifi.Ssid ?? "未知") + " · 信号 " + CampusStabilityLog.Signal(wifi) + "（" + wifi.Grade + "）" +
                (wifi.Band == null ? "" : " · " + wifi.Band + (wifi.Channel.HasValue ? " 信道 " + wifi.Channel.Value : "")) +
                " · 接入点 " + CampusStabilityLog.Tail(wifi.Bssid));
        text.AppendLine();

        text.AppendLine("## 体检结果");
        text.AppendLine();
        if (diagnosis == null || diagnosis.States == null) text.AppendLine("本次没有运行网络体检。");
        else
        {
            text.AppendLine(diagnosis.Summary);
            text.AppendLine();
            text.AppendLine("| 检查项 | 结果 | 说明 |");
            text.AppendLine("| --- | --- | --- |");
            string[] names = { "网络适配器", "Wi-Fi / 有线连接", "IP 地址", "宿舍网关", "本机 DNS 配置", "校园网认证", "学校认证页", "网关稳定性" };
            for (int i = 0; i < names.Length && i < diagnosis.States.Length; i++)
                text.AppendLine("| " + names[i] + " | " + Cell(diagnosis.States[i]) + " | " + Cell(diagnosis.Details != null && i < diagnosis.Details.Length ? diagnosis.Details[i] : "") + " |");
            text.AppendLine();
            text.AppendLine(diagnosis.Latency + " · " + diagnosis.Loss);
        }
        text.AppendLine();

        text.AppendLine("## 近 24 小时网络质量");
        text.AppendLine();
        if (quality == null || quality.Samples == 0) text.AppendLine("没有记录（需要开启「自动保持在线」）。");
        else
        {
            text.AppendLine("- 在线率 " + QualitySummary.Percent(quality.OnlineRate) + " · 网关延迟中位数 " + Ms(quality.GatewayMedian) +
                " · 认证页平均响应 " + Ms(quality.PortalAverage) + " · 网关丢包 " + QualitySummary.Percent(quality.LossRate));
            text.AppendLine("- " + quality.Headline);
            var problems = Enumerable.Range(0, QualitySummary.Buckets).Where(i => quality.Slots[i].Level == "bad" || quality.Slots[i].Level == "slow").ToList();
            if (problems.Count > 0)
            {
                text.AppendLine();
                text.AppendLine("有问题的时段（每 15 分钟一格" + (problems.Count > MaxSlots ? "，只列最近 " + MaxSlots + " 个" : "") + "）：");
                text.AppendLine();
                foreach (int i in problems.Skip(Math.Max(0, problems.Count - MaxSlots)))
                    text.AppendLine("- " + QualityStrip.Describe(quality, i).Replace("　", " · "));
            }
        }
        text.AppendLine();

        text.AppendLine("## 近 4 周认证掉线");
        text.AppendLine();
        OutageSummary outages = OutageSummary.From(drops, nowLocal);
        text.AppendLine("- " + outages.Headline);
        text.AppendLine("- 今天 " + outages.Today + " 次 · 近 7 天 " + outages.Week + " 次 · 平均恢复 " + OutageSummary.Duration(outages.AverageSeconds) +
            " · 最长 " + OutageSummary.Duration(outages.LongestSeconds));
        var recent = (drops ?? new List<OutageRecord>())
            .Where(d => new DateTime(d.startUtc, DateTimeKind.Utc).ToLocalTime() >= nowLocal.Date.AddDays(-(OutageSummary.WindowDays - 1)))
            .OrderByDescending(d => d.startUtc).Take(MaxDrops).ToList();
        if (recent.Count > 0)
        {
            text.AppendLine();
            text.AppendLine("最近的掉线（最多 " + MaxDrops + " 条）：");
            text.AppendLine();
            foreach (OutageRecord d in recent)
            {
                DateTime start = new DateTime(d.startUtc, DateTimeKind.Utc).ToLocalTime();
                string end = d.endUnknown || d.endUtc == 0 ? "恢复时间未知（期间电脑睡眠或程序退出）" :
                    "约 " + OutageSummary.Duration(TimeSpan.FromTicks(d.endUtc - d.startUtc).TotalSeconds) + "后恢复" + (d.autoRecovered ? "（自动重新认证）" : "");
                text.AppendLine("- " + start.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture) + " · " + end);
            }
        }
        text.AppendLine();
        text.AppendLine("---");
        text.AppendLine("本报告由稳连在本机生成，不含账号、密码和 MAC 地址。网关延迟和丢包来自对本机默认网关的 Ping，部分网关会限制 Ping，仅供参考。");
        return text.ToString();
    }

    private static string Ms(int value) { return value < 0 ? "—" : value + " ms"; }

    private static string Cell(string value) { return (value ?? "").Replace("|", "/").Replace("\r", " ").Replace("\n", " "); }
}
