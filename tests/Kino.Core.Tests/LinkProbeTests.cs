using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Kino.Core.Media;

namespace Kino.Core.Tests;

public class LinkProbeTests
{
    private const string DriveName = "Spider-Man 2 (2004) 1080p 10bit BluRay 60FPS x265 HEVC [Org Hindi DVD DD 5.1 + English DD 5.1] ESub - ViiR.mkv";
    private const string DriveLink = "https://drive.usercontent.google.com/download?id=abc&export=download&confirm=t";

    private static HttpClient Client(Func<HttpRequestMessage, HttpResponseMessage> answer) =>
        new(new StubHandler(req => Task.FromResult(answer(req))));

    private static HttpResponseMessage Answer(HttpStatusCode status, string? type = "video/mp4", string body = "x", string? disposition = null)
    {
        var content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
        if (type is not null) content.Headers.ContentType = MediaTypeHeaderValue.Parse(type);
        if (disposition is not null) content.Headers.TryAddWithoutValidation("Content-Disposition", disposition);
        return new HttpResponseMessage(status) { Content = content };
    }

    /// <summary>Google Drive's download link as measured: HEAD is an empty HTML page, a ranged GET is the video.</summary>
    private static HttpResponseMessage Drive(HttpRequestMessage req) => req.Method == HttpMethod.Head
        ? Answer(HttpStatusCode.OK, "text/html", body: "")
        : Answer(HttpStatusCode.PartialContent, "application/octet-stream", body: "\u001aE\u00df\u00a3",
                 disposition: $"attachment; filename=\"{DriveName}\"");

    [Fact]
    public async Task A_Drive_link_is_a_video_named_by_the_server()
    {
        var seen = new List<(HttpMethod, string?)>();
        var answer = await LinkProbe.ProbeAsync(Client(req =>
        {
            seen.Add((req.Method, req.Headers.Range?.ToString()));
            return Drive(req);
        }), DriveLink);
        Assert.Equal(LinkKind.Video, answer.Kind);
        Assert.Equal(DriveName, answer.FileName);
        Assert.Equal([(HttpMethod.Head, null), (HttpMethod.Get, "bytes=0-1023")], seen);
        Assert.Null(LinkProbe.Explain(answer)); // nothing to say against it
    }

    [Fact]
    public async Task A_plain_video_server_needs_only_HEAD()
    {
        int requests = 0;
        var answer = await LinkProbe.ProbeAsync(Client(req => { requests++; return Answer(HttpStatusCode.OK); }), "https://cdn.test/film.mp4");
        Assert.Equal(LinkKind.Video, answer.Kind);
        Assert.Null(answer.FileName);
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task A_web_page_is_a_web_page_only_when_the_GET_agrees()
    {
        var answer = await LinkProbe.ProbeAsync(Client(_ => Answer(HttpStatusCode.OK, "text/html; charset=utf-8", "<!DOCTYPE html><html>")), "https://site.test/watch");
        Assert.Equal(LinkKind.WebPage, answer.Kind);
        Assert.Equal(LinkProbe.WebPage, await LinkProbe.ExplainAsync(Client(_ => Answer(HttpStatusCode.OK, "text/html")), "https://site.test/watch"));
    }

    [Fact]
    public async Task An_HTML_body_without_a_type_is_a_web_page()
    {
        var answer = await LinkProbe.ProbeAsync(Client(_ => Answer(HttpStatusCode.OK, null, "\n  <html><head>")), "https://site.test/page");
        Assert.Equal(LinkKind.WebPage, answer.Kind);
    }

    [Fact]
    public async Task No_type_and_a_binary_body_is_a_video()
    {
        var answer = await LinkProbe.ProbeAsync(Client(_ => Answer(HttpStatusCode.OK, null, "\0\0\0 ftypisom")), "https://cdn.test/film");
        Assert.Equal(LinkKind.Video, answer.Kind);
    }

    [Fact]
    public async Task A_refusal_is_named_with_its_status()
    {
        var reason = await LinkProbe.ExplainAsync(Client(_ => Answer(HttpStatusCode.Forbidden)), "https://cdn.test/film.mp4");
        Assert.Equal("The link answered 403 Forbidden: it may be private, expired, or blocked on your network.", reason);
    }

    [Fact]
    public async Task A_missing_video_says_it_isnt_there()
    {
        var reason = await LinkProbe.ExplainAsync(Client(_ => Answer(HttpStatusCode.NotFound)), "https://cdn.test/film.mp4");
        Assert.Equal("The link answered 404 Not Found: the video isn't there any more.", reason);
    }

    [Fact]
    public async Task A_HEAD_refused_but_a_GET_served_is_a_video()
    {
        // Links signed for GET only (cloud storage) refuse HEAD.
        var answer = await LinkProbe.ProbeAsync(Client(req => req.Method == HttpMethod.Head
            ? Answer(HttpStatusCode.Forbidden) : Answer(HttpStatusCode.PartialContent, "video/webm")), "https://bucket.test/film.webm?sig=1");
        Assert.Equal(LinkKind.Video, answer.Kind);
    }

    [Fact]
    public async Task Without_HEAD_the_ranged_GET_decides()
    {
        var seen = new List<(HttpMethod, string?)>();
        var reason = await LinkProbe.ExplainAsync(Client(req =>
        {
            seen.Add((req.Method, req.Headers.Range?.ToString()));
            return req.Method == HttpMethod.Head ? Answer(HttpStatusCode.MethodNotAllowed) : Answer(HttpStatusCode.Gone);
        }), "https://cdn.test/film.mp4");
        Assert.Equal([(HttpMethod.Head, null), (HttpMethod.Get, "bytes=0-1023")], seen);
        Assert.Equal("The link answered 410 Gone: the video isn't there any more.", reason);
    }

    [Fact]
    public async Task A_HEAD_that_breaks_off_leaves_it_to_the_GET()
    {
        var answer = await LinkProbe.ProbeAsync(Client(req => req.Method == HttpMethod.Head
            ? throw new HttpRequestException("connection reset") : Answer(HttpStatusCode.PartialContent, "video/mp4")), "https://cdn.test/film.mp4");
        Assert.Equal(LinkKind.Video, answer.Kind);
    }

    [Fact]
    public async Task A_web_looking_HEAD_with_a_GET_that_fails_is_never_refused()
    {
        var answer = await LinkProbe.ProbeAsync(Client(req => req.Method == HttpMethod.Head
            ? Answer(HttpStatusCode.OK, "text/html", "") : throw new HttpRequestException("reset")), DriveLink);
        Assert.Equal(LinkKind.Unknown, answer.Kind);
        Assert.Null(LinkProbe.Explain(answer));
    }

    [Fact]
    public async Task No_answer_is_a_network_error()
    {
        var http = new HttpClient(new StubHandler(_ => throw new HttpRequestException("No such host is known.")));
        var answer = await LinkProbe.ProbeAsync(http, "https://nowhere.test/film.mp4");
        Assert.Equal(LinkKind.Unreachable, answer.Kind);
        Assert.Equal(LinkProbe.NetworkError, LinkProbe.Explain(answer));
    }

    [Fact]
    public async Task A_server_that_ignores_Range_is_not_downloaded()
    {
        var body = new EndlessStream();
        var http = Client(req => req.Method == HttpMethod.Head
            ? Answer(HttpStatusCode.OK, null, "")
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) });
        var answer = await LinkProbe.ProbeAsync(http, "https://old.test/film.avi");
        Assert.Equal(LinkKind.Video, answer.Kind);
        Assert.InRange(body.BytesRead, 1, 64 * 1024); // a few KB at most (StreamContent may buffer a little), never the file
    }

    [Fact]
    public async Task A_slow_server_keeps_the_general_text()
    {
        var http = new HttpClient(new StubHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30), ct);
            return Answer(HttpStatusCode.OK);
        }));
        var answer = await LinkProbe.ProbeAsync(http, "https://slow.test/film.mp4", TimeSpan.FromMilliseconds(100));
        Assert.Equal(LinkKind.Unknown, answer.Kind);
        Assert.Null(LinkProbe.Explain(answer));
    }

    [Fact]
    public async Task Only_web_links_are_asked_about()
    {
        Assert.Null(await LinkProbe.ExplainAsync(Client(_ => throw new InvalidOperationException()), "C:\\films\\film.mp4"));
    }

    [Fact]
    public async Task The_probe_asks_as_libmpv_does()
    {
        string? agent = null;
        await LinkProbe.ProbeAsync(Client(req => { agent = req.Headers.UserAgent.ToString(); return Answer(HttpStatusCode.OK); }), "https://cdn.test/film.mp4");
        Assert.Equal(LinkProbe.UserAgent, agent);
    }

    [Theory]
    [InlineData("<!doctype html>", true)]
    [InlineData("\uFEFF  <HTML lang=en>", true)]
    [InlineData("<head><title>", true)]
    [InlineData("\u001aE\u00df\u00a3", false)]
    [InlineData("", false)]
    [InlineData("<?xml version=\"1.0\"?><MPD>", false)]
    public void Html_is_told_from_its_first_bytes(string start, bool html) =>
        Assert.Equal(html, LinkProbe.LooksLikeHtml(Encoding.UTF8.GetBytes(start)));

    /// <summary>A body that never ends, counting what was read.</summary>
    private sealed class EndlessStream : Stream
    {
        public long BytesRead;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => BytesRead; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            Array.Fill(buffer, (byte)0x47, offset, count);
            BytesRead += count;
            return count;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
