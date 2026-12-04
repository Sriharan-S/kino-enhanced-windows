using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Kino.Core.Tests;

public sealed class UpdaterTests : IDisposable
{
    private const string Base = "https://github.com/Sriharan-S/kino-enhanced-windows/releases/download/v0.2.0/";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "kino-update-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        // The portable test starts its stand-in Kino.exe, which may still hold its file for a moment.
        for (int i = 0; i < 20 && Directory.Exists(_dir); i++)
        {
            try { Directory.Delete(_dir, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(250); }
        }
    }

    [Theory]
    [InlineData(false, Architecture.X64, "Kino-Setup-x64.exe")]
    [InlineData(false, Architecture.Arm64, "Kino-Setup-arm64.exe")]
    [InlineData(true, Architecture.X86, "Kino-Portable-x86.zip")]
    [InlineData(true, Architecture.Arm, null)]
    public void Each_copy_updates_from_its_own_edition_and_architecture(bool portable, Architecture arch, string? expected) =>
        Assert.Equal(expected, Updater.AssetName(portable, arch));

    [Theory]
    [InlineData(Base + "Kino-Setup-x64.exe", true)]
    [InlineData("http://github.com/Sriharan-S/kino-enhanced-windows/releases/download/v0.2.0/Kino-Setup-x64.exe", false)]
    [InlineData("https://github.com/someone-else/kino-enhanced-windows/releases/download/v0.2.0/Kino-Setup-x64.exe", false)]
    [InlineData("https://evil.example/Sriharan-S/kino-enhanced-windows/releases/download/v0.2.0/Kino-Setup-x64.exe", false)]
    [InlineData("https://github.com:8443/Sriharan-S/kino-enhanced-windows/releases/download/v0.2.0/Kino-Setup-x64.exe", false)]
    [InlineData("https://user@github.com/Sriharan-S/kino-enhanced-windows/releases/download/v0.2.0/Kino-Setup-x64.exe", false)]
    public void Downloads_only_from_the_repository_releases(string url, bool trusted) =>
        Assert.Equal(trusted, Updater.IsTrustedUrl(new Uri(url)));

    [Fact]
    public void Checksums_are_read_in_sha256sum_format()
    {
        string a = new('a', 64), b = new('B', 64);
        var sums = Updater.ParseSums($"{a}  Kino-Setup-x64.exe\r\n{b} *Kino-Portable-x64.zip\nnot a line\n{a[..10]}  short.exe\n");
        Assert.Equal(2, sums.Count);
        Assert.Equal(a, sums["kino-setup-x64.exe"]);
        Assert.Equal(new string('b', 64), sums["Kino-Portable-x64.zip"]);
    }

    [Fact]
    public void Release_notes_lose_their_markdown()
    {
        string notes = Updater.PlainNotes("## 0.2.0\r\n\r\n### Added\n- **Updates** install from the app (`Check for updates`).\n  - nested [link](https://x.test)\n\n\n\nEnd");
        Assert.Equal("0.2.0\n\nAdded\n• Updates install from the app (Check for updates).\n  • nested link\n\nEnd", notes);
        Assert.EndsWith("…", Updater.PlainNotes(new string('x', 5000)));
    }

    [Fact]
    public void A_release_lists_its_notes_and_files()
    {
        string json = $$"""
            {"tag_name":"v0.2.0","html_url":"https://github.com/x/y/releases/tag/v0.2.0","draft":false,"prerelease":false,
             "body":"- fixed things","assets":[{"name":"Kino-Setup-x64.exe","browser_download_url":"{{Base}}Kino-Setup-x64.exe","size":42},
             {"name":"broken"}]}
            """;
        var release = Updates.Parse(JsonDocument.Parse(json).RootElement, "0.1.0")!;
        Assert.Equal("- fixed things", release.Notes);
        var asset = Assert.Single(release.Assets!);
        Assert.Equal(42, asset.Size);
        Assert.Same(asset, release.Find("kino-setup-x64.exe"));
    }

    [Fact]
    public async Task A_failed_check_is_told_apart_from_up_to_date()
    {
        var offline = new HttpClient(new StubHandler(_ => throw new HttpRequestException("offline")));
        Assert.True((await Updates.CheckAsync(offline, "0.1.0")).Failed);
        var error = new HttpClient(new StubHandler(_ => Task.FromResult(StubHandler.Json("{}", HttpStatusCode.Forbidden)))); // rate limit
        Assert.True((await Updates.CheckAsync(error, "0.1.0")).Failed);
        var none = new HttpClient(new StubHandler(_ => Task.FromResult(StubHandler.Json("{}", HttpStatusCode.NotFound))));
        Assert.False((await Updates.CheckAsync(none, "0.1.0")).Failed);
        var same = new HttpClient(new StubHandler(_ => Task.FromResult(StubHandler.Json("""{"tag_name":"v0.1.0"}"""))));
        var check = await Updates.CheckAsync(same, "0.1.0");
        Assert.False(check.Failed);
        Assert.Null(check.Newer);
    }

    private static readonly byte[] Payload = Encoding.UTF8.GetBytes(new string('k', 300_000));

    private static Updates.Release Release(string? assetUrl = null) => new(
        "0.2.0", new Uri(Base), "", [
            new Updates.Asset("Kino-Setup-x64.exe", new Uri(assetUrl ?? Base + "Kino-Setup-x64.exe"), Payload.Length),
            new Updates.Asset(Updater.SumsName, new Uri(Base + Updater.SumsName), 0),
        ]);

    private static HttpClient Server(string sums) => new(new StubHandler(r => Task.FromResult(
        r.RequestUri!.AbsolutePath.EndsWith(Updater.SumsName)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(sums) }
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Payload) })));

    private static string Sha(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    [Fact]
    public async Task A_download_that_matches_its_checksum_is_kept()
    {
        var progress = new List<double>();
        string path = await Updater.DownloadAsync(Server($"{Sha(Payload)}  Kino-Setup-x64.exe\n"), Release(), "Kino-Setup-x64.exe",
            new SyncProgress(progress), CancellationToken.None, _dir);
        Assert.Equal(Payload, await File.ReadAllBytesAsync(path));
        Assert.Equal(1.0, progress[^1]);
        Assert.False(File.Exists(path + ".part"));
    }

    [Fact]
    public async Task A_download_that_does_not_match_is_thrown_away()
    {
        var e = await Assert.ThrowsAsync<UpdateException>(() => Updater.DownloadAsync(Server($"{new string('0', 64)}  Kino-Setup-x64.exe\n"),
            Release(), "Kino-Setup-x64.exe", null, CancellationToken.None, _dir));
        Assert.Contains("checksum", e.Message);
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public async Task Missing_checksums_or_foreign_links_stop_the_update()
    {
        var http = Server($"{Sha(Payload)}  Something-else.exe\n");
        var unlisted = await Assert.ThrowsAsync<UpdateException>(() => Updater.DownloadAsync(http, Release(), "Kino-Setup-x64.exe", null, CancellationToken.None, _dir));
        Assert.Contains("don't list", unlisted.Message);
        var foreign = await Assert.ThrowsAsync<UpdateException>(() => Updater.DownloadAsync(http,
            Release("https://evil.example/Kino-Setup-x64.exe"), "Kino-Setup-x64.exe", null, CancellationToken.None, _dir));
        Assert.Contains("release page", foreign.Message);
        var noSums = new Updates.Release("0.2.0", new Uri(Base), "", [new Updates.Asset("Kino-Setup-x64.exe", new Uri(Base + "Kino-Setup-x64.exe"), 1)]);
        await Assert.ThrowsAsync<UpdateException>(() => Updater.DownloadAsync(http, noSums, "Kino-Setup-x64.exe", null, CancellationToken.None, _dir));
    }

    [Fact]
    public async Task A_refused_download_says_what_the_server_answered()
    {
        var blocked = new HttpClient(new StubHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden))));
        var e = await Assert.ThrowsAsync<UpdateException>(() => Updater.DownloadAsync(blocked, Release(), "Kino-Setup-x64.exe", null, CancellationToken.None, _dir));
        Assert.Contains("403", e.Message);
        Assert.Contains("proxy", e.Message);
    }

    [Fact]
    public void The_portable_script_keeps_the_data_folder_and_restarts_Kino()
    {
        Assert.Contains("robocopy.exe $From $To /E", Updater.PortableScript); // copies over, never mirrors (/MIR would delete Data)
        Assert.DoesNotContain("/MIR", Updater.PortableScript);
        Assert.Contains("Join-Path $To 'Kino.exe'", Updater.PortableScript);
    }

    [Fact]
    public async Task The_portable_update_copies_the_new_files_over_and_keeps_Data()
    {
        string hostname = Path.Combine(Environment.SystemDirectory, "hostname.exe"); // a harmless stand-in for Kino.exe
        string app = Path.Combine(_dir, "app");
        Directory.CreateDirectory(Path.Combine(app, "Data"));
        File.WriteAllText(Path.Combine(app, "Data", "keep.txt"), "mine");
        File.WriteAllText(Path.Combine(app, "README.txt"), "old");
        File.WriteAllText(Path.Combine(app, "gone-in-new-version.txt"), "old");
        File.Copy(hostname, Path.Combine(app, "Kino.exe"));

        string zip = Path.Combine(_dir, "work", "Kino-Portable-x64.zip");
        Directory.CreateDirectory(Path.GetDirectoryName(zip)!);
        using (var archive = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
        {
            System.IO.Compression.ZipFileExtensions.CreateEntryFromFile(archive, hostname, "Kino/Kino.exe");
            foreach (var (name, text) in new[] { ("Kino/README.txt", "new"), ("Kino/Assets/icon.txt", "icon"), ("Kino/portable", "") })
                using (var w = new StreamWriter(archive.CreateEntry(name).Open())) w.Write(text);
        }

        // The process to wait for: exits after about 2 s, like Kino closing.
        using var closing = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ping", "-n 3 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false })!;
        string failed = Path.Combine(_dir, "update-failed.txt");
        using var script = Updater.StartPortableUpdate(zip, app, closing.Id, failed)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        await script.WaitForExitAsync(timeout.Token);

        Assert.True(closing.HasExited); // waited for it
        Assert.Equal("new", File.ReadAllText(Path.Combine(app, "README.txt")));
        Assert.Equal("icon", File.ReadAllText(Path.Combine(app, "Assets", "icon.txt")));
        Assert.True(File.Exists(Path.Combine(app, "portable")));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(app, "Data", "keep.txt"))); // data kept
        Assert.True(File.Exists(Path.Combine(app, "gone-in-new-version.txt"))); // copies over, never mirrors
        Assert.False(File.Exists(failed));
    }

    private sealed class SyncProgress(List<double> into) : IProgress<double>
    {
        public void Report(double value) => into.Add(value);
    }
}
