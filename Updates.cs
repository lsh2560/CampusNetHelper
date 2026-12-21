using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

internal sealed class ReleaseInfo
{
    public Version Version;
    public string Tag;
    public string Url;
}

// What the last check found, so the window does not ask GitHub on every start and
// announces each new version once.
internal sealed class UpdateCheckRecord
{
    public long checkedUtc { get; set; }
    public string latestTag { get; set; }
    public string url { get; set; }
    public string announcedTag { get; set; }
}

// Only reads the public "latest release" of this project from GitHub. Nothing is
// downloaded or installed; the user opens the release page themselves.
internal static class UpdateChecker
{
    internal const string Repository = "lsh2560/CampusNetHelper";
    internal static readonly TimeSpan Interval = TimeSpan.FromHours(20);
    internal static string ReleasesPage { get { return "https://github.com/" + Repository + "/releases/latest"; } }
    internal static string CacheFile { get { return Path.Combine(AppPaths.Data, "update-check.json"); } }

    internal static Version Current { get { return typeof(UpdateChecker).Assembly.GetName().Version; } }

    // "v0.11.0", "0.11", "v1.2.3-beta.1" → 0.11.0, 0.11.0, 1.2.3; anything else → null.
    internal static Version ParseTag(string tag)
    {
        if (String.IsNullOrWhiteSpace(tag)) return null;
        Match m = Regex.Match(tag.Trim(), @"^[vV]?(\d{1,5})\.(\d{1,5})(?:\.(\d{1,5}))?(?:[-+].*)?$");
        if (!m.Success) return null;
        return new Version(Int32.Parse(m.Groups[1].Value), Int32.Parse(m.Groups[2].Value), m.Groups[3].Success ? Int32.Parse(m.Groups[3].Value) : 0);
    }

    internal static bool IsNewer(Version candidate, Version current)
    {
        if (candidate == null || current == null) return false;
        var a = new Version(candidate.Major, candidate.Minor, Math.Max(0, candidate.Build));
        var b = new Version(current.Major, current.Minor, Math.Max(0, current.Build));
        return a > b;
    }

    // GitHub's "latest release" answer. Drafts and pre-releases are never offered.
    internal static ReleaseInfo Parse(string json)
    {
        var data = new JavaScriptSerializer().DeserializeObject(json) as Dictionary<string, object>;
        if (data == null) return null;
        object draft, pre, tag, url;
        if (data.TryGetValue("draft", out draft) && draft is bool && (bool)draft) return null;
        if (data.TryGetValue("prerelease", out pre) && pre is bool && (bool)pre) return null;
        if (!data.TryGetValue("tag_name", out tag) || !(tag is string)) return null;
        Version version = ParseTag((string)tag);
        if (version == null) return null;
        string page = data.TryGetValue("html_url", out url) ? url as string : null;
        // Only ever open this project's own release pages.
        if (page == null || !page.StartsWith("https://github.com/" + Repository + "/releases/", StringComparison.OrdinalIgnoreCase)) page = ReleasesPage;
        return new ReleaseInfo { Version = version, Tag = (string)tag, Url = page };
    }

    // Returns null when the project has no published release yet.
    public static ReleaseInfo FetchLatest(int timeoutMs)
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        var request = (HttpWebRequest)WebRequest.Create("https://api.github.com/repos/" + Repository + "/releases/latest");
        request.UserAgent = "CampusNetHelper/" + Current.ToString(3);
        request.Accept = "application/vnd.github+json";
        request.Timeout = request.ReadWriteTimeout = timeoutMs;
        request.AllowAutoRedirect = true;
        try
        {
            using (var response = (HttpWebResponse)request.GetResponse())
            using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
            {
                char[] buffer = new char[256 * 1024];
                int length = reader.ReadBlock(buffer, 0, buffer.Length);
                return Parse(new string(buffer, 0, length));
            }
        }
        catch (WebException ex)
        {
            var response = ex.Response as HttpWebResponse;
            if (response != null && response.StatusCode == HttpStatusCode.NotFound) return null;
            throw;
        }
    }

    internal static UpdateCheckRecord LoadRecord()
    {
        try
        {
            if (!File.Exists(CacheFile)) return new UpdateCheckRecord();
            return new JavaScriptSerializer().Deserialize<UpdateCheckRecord>(File.ReadAllText(CacheFile, Encoding.UTF8)) ?? new UpdateCheckRecord();
        }
        catch { return new UpdateCheckRecord(); }
    }

    internal static void SaveRecord(UpdateCheckRecord record)
    {
        try { AtomicFile.Write(CacheFile, new JavaScriptSerializer().Serialize(record)); }
        catch (Exception ex) { AppLog.Write("检查更新记录无法保存：" + ex.Message); }
    }

    internal static bool Due(UpdateCheckRecord record, DateTime nowUtc)
    {
        if (record == null || record.checkedUtc <= 0 || record.checkedUtc > nowUtc.Ticks) return true;
        return nowUtc - new DateTime(record.checkedUtc, DateTimeKind.Utc) >= Interval;
    }

    // Checks GitHub and records the answer; the caller decides what to show.
    public static UpdateCheckRecord Check(UpdateCheckRecord record, DateTime nowUtc, int timeoutMs)
    {
        ReleaseInfo latest = FetchLatest(timeoutMs);
        record = record ?? new UpdateCheckRecord();
        record.checkedUtc = nowUtc.Ticks;
        record.latestTag = latest == null ? null : latest.Tag;
        record.url = latest == null ? null : latest.Url;
        SaveRecord(record);
        return record;
    }

    internal static bool HasNewer(UpdateCheckRecord record, Version current)
    {
        return record != null && IsNewer(ParseTag(record.latestTag), current);
    }
}
