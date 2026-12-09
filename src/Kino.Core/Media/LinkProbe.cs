using System.Net;

namespace Kino.Core.Media;

/// <summary>
/// Why a link didn't play (C-14.11, the web's <c>linkProblem</c> / <c>probeLink</c>). libmpv reports a refused or missing
/// link the same way as a format it can't open, so the general text names both, and <see cref="ExplainAsync"/> asks the
/// server (HEAD, or the first byte when it doesn't do HEAD) to narrow it down: a refusal with its status, a web page, or a
/// network failure. Unlike a browser, Windows can always read the answer.
/// </summary>
public static class LinkProbe
{
    public const string General =
        "This link didn't play here. The server may refuse it (private, expired, or blocked on your network), it may be a " +
        "web page rather than a video file, or the format isn't supported.";

    public const string WebPage =
        "That link is a web page, not a video file. Use a direct link to the video itself (for example one ending in .mp4 or .webm).";

    public const string NetworkError = "The link couldn't be reached (network error). Check the connection and try again.";

    /// <summary>The reason to show instead of <see cref="General"/>, or null when the answer says nothing more.</summary>
    public static async Task<string?> ExplainAsync(HttpClient http, string url, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)) return null;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout ?? TimeSpan.FromSeconds(5));
        try
        {
            using var head = await SendAsync(http, HttpMethod.Head, uri, cts.Token);
            if (head.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented)
            {
                // The server doesn't do HEAD: ask for the first byte instead.
                using var get = await SendAsync(http, HttpMethod.Get, uri, cts.Token, firstByte: true);
                return Describe(get);
            }
            return Describe(head);
        }
        catch (HttpRequestException)
        {
            return NetworkError; // no answer at all: name lookup, refused connection, TLS
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null; // slow, not refused: the general text stands
        }
    }

    /// <summary>What an answer says about the link, or null when it looks like a video.</summary>
    public static string? Describe(HttpResponseMessage res)
    {
        int status = (int)res.StatusCode;
        if (status >= 400)
        {
            string what = status is 404 or 410 ? "the video isn't there any more" : "it may be private, expired, or blocked on your network";
            string reason = string.IsNullOrWhiteSpace(res.ReasonPhrase) ? "" : $" {res.ReasonPhrase}";
            return $"The link answered {status}{reason}: {what}.";
        }
        string? type = res.Content.Headers.ContentType?.MediaType;
        return type is not null && type.StartsWith("text/html", StringComparison.OrdinalIgnoreCase) ? WebPage : null;
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient http, HttpMethod method, Uri uri, CancellationToken ct, bool firstByte = false)
    {
        var req = new HttpRequestMessage(method, uri);
        if (firstByte) req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(0, 0);
        return http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
    }
}
