using System.Net;
using System.Text;
using Kino.Core.Media;

namespace Kino.Core.Tests;

public class LinkProbeTests
{
    private static HttpClient Client(Func<HttpRequestMessage, HttpResponseMessage> answer) =>
        new(new StubHandler(req => Task.FromResult(answer(req))));

    private static HttpResponseMessage Answer(HttpStatusCode status, string type = "video/mp4") =>
        new(status) { Content = new StringContent("", Encoding.UTF8, type) };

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
    public async Task A_web_page_is_called_a_web_page()
    {
        var reason = await LinkProbe.ExplainAsync(Client(_ => Answer(HttpStatusCode.OK, "text/html")), "https://site.test/watch");
        Assert.Equal(LinkProbe.WebPage, reason);
    }

    [Fact]
    public async Task A_video_says_nothing_more()
    {
        Assert.Null(await LinkProbe.ExplainAsync(Client(_ => Answer(HttpStatusCode.OK)), "https://cdn.test/film.mp4"));
    }

    [Fact]
    public async Task Without_HEAD_the_first_byte_is_asked_for()
    {
        var seen = new List<(HttpMethod, string?)>();
        var reason = await LinkProbe.ExplainAsync(Client(req =>
        {
            seen.Add((req.Method, req.Headers.Range?.ToString()));
            return req.Method == HttpMethod.Head ? Answer(HttpStatusCode.MethodNotAllowed) : Answer(HttpStatusCode.Gone);
        }), "https://cdn.test/film.mp4");
        Assert.Equal([(HttpMethod.Head, null), (HttpMethod.Get, "bytes=0-0")], seen);
        Assert.Equal("The link answered 410 Gone: the video isn't there any more.", reason);
    }

    [Fact]
    public async Task No_answer_is_a_network_error()
    {
        var http = new HttpClient(new StubHandler(_ => throw new HttpRequestException("No such host is known.")));
        Assert.Equal(LinkProbe.NetworkError, await LinkProbe.ExplainAsync(http, "https://nowhere.test/film.mp4"));
    }

    [Fact]
    public async Task A_slow_server_keeps_the_general_text()
    {
        var http = new HttpClient(new StubHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30), ct);
            return Answer(HttpStatusCode.OK);
        }));
        Assert.Null(await LinkProbe.ExplainAsync(http, "https://slow.test/film.mp4", TimeSpan.FromMilliseconds(100)));
    }

    [Fact]
    public async Task Only_web_links_are_asked_about()
    {
        Assert.Null(await LinkProbe.ExplainAsync(Client(_ => throw new InvalidOperationException()), "C:\\films\\film.mp4"));
    }
}
