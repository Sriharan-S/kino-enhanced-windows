using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Kino.Core.Media;

namespace Kino.Core.Tests;

public class GoogleDriveTests
{
    private const string Id = "1AbCdEfGhIjKlMnOpQrStUvWxYz012345";
    private const string Direct = $"https://drive.usercontent.google.com/download?id={Id}&export=download&confirm=t";

    // ---- The link conversion ---------------------------------------------------------------------------

    [Theory]
    [InlineData($"https://drive.google.com/file/d/{Id}/view?usp=sharing")]
    [InlineData($"https://drive.google.com/file/d/{Id}/view")]
    [InlineData($"https://drive.google.com/file/d/{Id}/preview")]
    [InlineData($"https://drive.google.com/file/d/{Id}")]
    [InlineData($"https://drive.google.com/file/d/{Id}/edit?usp=drive_link")]
    [InlineData($"https://drive.google.com/file/u/0/d/{Id}/view")]
    [InlineData($"https://drive.google.com/open?id={Id}")]
    [InlineData($"https://drive.google.com/uc?id={Id}&export=download")]
    [InlineData($"https://drive.google.com/uc?export=download&id={Id}")]
    [InlineData($"https://docs.google.com/uc?id={Id}&export=download")]
    [InlineData($"https://docs.google.com/file/d/{Id}/edit")]
    [InlineData($"  https://drive.google.com/file/d/{Id}/view  ")]
    public void Every_share_link_becomes_the_direct_download_link(string link) =>
        Assert.Equal(Direct, GoogleDrive.DirectLink(link));

    [Fact]
    public void The_resource_key_is_kept()
    {
        Assert.Equal($"{Direct}&resourcekey=0-AbC_d",
            GoogleDrive.DirectLink($"https://drive.google.com/file/d/{Id}/view?usp=sharing&resourcekey=0-AbC_d"));
        Assert.Equal($"{Direct}&resourcekey=0-xyz", GoogleDrive.DirectLink($"https://drive.google.com/open?id={Id}&resourcekey=0-xyz"));
    }

    [Theory]
    [InlineData("https://example.com/file/d/abcdefghijklmnop/view")]
    [InlineData("https://drive.google.com/drive/folders/1AbCdEfGhIjKlMnOpQrStUvWxYz")]
    [InlineData("https://docs.google.com/document/d/1AbCdEfGhIjKlMnOpQrStUvWxYz/edit")]
    [InlineData("https://drive.google.com/open")]
    [InlineData("https://drive.google.com/file/d/short/view")]
    [InlineData(Direct)] // already direct: used as it is
    [InlineData("not a link")]
    [InlineData("ftp://drive.google.com/file/d/1AbCdEfGhIjKlMnOpQrStUvWxYz/view")]
    public void Other_links_are_left_alone(string link) => Assert.Null(GoogleDrive.DirectLink(link));

    [Fact]
    public void A_folder_is_named_as_one()
    {
        Assert.True(GoogleDrive.IsFolder("https://drive.google.com/drive/folders/1AbCdEfGhIjKlMnOpQrStUvWxYz"));
        Assert.False(GoogleDrive.IsFolder($"https://drive.google.com/file/d/{Id}/view"));
        Assert.True(GoogleDrive.IsDrive(Direct));
        Assert.False(GoogleDrive.IsDrive("https://example.com/video.mp4"));
    }

    // ---- What Drive's answer means -----------------------------------------------------------------------

    private static HttpClient Client(Func<HttpRequestMessage, HttpResponseMessage> answer) =>
        new(new StubHandler(req => Task.FromResult(answer(req))));

    private static HttpResponseMessage Page(string html, HttpStatusCode status = HttpStatusCode.OK, string? finalUrl = null)
    {
        var res = new HttpResponseMessage(status) { Content = new StringContent(html, Encoding.UTF8, "text/html") };
        if (finalUrl is not null) res.RequestMessage = new HttpRequestMessage(HttpMethod.Get, finalUrl);
        return res;
    }

    private static HttpResponseMessage File(string name)
    {
        var content = new ByteArrayContent([0x1a, 0x45, 0xdf, 0xa3]);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse("application/octet-stream");
        content.Headers.TryAddWithoutValidation("Content-Disposition", $"attachment; filename=\"{name}\"");
        return new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = content };
    }

    private static Task<GoogleDrive.Resolved?> Resolve(Func<HttpRequestMessage, HttpResponseMessage> answer) =>
        GoogleDrive.ResolveAsync(Client(answer), $"https://drive.google.com/file/d/{Id}/view?usp=sharing", TimeSpan.FromSeconds(5));

    [Fact]
    public async Task A_public_file_is_the_converted_link_named_by_the_server()
    {
        var seen = new List<string>();
        var r = await Resolve(req =>
        {
            seen.Add($"{req.Method} {req.RequestUri}");
            return req.Method == HttpMethod.Head ? Page("") : File("Film (2004).mkv");
        });
        Assert.NotNull(r);
        Assert.Equal(Direct, r.Url);
        Assert.Equal(DriveOutcome.File, r.Outcome);
        Assert.Null(r.Problem);
        Assert.Equal("Film (2004).mkv", r.Answer.FileName);
        Assert.All(seen, s => Assert.EndsWith(Direct, s)); // only the direct link is asked, never the share page
    }

    [Fact]
    public async Task A_private_file_says_it_isnt_public()
    {
        var bySignIn = await Resolve(_ => Page("<!DOCTYPE html><html><head><title>Sign in - Google Accounts</title>",
            finalUrl: "https://accounts.google.com/v3/signin/identifier?continue=x"));
        Assert.Equal(DriveOutcome.NotPublic, bySignIn!.Outcome);
        Assert.Equal(GoogleDrive.NotPublicText, bySignIn.Problem);

        var byPage = await Resolve(_ => Page("<!DOCTYPE html><html><head><title>Google Drive</title></head><body>You need access. Request access"));
        Assert.Equal(DriveOutcome.NotPublic, byPage!.Outcome);

        var refused = await Resolve(_ => Page("<html>forbidden", HttpStatusCode.Forbidden));
        Assert.Equal(DriveOutcome.NotPublic, refused!.Outcome);
    }

    [Fact]
    public async Task A_download_limit_says_so()
    {
        var r = await Resolve(_ => Page("<!DOCTYPE html><html><head><title>Google Drive - Quota exceeded</title></head><body>Too many users have viewed or downloaded this file recently."));
        Assert.Equal(DriveOutcome.DownloadLimit, r!.Outcome);
        Assert.StartsWith("Google Drive won't serve this file right now (download limit)", r.Problem);

        var limited = await Resolve(_ => Page("<html><title>Google Drive - Quota exceeded</title>", HttpStatusCode.Forbidden));
        Assert.Equal(DriveOutcome.DownloadLimit, limited!.Outcome);
    }

    [Fact]
    public async Task The_page_is_read_past_its_first_kilobyte_but_a_file_never_is()
    {
        string padding = new(' ', 4000);
        var r = await Resolve(_ => Page($"<!DOCTYPE html><html><head>{padding}<title>Google Drive - Quota exceeded</title>"));
        Assert.Equal(DriveOutcome.DownloadLimit, r!.Outcome);
        var file = await LinkProbe.ProbeAsync(Client(_ => File("x.mkv")), Direct, TimeSpan.FromSeconds(5), pageBytes: GoogleDrive.PageBytes);
        Assert.Null(file.Page);
    }

    private const string VirusPage = $"""
        <!DOCTYPE html><html><head><title>Google Drive - Virus scan warning</title></head><body>
        <p>Google Drive can't scan this file for viruses.</p>
        <form id="download-form" action="https://drive.usercontent.google.com/download" method="get">
        <input type="submit" value="Download anyway"/>
        <input type="hidden" name="id" value="{Id}"><input type="hidden" name="export" value="download">
        <input type="hidden" name="confirm" value="t"><input type="hidden" name="uuid" value="5f1e-22aa"></form></body></html>
        """;

    [Fact]
    public async Task A_virus_scan_page_with_a_form_is_confirmed_once()
    {
        var r = await Resolve(req => req.RequestUri!.Query.Contains("uuid=") ? File("Big.mkv") : Page(VirusPage));
        Assert.Equal(DriveOutcome.File, r!.Outcome);
        Assert.Equal($"https://drive.usercontent.google.com/download?id={Id}&export=download&confirm=t&uuid=5f1e-22aa", r.Url);
        Assert.Equal("Big.mkv", r.Answer.FileName);
    }

    [Fact]
    public async Task A_virus_scan_page_that_cant_be_confirmed_says_so()
    {
        var noForm = await Resolve(_ => Page("<html><title>Google Drive - Virus scan warning</title><p>Google Drive can't scan this file for viruses."));
        Assert.Equal(DriveOutcome.VirusScan, noForm!.Outcome);
        Assert.Equal(GoogleDrive.VirusScanText, noForm.Problem);

        var stillAPage = await Resolve(_ => Page(VirusPage));
        Assert.Equal(DriveOutcome.VirusScan, stillAPage!.Outcome);
        Assert.Equal(Direct, stillAPage.Url);
    }

    [Fact]
    public async Task A_missing_file_or_another_page()
    {
        Assert.Equal(DriveOutcome.NotFound, (await Resolve(_ => Page("<html>Not found", HttpStatusCode.NotFound)))!.Outcome);
        Assert.Equal(DriveOutcome.WebPage, (await Resolve(_ => Page("<!doctype html><html><body>Something else")))!.Outcome);
        Assert.Equal(GoogleDrive.WebPageText, GoogleDrive.Explain(DriveOutcome.WebPage));
    }

    [Fact]
    public async Task No_answer_never_refuses_the_link()
    {
        var r = await Resolve(_ => throw new HttpRequestException("offline"));
        Assert.Equal(DriveOutcome.File, r!.Outcome); // offline: added anyway; libmpv says why if it doesn't play
        Assert.Null(await GoogleDrive.ResolveAsync(Client(_ => File("x")), "https://example.com/v.mp4", TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public void The_confirm_link_needs_a_form_with_an_id() =>
        Assert.Null(GoogleDrive.ConfirmLink("<form action=\"https://drive.usercontent.google.com/download\"><input type=\"hidden\" name=\"x\" value=\"1\"></form>"));
}
