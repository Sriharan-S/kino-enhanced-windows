using Kino.Core;

namespace Kino.Core.Tests;

/// <summary>The log file (0.6.1): line format, what never reaches it, rotation, the background writer and dumps.</summary>
public class LogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "kino-log-tests-" + Guid.NewGuid().ToString("N"));

    public LogTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void LineHasUtcTimeWithLocalOffsetLevelAndArea()
    {
        var at = new DateTimeOffset(2026, 12, 13, 15, 45, 42, 123, TimeSpan.FromMinutes(330));
        Assert.Equal("2026-12-13T10:15:42.123Z +05:30 WARN  player   it stalled", LogText.Line(at, LogLevel.Warn, "player", "it stalled"));
        var west = new DateTimeOffset(2026, 1, 2, 3, 4, 5, 6, TimeSpan.FromHours(-7));
        Assert.StartsWith("2026-01-02T10:04:05.006Z -07:00 ERROR", LogText.Line(west, LogLevel.Error, "x", "y"));
    }

    [Fact]
    public void MultiLineTextIsIndentedUnderItsLine()
    {
        string line = LogText.Line(DateTimeOffset.UnixEpoch, LogLevel.Error, "app", "boom\r\n   at A.B()\n   at C.D()");
        Assert.Equal(3, line.Split('\n').Length);
        Assert.All(line.Split('\n').Skip(1), l => Assert.StartsWith("    ", l));
    }

    [Theory]
    [InlineData("https://cdn.example.com/v.mp4?token=abc123&id=42", "https://cdn.example.com/v.mp4?token=***&id=42")]
    [InlineData("https://drive.usercontent.google.com/download?id=1AbC_d-EfGhIjK&export=download&confirm=t&uuid=5f3e-11aa&at=APZ9",
                "https://drive.usercontent.google.com/download?id=1AbC_d-EfGhIjK&export=download&confirm=t&uuid=***&at=***")]
    [InlineData("https://s3.example.com/a/b.mkv?X-Amz-Date=1&sig=zz&Signature=yy&key=kk&password=pp",
                "https://s3.example.com/a/b.mkv?X-Amz-Date=1&sig=***&Signature=***&key=***&password=***")]
    [InlineData("https://user:secret@example.com:8443/path/film.webm", "https://example.com:8443/path/film.webm")]
    public void LinksKeepHostPathAndIdButNotSecrets(string url, string logged) => Assert.Equal(logged, LogText.Url(url));

    [Fact]
    public void LocalFilesShowOnlyTheirKind()
    {
        Assert.Equal("a file (.mkv)", LogText.Url(@"C:\Users\someone\Videos\Holiday 2026.MKV"));
        Assert.Equal("(none)", LogText.Url(null));
        Assert.Equal("a file", LogText.Host(@"D:\film.mp4"));
        Assert.Equal("drive.usercontent.google.com", LogText.Host("https://drive.usercontent.google.com/download?id=1"));
    }

    [Theory]
    [InlineData("send hello {\"token\":\"dev-tok-1\",\"name\":\"…\",\"password\":\"hunter2\",\"claim\":\"c1\"}", "dev-tok-1", "hunter2", "c1")]
    [InlineData("recv screen {\"code\":\"7K3QXM\",\"name\":\"…\"}", "7K3QXM")]
    [InlineData("GET https://theatre.example/screens/7K3QXM/ws ok", "7K3QXM")]
    [InlineData("GET https://theatre.example/resolve/7K3QXM", "7K3QXM")]
    [InlineData("opened kino://join/aurora/7K3QXM", "7K3QXM")]
    [InlineData("GET https://api.giphy.com/v1/gifs/search?api_key=GIPHYKEY123&q=cat", "GIPHYKEY123")]
    [InlineData("request with Authorization: Bearer abcdefghijklmnop", "abcdefghijklmnop")]
    public void SecretsAndCodesNeverReachALine(string text, params string[] secrets)
    {
        string line = LogText.Line(DateTimeOffset.UnixEpoch, LogLevel.Info, "net", text);
        foreach (var s in secrets) Assert.DoesNotContain(s, line);
    }

    [Fact]
    public void NamesFollowThePattern()
    {
        Assert.Equal("kino-20261213-091502-4242.log", LogFiles.NameFor(new DateTime(2026, 12, 13, 9, 15, 2), 4242));
        Assert.Equal("kino-20261213-091502-4242-crash.dmp", LogFiles.DumpNameFor(@"C:\x\kino-20261213-091502-4242.log", "crash"));
    }

    [Fact]
    public void PruneKeepsTheLastRunsAndTheBudget()
    {
        for (int i = 0; i < 14; i++) File.WriteAllText(Path.Combine(_dir, $"kino-202612{i + 1:00}-000000-1.log"), new string('x', 100));
        string current = Path.Combine(_dir, "kino-20261215-000000-9.log");
        LogFiles.Prune(_dir, keep: current, keepRuns: 10);
        var left = Directory.GetFiles(_dir, "kino-*.log").Select(Path.GetFileName).Order().ToList();
        Assert.Equal(9, left.Count); // nine old ones and the new one (not created yet) make ten
        Assert.Equal("kino-20261206-000000-1.log", left[0]);

        File.WriteAllText(current, new string('y', 500));
        LogFiles.Prune(_dir, keep: current, keepRuns: 10, maxTotal: 900);
        Assert.True(File.Exists(current));
        Assert.True(Directory.GetFiles(_dir).Sum(f => new FileInfo(f).Length) <= 900);
    }

    [Fact]
    public void PruneKeepsTheNewestDumps()
    {
        for (int i = 1; i <= 5; i++) File.WriteAllText(Path.Combine(_dir, $"kino-2026120{i}-000000-1-crash.dmp"), "d");
        LogFiles.Prune(_dir, keepDumps: 3);
        Assert.Equal(["kino-20261203-000000-1-crash.dmp", "kino-20261204-000000-1-crash.dmp", "kino-20261205-000000-1-crash.dmp"],
            Directory.GetFiles(_dir, "*.dmp").Select(f => Path.GetFileName(f)!).Order().ToArray());
    }

    [Fact]
    public void WriterWritesInOrderAndFlushesOnDemand()
    {
        string path = Path.Combine(_dir, "w.log");
        var w = new LogWriter(path);
        for (int i = 0; i < 500; i++) w.Enqueue($"line {i}", LogLevel.Info);
        Assert.True(w.Flush(TimeSpan.FromSeconds(5)));
        var lines = ReadShared(path);
        Assert.Equal(500, lines.Length);
        Assert.Equal("line 499", lines[^1]);
        w.Close(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void WriterStopsAtItsCapWithANoteButKeepsErrors()
    {
        string path = Path.Combine(_dir, "cap.log");
        var w = new LogWriter(path, maxBytes: 2000);
        for (int i = 0; i < 200; i++) w.Enqueue(LogText.Line(DateTimeOffset.UnixEpoch, LogLevel.Info, "x", $"filler {i}"), LogLevel.Info);
        w.Enqueue(LogText.Line(DateTimeOffset.UnixEpoch, LogLevel.Error, "x", "the error"), LogLevel.Error);
        w.Close(TimeSpan.FromSeconds(5));
        string text = File.ReadAllText(path);
        Assert.Contains("only errors are written from here on", text);
        Assert.Contains("the error", text);
        Assert.DoesNotContain("filler 199", text);
        Assert.True(new FileInfo(path).Length < 4000);
    }

    [Fact]
    public void WriterDropsQuietLinesWhenTheQueueIsFullButNotWarnings()
    {
        string path = Path.Combine(_dir, "q.log");
        var w = new LogWriter(path, queueLimit: 0);
        w.Enqueue("quiet", LogLevel.Info);
        w.Enqueue("loud", LogLevel.Warn);
        Assert.Equal(1, w.Dropped);
        w.Close(TimeSpan.FromSeconds(5));
        string text = File.ReadAllText(path);
        Assert.Contains("loud", text);
        Assert.DoesNotContain("quiet", text);
    }

    [Fact]
    public void ADumpOfAnotherProcessIsWritten()
    {
        if (!OperatingSystem.IsWindows()) return; // dbghelp is Windows' (the live job runs these on Linux)
        string path = Path.Combine(_dir, "test-hang.dmp");
        using var other = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ping.exe", ["-n", "30", "127.0.0.1"])
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        })!;
        try { Assert.True(CrashDump.Write(other.Id, path)); }
        finally { other.Kill(); }
        var info = new FileInfo(path);
        Assert.True(info.Length > 1024, $"dump is {info.Length} bytes");
        using var f = File.OpenRead(path);
        var magic = new byte[4];
        f.ReadExactly(magic);
        Assert.Equal("MDMP"u8.ToArray(), magic);
    }

    private static string[] ReadShared(string path)
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var r = new StreamReader(f);
        return r.ReadToEnd().Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
    }
}

public class LogPathTests
{
    [Fact]
    public void WindowsFoldersAreDroppedFromLines()
    {
        string line = LogText.Line(DateTimeOffset.UnixEpoch, LogLevel.Info, "mpv", @"Playing: C:\Users\someone\Videos\Holiday\film.mkv and D:\x\y.srt");
        Assert.DoesNotContain("someone", line);
        Assert.Contains(@"…\film.mkv", line);
        Assert.Contains(@"…\y.srt", line);
        Assert.Contains("%LOCALAPPDATA%", LogText.Line(DateTimeOffset.UnixEpoch, LogLevel.Info, "app", @"%LOCALAPPDATA%\Kino\Logs"));
    }
}

public class CrashDumpHelperTests
{
    [Fact]
    public void TheHelpersArgumentsRoundTrip()
    {
        var args = CrashDump.HelperArguments(4242, 17, (IntPtr)0x7ff6_1234_5678, @"C:\x\kino-1-crash.dmp");
        Assert.Equal(["--kino-dump", "4242", "17", 0x7ff6_1234_5678L.ToString(System.Globalization.CultureInfo.InvariantCulture), @"C:\x\kino-1-crash.dmp"], args);
        Assert.Null(CrashDump.RunHelper([]));
        Assert.Null(CrashDump.RunHelper(["--profile", "a"]));
        Assert.Equal(2, CrashDump.RunHelper(["--kino-dump", "x", "1", "0", "p"]));
        if (!OperatingSystem.IsWindows()) return;
        Assert.Equal(1, CrashDump.RunHelper(["--kino-dump", "0", "0", "0", Path.Combine(Path.GetTempPath(), "never.dmp")])); // no process 0 to dump
    }
}
