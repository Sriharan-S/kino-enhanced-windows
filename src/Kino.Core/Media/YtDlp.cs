using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Kino.Core.Media;

/// <summary>
/// yt-dlp for native YouTube (docs §15.6, C-14.14): Kino ships yt-dlp (the official Windows build, which carries the
/// EJS scripts) and QuickJS-ng (yt-dlp needs a JavaScript runtime for YouTube's challenges) in its <c>yt-dlp</c> folder,
/// keeps a writable copy of yt-dlp in its data folder (updated at most once a day, <see cref="YtDlpUpdater"/>), and runs it
/// with <c>-J</c> off the UI thread, without a console window, with a time limit. Every step is logged: no secrets, links as
/// host and path only.
/// </summary>
public sealed partial class YtDlp
{
    /// <summary>The folder next to Kino.exe that holds the shipped files.</summary>
    public const string FolderName = "yt-dlp";

    /// <summary>A run that takes longer than this is stopped (and the video falls back to YouTube's own player).</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    public string ShippedExe { get; }
    public string Runtime { get; }
    public string WritableExe { get; }
    public string CacheDir { get; }

    /// <summary>One run (or update) at a time: an update never replaces the file while it runs.</summary>
    internal readonly SemaphoreSlim Gate = new(1, 1);

    public YtDlp(string appDir, string dataDir)
    {
        string folder = Path.Combine(appDir, FolderName);
        ShippedExe = Path.Combine(folder, "yt-dlp.exe");
        Runtime = Path.Combine(folder, "qjs.exe");
        WritableExe = Path.Combine(dataDir, FolderName, "yt-dlp.exe");
        CacheDir = Path.Combine(dataDir, FolderName, "cache");
    }

    /// <summary>The copy Kino ships and the data folder's, from Kino's own folders.</summary>
    public static YtDlp ForThisCopy() => new(AppContext.BaseDirectory, KinoPaths.DataRoot);

    /// <summary>Why native YouTube can't work on this PC (files missing), or null when it can.</summary>
    public string? Unavailable()
    {
        if (!File.Exists(ShippedExe) && !File.Exists(WritableExe)) return "yt-dlp isn't on this PC";
        if (!File.Exists(Runtime)) return "the JavaScript runtime yt-dlp needs isn't on this PC";
        return null;
    }

    /// <summary>The copy to run: the data folder's (made from the shipped one when missing), else the shipped one.</summary>
    public string Exe => File.Exists(WritableExe) ? WritableExe : ShippedExe;

    /// <summary>
    /// The arguments of one extraction: Kino's own settings only (no user config), QuickJS as the only runtime, the
    /// Windows certificate store (like the rest of Kino, so a company's TLS inspection works), the cache in Kino's folder.
    /// </summary>
    public static IReadOnlyList<string> Arguments(string videoId, string runtime, string cacheDir) =>
    [
        "--ignore-config", "--no-playlist", "--no-progress", "--no-colors",
        "--no-js-runtimes", "--js-runtimes", $"quickjs:{runtime}",
        "--compat-options", "no-certifi",
        "--cache-dir", cacheDir,
        "-J", "--", YouTube.WatchUrl(videoId),
    ];

    /// <summary>Runs yt-dlp for one video and reads its formats and captions. Throws <see cref="YtException"/> with the reason.</summary>
    public async Task<YtInfo> ExtractAsync(string videoId, CancellationToken ct = default)
    {
        if (Unavailable() is { } missing) throw new YtException(missing);
        await EnsureCopyAsync();
        await Gate.WaitAsync(ct);
        try
        {
            var sw = Stopwatch.StartNew();
            Log.Info("youtube", $"yt-dlp: extracting video {videoId}");
            var (exit, stdout, stderr) = await RunAsync(Exe, Arguments(videoId, Runtime, CacheDir), Timeout, ct);
            foreach (string line in LogLines(stderr)) Log.Info("youtube", $"yt-dlp: {line}");
            if (exit != 0)
            {
                string reason = Explain(stderr) ?? $"yt-dlp stopped with code {exit}";
                Log.Warn("youtube", $"yt-dlp failed after {sw.ElapsedMilliseconds} ms: {reason}");
                throw new YtException(reason);
            }
            var info = YtInfo.Parse(stdout);
            Log.Info("youtube", $"yt-dlp: {info.Formats.Count} formats, heights {string.Join("/", info.Heights)}, " +
                                $"{info.AudioLanguages.Count} audio language(s), {info.Captions.Count} caption track(s), {(info.IsLive ? "live" : "not live")} ({sw.ElapsedMilliseconds} ms)");
            if (info.IsLive) throw new YtException("it's a live stream");
            return info;
        }
        finally { Gate.Release(); }
    }

    /// <summary>yt-dlp's version (<c>--version</c>), or null if it won't start.</summary>
    public static async Task<string?> VersionOfAsync(string exe, CancellationToken ct = default)
    {
        try
        {
            var (exit, stdout, _) = await RunAsync(exe, ["--version"], TimeSpan.FromSeconds(30), ct);
            string v = stdout.Trim();
            return exit == 0 && VersionText().IsMatch(v) ? v : null;
        }
        catch (YtException) { return null; }
    }

    /// <summary>
    /// The writable copy: made from the shipped one when it is missing or older (a new Kino brings a newer yt-dlp). A copy
    /// that can't be made leaves the shipped one in use.
    /// </summary>
    public async Task EnsureCopyAsync()
    {
        if (!File.Exists(ShippedExe)) return;
        await Gate.WaitAsync();
        try
        {
            string? shipped = ShippedVersion();
            string? copy = File.Exists(WritableExe) ? YtDlpUpdater.ReadState(WritableExe).Version : null;
            if (File.Exists(WritableExe) && copy is not null && shipped is not null && CompareVersions(copy, shipped) >= 0) return;
            if (File.Exists(WritableExe) && (copy is null || shipped is null)) return; // nothing to compare: keep it
            Directory.CreateDirectory(Path.GetDirectoryName(WritableExe)!);
            string temp = WritableExe + ".copy";
            File.Copy(ShippedExe, temp, overwrite: true);
            File.Move(temp, WritableExe, overwrite: true);
            YtDlpUpdater.WriteState(WritableExe, YtDlpUpdater.ReadState(WritableExe) with { Version = shipped });
            Log.Info("youtube", $"yt-dlp {shipped ?? "?"} copied to the data folder");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn("youtube", $"yt-dlp couldn't be copied to the data folder ({e.GetType().Name}); the shipped copy is used");
        }
        finally { Gate.Release(); }
    }

    /// <summary>The shipped yt-dlp's version (version.txt beside it, written by the build), or null.</summary>
    public string? ShippedVersion()
    {
        try
        {
            string file = Path.Combine(Path.GetDirectoryName(ShippedExe)!, "version.txt");
            string v = File.Exists(file) ? File.ReadAllText(file).Trim() : "";
            return VersionText().IsMatch(v) ? v : null;
        }
        catch (IOException) { return null; }
    }

    /// <summary>yt-dlp's versions are dates ("2026.12.12", "2026.12.12.1"): compared part by part.</summary>
    public static int CompareVersions(string a, string b)
    {
        var pa = a.Split('.'); var pb = b.Split('.');
        for (int i = 0; i < Math.Max(pa.Length, pb.Length); i++)
        {
            long x = i < pa.Length && long.TryParse(pa[i], NumberStyles.None, CultureInfo.InvariantCulture, out var xa) ? xa : 0;
            long y = i < pb.Length && long.TryParse(pb[i], NumberStyles.None, CultureInfo.InvariantCulture, out var yb) ? yb : 0;
            if (x != y) return x.CompareTo(y);
        }
        return 0;
    }

    [GeneratedRegex(@"^\d{4}\.\d{1,2}\.\d{1,2}(\.\d+)?$")]
    internal static partial Regex VersionText();

    /// <summary>
    /// Runs a program with no console window, its output read as UTF-8, stopped (with its children) after
    /// <paramref name="timeout"/>. Throws <see cref="YtException"/> when it can't start or takes too long.
    /// </summary>
    public static async Task<(int Exit, string Stdout, string Stderr)> RunAsync(string exe, IEnumerable<string> args, TimeSpan timeout, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Path.GetDirectoryName(exe) ?? "",
        };
        foreach (string a in args) psi.ArgumentList.Add(a);
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        psi.Environment["PYTHONUTF8"] = "1";
        using var p = new Process { StartInfo = psi };
        try
        {
            if (!p.Start()) throw new YtException("yt-dlp didn't start");
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Warn("youtube", $"yt-dlp didn't start: {e.GetType().Name} {(e as System.ComponentModel.Win32Exception)?.NativeErrorCode}");
            throw new YtException("yt-dlp didn't start");
        }
        var stdout = p.StandardOutput.ReadToEndAsync(ct);
        var stderr = p.StandardError.ReadToEndAsync(ct);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        try
        {
            await p.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            if (ct.IsCancellationRequested) throw;
            throw new YtException($"yt-dlp took longer than {timeout.TotalSeconds:0} seconds");
        }
        return (p.ExitCode, await stdout, await stderr);
    }

    /// <summary>yt-dlp's messages worth logging: errors and warnings, scrubbed (links lose their query), at most 20 lines.</summary>
    public static IEnumerable<string> LogLines(string stderr) =>
        stderr.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("ERROR", StringComparison.Ordinal) || l.StartsWith("WARNING", StringComparison.Ordinal))
              .Where(l => !l.Contains("ffmpeg not found", StringComparison.OrdinalIgnoreCase)) // Kino doesn't need it: libmpv plays the streams
              .Select(l => LogText.Scrub(l.Length > 300 ? l[..300] + "…" : l)).Take(20);

    /// <summary>
    /// yt-dlp's error as a reason a person understands (for the notice "… couldn't open it directly ({reason})."), or null
    /// when it gave none.
    /// </summary>
    public static string? Explain(string stderr)
    {
        string? error = stderr.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith("ERROR", StringComparison.Ordinal));
        if (error is null) return null;
        string e = error.ToLowerInvariant();
        if (e.Contains("confirm your age") || e.Contains("age-restricted") || e.Contains("inappropriate for some users")) return "it's age-restricted, and YouTube wants a sign-in";
        if (e.Contains("not a bot") || e.Contains("sign in to confirm")) return "YouTube asked for a sign-in";
        if (e.Contains("members-only") || e.Contains("join this channel") || e.Contains("available to this channel's members")) return "it's for the channel's members";
        if (e.Contains("private video")) return "it's a private video";
        if (e.Contains("available in your country") || e.Contains("geo") || e.Contains("blocked it in your country")) return "it isn't available in this country";
        if (e.Contains("drm")) return "it's protected (DRM)";
        if (e.Contains("live event will begin") || e.Contains("premieres in") || e.Contains("this live")) return "it's a live stream";
        if (e.Contains("video unavailable") || e.Contains("has been removed") || e.Contains("is not available")) return "the video isn't available";
        if (e.Contains("unable to download") || e.Contains("connection") || e.Contains("timed out") || e.Contains("getaddrinfo") || e.Contains("ssl")) return "yt-dlp couldn't reach YouTube";
        if (e.Contains("n challenge") || e.Contains("signature") || e.Contains("js challenge") || e.Contains("javascript")) return "yt-dlp couldn't solve YouTube's challenge";
        string text = LogText.Scrub(error["ERROR:".Length..].Trim());
        if (text.StartsWith("[youtube]", StringComparison.Ordinal) && text.IndexOf(':') is int c and > 0) text = text[(c + 1)..].Trim();
        return text.Length == 0 ? null : $"yt-dlp: {(text.Length > 120 ? text[..120] + "…" : text)}";
    }
}

/// <summary>
/// Keeps the data folder's yt-dlp current (docs §15.6: "checked at most once a day; a failed update keeps the copy it
/// has"). Kino's own check, not yt-dlp's <c>-U</c> (which installs a build without a checksum after a warning): the latest
/// release's tag from github.com, its SHA2-256SUMS, this architecture's file, a SHA-256 check, a test run (<c>--version</c>
/// must print the tag), and only then the switch. Never while yt-dlp runs.
/// </summary>
public sealed class YtDlpUpdater(YtDlp ytDlp, HttpClient http)
{
    public static readonly TimeSpan Interval = TimeSpan.FromDays(1);
    public const string Releases = "https://github.com/yt-dlp/yt-dlp/releases";

    /// <summary>When the last check ran and the copy's version, beside the copy (update.json).</summary>
    public sealed record State(DateTimeOffset? LastCheck, string? Version);

    public static State ReadState(string exe)
    {
        try
        {
            string file = StateFile(exe);
            return File.Exists(file) ? JsonSerializer.Deserialize<State>(File.ReadAllText(file)) ?? new State(null, null) : new State(null, null);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new State(null, null); }
    }

    public static void WriteState(string exe, State state)
    {
        try { File.WriteAllText(StateFile(exe), JsonSerializer.Serialize(state)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn("youtube", $"yt-dlp's update state couldn't be saved ({e.GetType().Name})"); }
    }

    private static string StateFile(string exe) => Path.Combine(Path.GetDirectoryName(exe)!, "update.json");

    /// <summary>Due when never checked, or the last check is a day old (or in the future: the clock moved).</summary>
    public static bool Due(State state, DateTimeOffset now) =>
        state.LastCheck is not { } last || now - last >= Interval || last > now + TimeSpan.FromHours(1);

    /// <summary>yt-dlp's file for this processor: yt-dlp.exe (x64), yt-dlp_x86.exe, yt-dlp_arm64.exe.</summary>
    public static string? AssetName(Architecture arch) => arch switch
    {
        Architecture.X64 => "yt-dlp.exe",
        Architecture.X86 => "yt-dlp_x86.exe",
        Architecture.Arm64 => "yt-dlp_arm64.exe",
        _ => null,
    };

    /// <summary>The tag a "releases/latest" redirect points at (…/releases/tag/2026.12.12), or null.</summary>
    public static string? TagFromLocation(Uri? location)
    {
        if (location is null) return null;
        string path = location.IsAbsoluteUri ? location.AbsolutePath : location.OriginalString;
        int i = path.LastIndexOf("/tag/", StringComparison.Ordinal);
        string tag = i < 0 ? "" : Uri.UnescapeDataString(path[(i + 5)..]).Trim('/');
        return YtDlp.VersionText().IsMatch(tag) ? tag : null;
    }

    /// <summary>The SHA-256 of <paramref name="asset"/> in a SHA2-256SUMS file, or null.</summary>
    public static string? HashFor(string sums, string asset)
    {
        foreach (string raw in sums.Split('\n'))
        {
            var parts = raw.Trim().Split((char[])[' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && parts[1].TrimStart('*') == asset && parts[0].Length == 64 && parts[0].All(Uri.IsHexDigit))
                return parts[0].ToLowerInvariant();
        }
        return null;
    }

    /// <summary>Checks for a newer yt-dlp if a day has passed since the last check, and installs it. Never throws.</summary>
    public async Task<string> UpdateIfDueAsync(DateTimeOffset now, CancellationToken ct = default)
    {
        try
        {
            await ytDlp.EnsureCopyAsync();
            string exe = ytDlp.WritableExe;
            if (!File.Exists(exe)) return "no writable copy";
            var state = ReadState(exe);
            if (!Due(state, now)) return "checked less than a day ago";
            string result = await UpdateAsync(state, ct);
            WriteState(exe, ReadState(exe) with { LastCheck = now });
            Log.Info("youtube", $"yt-dlp update check: {result}");
            return result;
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            Log.Warn("youtube", $"yt-dlp update check failed ({e.GetType().Name}); the copy it has stays");
            try { WriteState(ytDlp.WritableExe, ReadState(ytDlp.WritableExe) with { LastCheck = now }); } catch (Exception) { }
            return "failed";
        }
    }

    private async Task<string> UpdateAsync(State state, CancellationToken ct)
    {
        string exe = ytDlp.WritableExe;
        string? current = state.Version ?? await YtDlp.VersionOfAsync(exe, ct);
        if (AssetName(RuntimeInformation.ProcessArchitecture) is not { } asset) return "no yt-dlp build for this processor";

        using var latest = new HttpRequestMessage(HttpMethod.Head, $"{Releases}/latest");
        using var noRedirect = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(20) };
        using var answer = await noRedirect.SendAsync(latest, ct);
        if (TagFromLocation(answer.Headers.Location) is not { } tag) return $"the latest release couldn't be found (HTTP {(int)answer.StatusCode})";
        if (current is not null && YtDlp.CompareVersions(tag, current) <= 0) return $"{current} is current";

        string sums = await http.GetStringAsync($"{Releases}/download/{tag}/SHA2-256SUMS", ct);
        if (HashFor(sums, asset) is not { } expected) return $"{tag} has no checksum for {asset}; not installed";
        string temp = exe + ".download";
        var bytes = await http.GetByteArrayAsync($"{Releases}/download/{tag}/{asset}", ct);
        string actual = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (actual != expected) return $"{tag} didn't match its checksum; not installed";
        await File.WriteAllBytesAsync(temp, bytes, ct);
        string? runs = await YtDlp.VersionOfAsync(temp, ct);
        if (runs != tag)
        {
            File.Delete(temp);
            return $"{tag} didn't start (it said {runs ?? "nothing"}); not installed";
        }
        await ytDlp.Gate.WaitAsync(ct);
        try
        {
            File.Move(temp, exe, overwrite: true);
            WriteState(exe, ReadState(exe) with { Version = tag });
        }
        finally { ytDlp.Gate.Release(); }
        return $"updated {current ?? "?"} → {tag}";
    }
}
