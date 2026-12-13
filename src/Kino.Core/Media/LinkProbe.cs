using System.Net;
using System.Text;

namespace Kino.Core.Media;

/// <summary>What asking a link's server found out (<see cref="LinkProbe.ProbeAsync"/>).</summary>
public enum LinkKind
{
    /// <summary>It answered with something that isn't a web page: most likely the video.</summary>
    Video,
    /// <summary>A web page, by its type or its first bytes, and the ranged GET agreed.</summary>
    WebPage,
    /// <summary>It refused (4xx or 5xx).</summary>
    Refused,
    /// <summary>No answer at all: name lookup, refused connection, TLS.</summary>
    Unreachable,
    /// <summary>Not asked (not a web link), too slow, or the answer says nothing.</summary>
    Unknown,
}

/// <summary>
/// The probe's answer: what the link is, the refusal's status, and the file name the server gave, if any. For a web page
/// (or a refusal with a body) asked for with <c>pageBytes</c>, <see cref="Page"/> is the start of the page's text; and
/// <see cref="FinalUrl"/> is where the GET ended up after redirects (Google Drive sends private files to a sign-in page).
/// </summary>
public sealed record LinkAnswer(LinkKind Kind, int? Status = null, string? Reason = null, string? FileName = null)
{
    public string? Page { get; init; }
    public string? FinalUrl { get; init; }
}

/// <summary>
/// Asking a link's server about it (C-14.11, the web's <c>linkProblem</c> / <c>probeLink</c>), for two things: the file
/// name to show when a link is added (<see cref="LinkName"/>), and why a link libmpv couldn't play didn't play.
/// <para>
/// HEAD first; when HEAD isn't a clear "here is a file" (not 2xx, refused, no type, <c>text/html</c>, an empty body, or
/// no answer), a ranged GET for the first KB decides. Google Drive's download links answer HEAD with an empty HTML page
/// but GET with the video (206, <c>application/octet-stream</c>, the name in <c>Content-Disposition</c>), so HEAD alone
/// is never trusted to call a link a web page. Only the first KB is ever read, even from a server that ignores Range.
/// </para>
/// </summary>
public static class LinkProbe
{
    public const string General =
        "This link didn't play here. The server may refuse it (private, expired, or blocked on your network), it may be a " +
        "web page rather than a video file, or the format isn't supported.";

    public const string WebPage =
        "That link is a web page, not a video file. Use a direct link to the video itself (for example one ending in .mp4 or .webm).";

    public const string NetworkError = "The link couldn't be reached (network error). Check the connection and try again.";

    /// <summary>The user agent libmpv sends by default; Google's hosts get a browser's (<see cref="MpvRules.UserAgentFor"/>), from the probe and the player alike, so the server answers the probe as it answers the player.</summary>
    public const string UserAgent = MpvRules.PlayerUserAgent;

    /// <summary>How much of the body the GET reads at most, to tell a web page from a file.</summary>
    public const int SniffBytes = 1024;

    /// <summary>The reason to show instead of <see cref="General"/>, or null when the answer says nothing more.</summary>
    public static async Task<string?> ExplainAsync(HttpClient http, string url, TimeSpan? timeout = null, CancellationToken ct = default) =>
        Explain(await ProbeAsync(http, url, timeout, ct));

    /// <summary>The answer in words, or null when it looks like a video (or says nothing).</summary>
    public static string? Explain(LinkAnswer answer) => answer.Kind switch
    {
        LinkKind.Refused when answer.Status is int status => Refusal(status, answer.Reason),
        LinkKind.WebPage => WebPage,
        LinkKind.Unreachable => NetworkError,
        _ => null,
    };

    private static string Refusal(int status, string? reasonPhrase)
    {
        string what = status is 404 or 410 ? "the video isn't there any more" : "it may be private, expired, or blocked on your network";
        string reason = string.IsNullOrWhiteSpace(reasonPhrase) ? "" : $" {reasonPhrase}";
        return $"The link answered {status}{reason}: {what}.";
    }

    /// <summary>Asks the server about <paramref name="url"/> (at most <paramref name="timeout"/>, 5 s by default). Never throws for the server's sake.</summary>
    /// <param name="pageBytes">For a web page or a refusal, read up to this much of its text into <see cref="LinkAnswer.Page"/> (0: none).</param>
    public static async Task<LinkAnswer> ProbeAsync(HttpClient http, string url, TimeSpan? timeout = null, CancellationToken ct = default, int pageBytes = 0)
    {
        var answer = await ProbeCoreAsync(http, url, timeout, ct, pageBytes);
        Log.Info("probe", $"{LogText.Url(url)}: {answer.Kind}{(answer.Status is int s ? $" {s}" : "")}{(answer.FinalUrl is { } f ? $", ended at {LogText.Host(f)}" : "")}{(answer.FileName is null ? "" : ", named by the server")}");
        return answer;
    }

    private static async Task<LinkAnswer> ProbeCoreAsync(HttpClient http, string url, TimeSpan? timeout, CancellationToken ct, int pageBytes)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return new LinkAnswer(LinkKind.Unknown);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout ?? TimeSpan.FromSeconds(5));
        string? name = null;
        HttpStatusCode? headStatus = null;
        string? headReason = null;
        try
        {
            try
            {
                using var head = await SendAsync(http, HttpMethod.Head, uri, cts.Token);
                headStatus = head.StatusCode;
                headReason = head.ReasonPhrase;
                name = FileNameOf(head);
                Log.Info("probe", $"HEAD {LogText.Host(url)} → {(int)head.StatusCode} {Describe(head)}");
                if (ClearlyAFile(head)) return new LinkAnswer(LinkKind.Video, FileName: name);
            }
            catch (HttpRequestException e)
            {
                Log.Info("probe", $"HEAD {LogText.Host(url)} → no answer ({e.HttpRequestError})"); // some servers drop HEAD: the GET decides
            }

            HttpResponseMessage get;
            try { get = await SendAsync(http, HttpMethod.Get, uri, cts.Token, ranged: true); }
            catch (HttpRequestException e)
            {
                Log.Info("probe", $"GET {LogText.Host(url)} → no answer ({e.HttpRequestError})");
                // The GET got no answer. A refused HEAD still says why; anything else never refuses the link.
                if (headStatus is { } hs && (int)hs >= 400) return new LinkAnswer(LinkKind.Refused, (int)hs, headReason, name);
                return new LinkAnswer(headStatus is null ? LinkKind.Unreachable : LinkKind.Unknown, FileName: name);
            }
            using (get)
            {
                name = FileNameOf(get) ?? name;
                int status = (int)get.StatusCode;
                string? final = get.RequestMessage?.RequestUri?.AbsoluteUri;
                Log.Info("probe", $"GET (first KB) {LogText.Host(url)} → {status} {Describe(get)}, at {LogText.Host(final)}");
                if (status >= 400)
                {
                    string? body = pageBytes > 0 ? Text(await ReadStartAsync(get, cts.Token, pageBytes)) : null;
                    return new LinkAnswer(LinkKind.Refused, status, get.ReasonPhrase, name) { Page = body, FinalUrl = final };
                }
                if (status >= 300) return new LinkAnswer(LinkKind.Unknown, FileName: name); // a redirect HttpClient didn't follow
                await using var content = await get.Content.ReadAsStreamAsync(cts.Token);
                byte[] start = await ReadAsync(content, SniffBytes, cts.Token);
                bool html = IsHtmlType(get) || LooksLikeHtml(start);
                string? page = null;
                if (html && pageBytes > 0) // the rest of a page, to tell why (a file is never read past the first KB)
                    page = Text([.. start, .. start.Length < SniffBytes ? [] : await ReadAsync(content, pageBytes - start.Length, cts.Token)]);
                return new LinkAnswer(html ? LinkKind.WebPage : LinkKind.Video, FileName: name) { Page = page, FinalUrl = final };
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new LinkAnswer(LinkKind.Unknown, FileName: name); // slow, not refused: the general text stands
        }
        catch (IOException)
        {
            return new LinkAnswer(LinkKind.Unknown, FileName: name); // the body broke off: says nothing
        }
    }

    /// <summary>For the log: "video/mp4, 1234567 bytes" (the type and length the server gave).</summary>
    private static string Describe(HttpResponseMessage res) =>
        $"{res.Content.Headers.ContentType?.MediaType ?? "no type"}, {(res.Content.Headers.ContentLength is long n ? $"{n} bytes" : "no length")}";

    /// <summary>A HEAD that is enough on its own: 2xx, a type that isn't HTML, and not an empty body.</summary>
    private static bool ClearlyAFile(HttpResponseMessage head)
    {
        int status = (int)head.StatusCode;
        return status is >= 200 and < 300
            && head.Content.Headers.ContentType?.MediaType is { Length: > 0 } && !IsHtmlType(head)
            && head.Content.Headers.ContentLength is not 0;
    }

    private static bool IsHtmlType(HttpResponseMessage res) =>
        res.Content.Headers.ContentType?.MediaType is { } type
        && (type.StartsWith("text/html", StringComparison.OrdinalIgnoreCase) || type.Equals("application/xhtml+xml", StringComparison.OrdinalIgnoreCase));

    /// <summary>The raw <c>Content-Disposition</c> file name, if the server gave one (see <see cref="LinkName.FromContentDisposition"/>).</summary>
    private static string? FileNameOf(HttpResponseMessage res) =>
        res.Content.Headers.TryGetValues("Content-Disposition", out var values)
            ? LinkName.FromContentDisposition(string.Join(", ", values))
            : null;

    private static string Text(byte[] bytes) => Encoding.UTF8.GetString(bytes);

    /// <summary>Up to <paramref name="max"/> bytes of the body, then stops (the rest is never downloaded).</summary>
    private static async Task<byte[]> ReadStartAsync(HttpResponseMessage res, CancellationToken ct, int max = SniffBytes)
    {
        await using var stream = await res.Content.ReadAsStreamAsync(ct);
        return await ReadAsync(stream, max, ct);
    }

    /// <summary>Up to <paramref name="max"/> bytes from the stream (fewer at its end).</summary>
    private static async Task<byte[]> ReadAsync(Stream stream, int max, CancellationToken ct)
    {
        if (max <= 0) return [];
        var buffer = new byte[max];
        int got = 0;
        while (got < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(got), ct);
            if (n == 0) break;
            got += n;
        }
        return buffer[..got];
    }

    /// <summary>A body that starts (after a BOM and white space) with <c>&lt;!doctype html</c>, <c>&lt;html</c> or <c>&lt;head</c>.</summary>
    public static bool LooksLikeHtml(ReadOnlySpan<byte> start)
    {
        string text = Encoding.UTF8.GetString(start).TrimStart('﻿', ' ', '\t', '\r', '\n');
        return text.StartsWith("<!doctype html", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("<html", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("<head", StringComparison.OrdinalIgnoreCase);
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient http, HttpMethod method, Uri uri, CancellationToken ct, bool ranged = false)
    {
        var req = new HttpRequestMessage(method, uri);
        req.Headers.TryAddWithoutValidation("User-Agent", MpvRules.UserAgentFor(uri.AbsoluteUri));
        if (ranged) req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(0, SniffBytes - 1); // a page ignores it
        return http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
    }
}
