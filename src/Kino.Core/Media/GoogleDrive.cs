using System.Text.RegularExpressions;

namespace Kino.Core.Media;

/// <summary>What a Google Drive link turned out to be once its server was asked (<see cref="GoogleDrive.Classify"/>).</summary>
public enum DriveOutcome
{
    /// <summary>The file itself (or nothing against it): add the converted link.</summary>
    File,

    /// <summary>A sign-in or "request access" page: the file isn't shared with "Anyone with the link".</summary>
    NotPublic,

    /// <summary>"Quota exceeded" / "Too many users have viewed or downloaded this file recently".</summary>
    DownloadLimit,

    /// <summary>The "can't scan this file for viruses" page, and Kino couldn't confirm the download.</summary>
    VirusScan,

    /// <summary>The file isn't there (404, or Drive's "doesn't exist" page).</summary>
    NotFound,

    /// <summary>Some other web page instead of the file.</summary>
    WebPage,
}

/// <summary>
/// Google Drive links (owner request 2026-12-13): a share link ("…/file/d/&lt;id&gt;/view", "…/preview",
/// "open?id=&lt;id&gt;", "uc?id=&lt;id&gt;&amp;export=download", on drive.google.com or docs.google.com) opens Drive's web
/// page, which no player can play. Kino turns it into Drive's direct download link,
/// <c>https://drive.usercontent.google.com/download?id=&lt;id&gt;&amp;export=download&amp;confirm=t</c> (with the
/// <c>resourcekey</c> if the share link had one), probes that, and shares that link, so every client plays it. When Drive
/// answers with a page instead of the file, <see cref="Classify"/> says why in plain words.
/// </summary>
public static partial class GoogleDrive
{
    public const string NotPublicText =
        "This Google Drive file isn't public. In Google Drive, share it with \"Anyone with the link\" (Viewer), then add the link again.";

    public const string DownloadLimitText =
        "Google Drive won't serve this file right now (download limit). Try again later, or use a copy of the file somewhere else.";

    public const string VirusScanText =
        "Google Drive wants a confirmation before it downloads this file (it's too big to scan for viruses), and Kino couldn't confirm it. Try the link again later.";

    public const string NotFoundText = "This Google Drive file doesn't exist or was deleted. Check the link.";

    public const string WebPageText =
        "Google Drive answered with a web page instead of the video. Check that the link is to a video file shared with \"Anyone with the link\".";

    public const string FolderText = "That's a Google Drive folder. Add a link to one video file in it instead.";

    /// <summary>Drive's file ids: letters, digits, '-' and '_' (usually 25 or more; older ones are shorter).</summary>
    [GeneratedRegex(@"^[A-Za-z0-9_-]{10,200}$")]
    private static partial Regex IdPattern();

    /// <summary>"/file/d/&lt;id&gt;", also with a "/u/0" account part before it.</summary>
    [GeneratedRegex(@"^/(?:file/)?(?:u/\d+/)?(?:file/)?d/([A-Za-z0-9_-]+)(?:/|$)")]
    private static partial Regex FilePath();

    private static bool IsDriveHost(string host) =>
        host.Equals("drive.google.com", StringComparison.OrdinalIgnoreCase) || host.Equals("docs.google.com", StringComparison.OrdinalIgnoreCase);

    /// <summary>A link on Google Drive's own hosts (the share page or the direct download host).</summary>
    public static bool IsDrive(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u)
        && (IsDriveHost(u.Host) || u.Host.Equals("drive.usercontent.google.com", StringComparison.OrdinalIgnoreCase));

    /// <summary>A Drive folder link ("…/drive/folders/&lt;id&gt;"), which isn't one file.</summary>
    public static bool IsFolder(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && IsDriveHost(u.Host) && u.AbsolutePath.Contains("/folders/", StringComparison.Ordinal);

    /// <summary>
    /// The direct download link for a Drive share link, or null when <paramref name="url"/> isn't a Drive file link
    /// (other sites, folders, Docs documents, and the direct host itself, which is used as it is).
    /// </summary>
    public static string? DirectLink(string url)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var u) || !IsDriveHost(u.Host)) return null;
        if (u.Scheme != Uri.UriSchemeHttps && u.Scheme != Uri.UriSchemeHttp) return null;
        var query = Query(u.Query);
        string? id = null;
        var m = FilePath().Match(u.AbsolutePath);
        if (m.Success) id = m.Groups[1].Value;
        else if (u.AbsolutePath is "/open" or "/uc" or "/u/0/uc" or "/u/0/open" && query.TryGetValue("id", out var q)) id = q;
        if (id is null || !IdPattern().IsMatch(id)) return null;
        string link = $"https://drive.usercontent.google.com/download?id={id}&export=download&confirm=t";
        if (query.TryGetValue("resourcekey", out var key) && key.Length > 0) link += $"&resourcekey={Uri.EscapeDataString(key)}";
        return link;
    }

    /// <summary>
    /// What Drive's answer means. A file (or an answer that says nothing) is <see cref="DriveOutcome.File"/>; a page is
    /// told apart by where it ended up (accounts.google.com is a sign-in) and by its words (<paramref name="answer"/>'s
    /// <see cref="LinkAnswer.Page"/>, the start of the page).
    /// </summary>
    public static DriveOutcome Classify(LinkAnswer answer)
    {
        if (answer.Kind == LinkKind.Refused)
            return answer.Status switch
            {
                404 or 410 => DriveOutcome.NotFound,
                401 or 403 => answer.Page is { } p403 && IsLimitPage(p403) ? DriveOutcome.DownloadLimit : DriveOutcome.NotPublic,
                429 => DriveOutcome.DownloadLimit,
                _ => DriveOutcome.File, // something else: libmpv tries, and a failure says why then
            };
        if (answer.Kind != LinkKind.WebPage) return DriveOutcome.File;
        if (answer.FinalUrl is { } final && Uri.TryCreate(final, UriKind.Absolute, out var f)
            && f.Host.Equals("accounts.google.com", StringComparison.OrdinalIgnoreCase))
            return DriveOutcome.NotPublic;
        string page = answer.Page ?? "";
        if (IsLimitPage(page)) return DriveOutcome.DownloadLimit;
        if (Has(page, "Virus scan warning") || Has(page, "can't scan this file for viruses") || Has(page, "can&#39;t scan this file for viruses")
            || Has(page, "scan this file for viruses") || Has(page, "uc-download-link"))
            return DriveOutcome.VirusScan;
        if (Has(page, "accounts.google.com/ServiceLogin") || Has(page, "<title>Sign in") || Has(page, "You need access")
            || Has(page, "Request access") || Has(page, "you need permission"))
            return DriveOutcome.NotPublic;
        if (Has(page, "does not exist") || Has(page, "doesn't exist") || Has(page, "doesn&#39;t exist")) return DriveOutcome.NotFound;
        return DriveOutcome.WebPage;
    }

    private static bool IsLimitPage(string page) =>
        Has(page, "Quota exceeded") || Has(page, "Too many users have viewed or downloaded this file")
        || Has(page, "download quota") || Has(page, "exceeded the download");

    /// <summary>
    /// The download link in a virus-scan page's form ("download anyway"), or null. Drive's page posts to
    /// drive.usercontent.google.com/download with hidden id, export, confirm and uuid fields.
    /// </summary>
    public static string? ConfirmLink(string page)
    {
        // Any attribute order and either quote (0.6.1): the page's markup changes now and then.
        var form = Regex.Match(page, "<form\\b[^>]*\\baction\\s*=\\s*[\"'](https://drive\\.usercontent\\.google\\.com/download)[\"'][^>]*>(.*?)</form>",
            RegexOptions.Singleline | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
        if (!form.Success) return null;
        var pairs = new List<(string Name, string Value)>();
        foreach (Match input in Regex.Matches(form.Groups[2].Value, "<input\\b[^>]*>", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1)))
        {
            if (!string.Equals(Attribute(input.Value, "type"), "hidden", StringComparison.OrdinalIgnoreCase)) continue;
            if (Attribute(input.Value, "name") is not { Length: > 0 } name) continue;
            pairs.Add((System.Net.WebUtility.HtmlDecode(name), System.Net.WebUtility.HtmlDecode(Attribute(input.Value, "value") ?? "")));
        }
        if (!pairs.Any(p => p.Name == "id" && IdPattern().IsMatch(p.Value))) return null;
        return form.Groups[1].Value + "?" + string.Join("&", pairs.Select(p => $"{Uri.EscapeDataString(p.Name)}={Uri.EscapeDataString(p.Value)}"));
    }

    /// <summary>An attribute's value in a tag (double, single or no quotes), or null.</summary>
    private static string? Attribute(string tag, string name)
    {
        var m = Regex.Match(tag, $"\\b{name}\\s*=\\s*(?:\"([^\"]*)\"|'([^']*)'|([^\\s>]+))", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
        return !m.Success ? null : m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
    }

    /// <summary>How much of a page Drive sends back is read to tell why (its title and words are near the start).</summary>
    public const int PageBytes = 64 * 1024;

    /// <summary>A Drive link resolved: the link to share, what the probe found, and what it means.</summary>
    public sealed record Resolved(string Url, LinkAnswer Answer, DriveOutcome Outcome)
    {
        /// <summary>Why it can't be added, in plain words; null when it can.</summary>
        public string? Problem => Explain(Outcome);
    }

    /// <summary>
    /// Converts a Drive share link (<see cref="DirectLink"/>) and probes the direct link (HEAD, then a ranged GET, at most
    /// <paramref name="timeout"/>). A virus-scan page with a usable "download anyway" form is followed once. Null when
    /// <paramref name="url"/> isn't a Drive file link.
    /// </summary>
    public static async Task<Resolved?> ResolveAsync(HttpClient http, string url, TimeSpan timeout, CancellationToken ct = default)
    {
        if (DirectLink(url) is not { } direct) return null;
        Log.Info("drive", $"share link {LogText.Url(url)} → {LogText.Url(direct)}");
        var answer = await LinkProbe.ProbeAsync(http, direct, timeout, ct, PageBytes);
        var outcome = Classify(answer);
        Log.Info("drive", $"Drive answered: {outcome}");
        if (outcome == DriveOutcome.VirusScan && answer.Page is { } page)
        {
            if (ConfirmLink(page) is { } confirm)
            {
                Log.Info("drive", $"virus-scan page: confirming with {LogText.Url(confirm)}");
                var second = await LinkProbe.ProbeAsync(http, confirm, timeout, ct, PageBytes);
                var then = Classify(second);
                Log.Info("drive", $"after confirming: {then}");
                if (then == DriveOutcome.File) return new Resolved(confirm, second, then);
            }
            else Log.Warn("drive", "a virus-scan page without a form Kino can read");
        }
        return new Resolved(direct, answer, outcome);
    }

    /// <summary>The plain-words reason for an outcome, or null for a file.</summary>
    public static string? Explain(DriveOutcome outcome) => outcome switch
    {
        DriveOutcome.NotPublic => NotPublicText,
        DriveOutcome.DownloadLimit => DownloadLimitText,
        DriveOutcome.VirusScan => VirusScanText,
        DriveOutcome.NotFound => NotFoundText,
        DriveOutcome.WebPage => WebPageText,
        _ => null,
    };

    private static bool Has(string page, string text) => page.Contains(text, StringComparison.OrdinalIgnoreCase);

    private static Dictionary<string, string> Query(string query)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = part.IndexOf('=');
            string k = eq < 0 ? part : part[..eq], v = eq < 0 ? "" : part[(eq + 1)..];
            try { d.TryAdd(Uri.UnescapeDataString(k), Uri.UnescapeDataString(v.Replace('+', ' '))); }
            catch (UriFormatException) { /* a broken escape: skip the pair */ }
        }
        return d;
    }
}
