using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Kino.Core;

public enum LogLevel { Debug, Info, Warn, Error, Fatal }

/// <summary>
/// The persistent log file (0.6.1, owner request: crash evidence). One file per run in the Logs folder,
/// <c>kino-&lt;yyyyMMdd-HHmmss&gt;-&lt;pid&gt;.log</c>; the last <see cref="LogFiles.KeepRuns"/> runs and at most
/// <see cref="LogFiles.MaxTotalBytes"/> are kept, and a file stops at <see cref="LogFiles.MaxFileBytes"/> with a note. Never
/// shown in the UI. Lines: <c>2026-12-13T10:15:42.123Z +05:30 INFO  player  text</c>. Every line passes
/// <see cref="LogText.Scrub"/> (secret query values, invite codes in theatre paths, tokens) before it is written.
/// <para>
/// Writing never blocks the caller: lines go to a bounded queue (<see cref="QueueLimit"/>; when it is full the line is
/// counted and dropped) and a background thread writes them, flushing at least every second and at once for the
/// person's actions and what the window showed (ui, use; <see cref="FlushesAtOnce"/>), warnings, errors and crashes.
/// Safe from any thread (libmpv's callbacks included). <see cref="Flush"/> waits, bounded, for the
/// queue to reach the disk (a crash handler calls it before the process dies).
/// </para>
/// </summary>
public static class Log
{
    public const int QueueLimit = 20_000;

    private static LogWriter? _writer;

    /// <summary>The file being written, or null before <see cref="Start"/> (or when it couldn't be created).</summary>
    public static string? FilePath => _writer?.Path;

    /// <summary>Lines dropped because the queue was full.</summary>
    public static long Dropped => _writer?.Dropped ?? 0;

    /// <summary>
    /// Starts the log in <paramref name="folder"/> (created if needed), prunes old runs, and writes the first line. Does
    /// nothing if already started. Never throws: without a file, lines are dropped.
    /// </summary>
    public static string? Start(string folder, DateTime? now = null)
    {
        if (_writer is not null) return _writer.Path;
        try
        {
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, LogFiles.NameFor(now ?? DateTime.Now, Environment.ProcessId));
            LogFiles.Prune(folder, keep: path);
            _writer = new LogWriter(path);
            return path;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    public static void Debug(string area, string text) => Write(LogLevel.Debug, area, text);
    public static void Info(string area, string text) => Write(LogLevel.Info, area, text);
    public static void Warn(string area, string text) => Write(LogLevel.Warn, area, text);
    public static void Error(string area, string text) => Write(LogLevel.Error, area, text);

    /// <summary>A caught exception, with its type, message and stack (and inner exceptions).</summary>
    public static void Exception(string area, Exception e, string? context = null, LogLevel level = LogLevel.Error) =>
        Write(level, area, (context is null ? "" : context + ": ") + LogText.Exception(e));

    public static void Write(LogLevel level, string area, string text) =>
        _writer?.Enqueue(LogText.Line(DateTimeOffset.Now, level, area, text), level, FlushesAtOnce(level, area));

    /// <summary>
    /// Lines written to the disk at once rather than within the second (0.6.2): warnings and worse, and what the person did
    /// and what the window showed (<c>ui</c>, <c>use</c>; a few lines a minute), so a crash that ends Kino without a
    /// handler (XAML's fail-fast) still leaves the last of them in the file. Everything else waits for the next second.
    /// </summary>
    public static bool FlushesAtOnce(LogLevel level, string area) => level >= LogLevel.Warn || area is "ui" or "use";

    /// <summary>Waits (at most <paramref name="timeout"/>) until every queued line is on disk. True if it got there.</summary>
    public static bool Flush(TimeSpan timeout) => _writer?.Flush(timeout) ?? true;

    /// <summary>
    /// For a crash in progress: the line is queued and flushed; if the writer doesn't get there in time, it is appended to
    /// the file directly (the writer shares the file for this).
    /// </summary>
    public static void Fatal(string area, string text)
    {
        if (_writer is not { } w) return;
        string line = LogText.Line(DateTimeOffset.Now, LogLevel.Fatal, area, text);
        w.Enqueue(line, LogLevel.Fatal);
        if (!w.Flush(TimeSpan.FromSeconds(1))) w.AppendDirect(line);
    }

    /// <summary>Ends the log: the last lines are written and the file closed. Later lines are dropped.</summary>
    public static void Stop(TimeSpan timeout)
    {
        var w = _writer;
        if (w is null) return;
        w.Close(timeout);
    }
}

/// <summary>The Logs folder's files: naming, and keeping the last runs within the size budget.</summary>
public static class LogFiles
{
    public const int KeepRuns = 10;
    public const long MaxTotalBytes = 50L * 1024 * 1024;
    public const long MaxFileBytes = 20L * 1024 * 1024;
    public const int KeepDumps = 3;

    /// <summary>"kino-20261213-101542-4242.log".</summary>
    public static string NameFor(DateTime local, int pid) =>
        $"kino-{local.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}-{pid.ToString(CultureInfo.InvariantCulture)}.log";

    /// <summary>A dump next to the run's log: "kino-20261213-101542-4242-crash.dmp" (or "-hang").</summary>
    public static string DumpNameFor(string logPath, string kind) => Path.GetFileNameWithoutExtension(logPath) + $"-{kind}.dmp";

    /// <summary>
    /// Deletes old runs: logs beyond the newest <see cref="KeepRuns"/> (counting <paramref name="keep"/>, the new one),
    /// dumps beyond the newest <see cref="KeepDumps"/>, then the oldest files until the folder is within
    /// <see cref="MaxTotalBytes"/>. <paramref name="keep"/> is never deleted. Best effort.
    /// </summary>
    public static void Prune(string folder, string? keep = null, int keepRuns = KeepRuns, long maxTotal = MaxTotalBytes, int keepDumps = KeepDumps)
    {
        try
        {
            var dir = new DirectoryInfo(folder);
            if (!dir.Exists) return;
            bool Kept(FileInfo f) => keep is not null && string.Equals(f.FullName, Path.GetFullPath(keep), StringComparison.OrdinalIgnoreCase);
            var logs = dir.GetFiles("kino-*.log").OrderByDescending(f => f.Name, StringComparer.Ordinal).ToList();
            int room = keep is not null && !logs.Any(Kept) ? keepRuns - 1 : keepRuns;
            foreach (var f in logs.Where(f => !Kept(f)).Skip(Math.Max(0, room))) TryDelete(f);
            foreach (var f in dir.GetFiles("kino-*.dmp").OrderByDescending(f => f.Name, StringComparer.Ordinal).Skip(keepDumps)) TryDelete(f);
            var rest = dir.GetFiles("kino-*.*").Where(f => f.Exists).OrderBy(f => f.Name, StringComparer.Ordinal).ToList();
            long total = rest.Sum(f => f.Length);
            foreach (var f in rest)
            {
                if (total <= maxTotal) break;
                if (Kept(f)) continue;
                total -= f.Length;
                TryDelete(f);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* best effort */ }
    }

    private static void TryDelete(FileInfo f)
    {
        try { f.Delete(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>How log lines are made, and what never reaches the file.</summary>
public static partial class LogText
{
    /// <summary>Query values that are secrets in links (signed URLs, Drive's confirm form, API keys); "id" is kept.</summary>
    public static readonly string[] SecretParams = ["at", "token", "key", "sig", "signature", "password", "uuid", "api_key", "access_token", "auth", "claim"];

    [GeneratedRegex(@"(?i)([?&;](?:at|token|key|sig|signature|password|uuid|api_key|access_token|auth|claim)=)[^&#\s""']+")]
    private static partial Regex SecretQuery();

    /// <summary>Invite codes in theatre paths (/screens/CODE/…, /resolve/CODE) and kino://join/theatre/CODE.</summary>
    [GeneratedRegex(@"(?i)(/screens/|/resolve/|kino://join/[^/\s]+/|/join/[^/\s]+/)[A-Za-z0-9-]{3,}")]
    private static partial Regex CodeInPath();

    /// <summary>JSON fields that hold a secret or an invite code ("code":"7K3QXM", "token":"…").</summary>
    [GeneratedRegex(@"(?i)(""(?:code|token|claim|password|key|signature)""\s*:\s*"")[^""]*("")")]
    private static partial Regex SecretJson();

    [GeneratedRegex(@"(?i)\b(Bearer|Authorization:?)\s+[A-Za-z0-9._~+/=-]{8,}")]
    private static partial Regex BearerToken();

    /// <summary>A Windows path's folders (they hold the user's name): only the last part is kept.</summary>
    [GeneratedRegex(@"(?i)\b[A-Z]:\\(?:[^\\/:*?""<>|\r\n]+\\)+")]
    private static partial Regex WindowsFolders();

    /// <summary>
    /// YouTube's stream and caption links (googlevideo.com, youtube.com/api/timedtext): signed, and they name the viewer's
    /// IP address, so their whole query goes (native YouTube, 0.7.0).
    /// </summary>
    [GeneratedRegex(@"(?i)(https?://[^\s/""'?]*(?:googlevideo\.com|youtube\.com/api/timedtext|youtube\.com/api/manifest)[^\s?""']*)\?[^\s""';,]*")]
    private static partial Regex YouTubeStream();

    /// <summary>Just a link's scheme, host and path (no query at all): "https://rr1---sn-x.googlevideo.com/videoplayback".</summary>
    public static string HostAndPath(string? url)
    {
        if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out var u)) return "a link";
        return $"{u.Scheme}://{u.Host}{u.AbsolutePath}";
    }

    /// <summary>Removes what must never be in the log from a line (secrets in links, invite codes, tokens).</summary>
    public static string Scrub(string text)
    {
        if (text.Contains('?') && (text.Contains("googlevideo", StringComparison.OrdinalIgnoreCase) || text.Contains("youtube.com/api/", StringComparison.OrdinalIgnoreCase)))
            text = YouTubeStream().Replace(text, "$1?…");
        if (text.Contains('=')) text = SecretQuery().Replace(text, "$1***");
        if (text.Contains('/')) text = CodeInPath().Replace(text, "$1***");
        if (text.Contains('"')) text = SecretJson().Replace(text, "$1***$2");
        if (text.Contains(":\\", StringComparison.Ordinal)) text = WindowsFolders().Replace(text, "…\\");
        if (text.Contains("earer", StringComparison.Ordinal) || text.Contains("uthorization", StringComparison.Ordinal))
            text = BearerToken().Replace(text, "$1 ***");
        return text;
    }

    /// <summary>
    /// A menu item's words for the log (0.6.2) with each of <paramref name="names"/> (a person's or a role's name in it,
    /// "Yes, make Alex the host") replaced by "…", longest first; at most 60 characters.
    /// </summary>
    public static string Redact(string? text, IEnumerable<string?> names)
    {
        string s = text ?? "";
        foreach (string name in names.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n!.Trim()).Distinct().OrderByDescending(n => n.Length))
            s = s.Replace(name, "…", StringComparison.OrdinalIgnoreCase);
        return s.Length > 60 ? s[..60] + "…" : s;
    }

    /// <summary>"2026-12-13T10:15:42.123Z +05:30 WARN  player  text" (UTC with the local offset; one line, scrubbed).</summary>
    public static string Line(DateTimeOffset now, LogLevel level, string area, string text)
    {
        var offset = now.Offset;
        string sign = offset < TimeSpan.Zero ? "-" : "+";
        string zone = $"{sign}{Math.Abs(offset.Hours):00}:{Math.Abs(offset.Minutes):00}";
        string lvl = level switch { LogLevel.Debug => "DEBUG", LogLevel.Info => "INFO ", LogLevel.Warn => "WARN ", LogLevel.Error => "ERROR", _ => "FATAL" };
        string body = Scrub(text).Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\r", "\n", StringComparison.Ordinal)
            .Replace("\n", "\n    ", StringComparison.Ordinal); // continuation lines (stacks) indented under their line
        return $"{now.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fff", CultureInfo.InvariantCulture)}Z {zone} {lvl} {area,-8} {body}";
    }

    /// <summary>
    /// A link as the log shows it: scheme, host, path and the query with secret values replaced by "***"
    /// (<see cref="SecretParams"/>); user name and password in the link are dropped. A local file is "a file (.mkv)".
    /// </summary>
    public static string Url(string? pathOrUrl)
    {
        if (string.IsNullOrEmpty(pathOrUrl)) return "(none)";
        if (!pathOrUrl.Contains("://", StringComparison.Ordinal))
            return $"a file ({(Path.GetExtension(pathOrUrl) is { Length: > 0 } ext ? ext.ToLowerInvariant() : "no extension")})";
        if (!Uri.TryCreate(pathOrUrl, UriKind.Absolute, out var u)) return "a link that isn't valid";
        var sb = new StringBuilder().Append(u.Scheme).Append("://").Append(u.Host);
        if (!u.IsDefaultPort) sb.Append(':').Append(u.Port.ToString(CultureInfo.InvariantCulture));
        sb.Append(u.AbsolutePath);
        if (u.Query.Length > 1)
        {
            var parts = u.Query[1..].Split('&').Select(p =>
            {
                int eq = p.IndexOf('=');
                string k = eq < 0 ? p : p[..eq];
                return SecretParams.Contains(k, StringComparer.OrdinalIgnoreCase) && eq >= 0 ? $"{k}=***" : p;
            });
            sb.Append('?').Append(string.Join("&", parts));
        }
        return Scrub(sb.ToString());
    }

    /// <summary>Just where a link goes: its host ("drive.usercontent.google.com"), or "a file".</summary>
    public static string Host(string? pathOrUrl) =>
        pathOrUrl is not null && pathOrUrl.Contains("://", StringComparison.Ordinal) && Uri.TryCreate(pathOrUrl, UriKind.Absolute, out var u) ? u.Host : "a file";

    /// <summary>An exception with its inner exceptions and stack, as one (multi-line) text.</summary>
    public static string Exception(Exception e)
    {
        try { return e.ToString(); }
        catch (Exception) { return $"{e.GetType().FullName}: {e.Message}"; }
    }
}

/// <summary>The background writer behind <see cref="Log"/> (one per run; internal for tests).</summary>
internal sealed class LogWriter
{
    private readonly ConcurrentQueue<string> _queue = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly ManualResetEventSlim _idle = new(true);
    private readonly Thread _thread;
    private readonly FileStream _file;
    private readonly StreamWriter _out;
    private readonly long _maxBytes;
    private readonly int _queueLimit;
    private readonly Lock _fileGate = new();
    private int _queued;
    private long _dropped, _droppedUnnoted;
    private volatile bool _urgent, _closing, _closed, _capped;

    public string Path { get; }
    public long Dropped => Interlocked.Read(ref _dropped);

    public LogWriter(string path, long maxBytes = LogFiles.MaxFileBytes, int queueLimit = Log.QueueLimit)
    {
        Path = path;
        _maxBytes = maxBytes;
        _queueLimit = queueLimit;
        // Shared, so a crash handler can still append when this thread can't.
        _file = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        _out = new StreamWriter(_file, new UTF8Encoding(false)) { AutoFlush = false, NewLine = "\r\n" };
        _thread = new Thread(Run) { IsBackground = true, Name = "kino-log", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    public void Enqueue(string line, LogLevel level, bool atOnce = false)
    {
        if (_closed) return;
        if (Interlocked.Increment(ref _queued) > _queueLimit && level < LogLevel.Warn)
        {
            Interlocked.Decrement(ref _queued);
            Interlocked.Increment(ref _dropped);
            Interlocked.Increment(ref _droppedUnnoted);
            return;
        }
        _idle.Reset();
        _queue.Enqueue(line);
        if (level >= LogLevel.Warn || atOnce)
        {
            _urgent = true;
            _wake.Set();
        }
        else if (Volatile.Read(ref _queued) > 256) _wake.Set();
    }

    public bool Flush(TimeSpan timeout)
    {
        if (_closed || Thread.CurrentThread == _thread) return true;
        _urgent = true;
        _wake.Set();
        return _idle.Wait(timeout);
    }

    /// <summary>Appends a line without the writer thread (a crash where the writer didn't answer in time).</summary>
    public void AppendDirect(string line)
    {
        try
        {
            using var f = new FileStream(Path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            var bytes = Encoding.UTF8.GetBytes(line + "\r\n");
            f.Write(bytes);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public void Close(TimeSpan timeout)
    {
        if (_closing) return;
        _closing = true;
        _wake.Set();
        _thread.Join(timeout);
    }

    private void Run()
    {
        try
        {
            while (true)
            {
                _wake.WaitOne(TimeSpan.FromSeconds(1)); // at least once a second
                bool closing = _closing;
                bool wrote = Drain();
                if (wrote || _urgent) FlushFile();
                _urgent = false;
                if (_queue.IsEmpty) _idle.Set();
                if (closing && _queue.IsEmpty) break;
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or UnauthorizedAccessException)
        {
            // The disk refused: nothing more is written, and nobody waits for it.
        }
        finally
        {
            _closed = true;
            _idle.Set();
            lock (_fileGate)
            {
                try { _out.Dispose(); }
                catch (Exception e) when (e is IOException or ObjectDisposedException) { }
            }
        }
    }

    private bool Drain()
    {
        bool wrote = false;
        lock (_fileGate)
        {
            while (_queue.TryDequeue(out var line))
            {
                Interlocked.Decrement(ref _queued);
                if (_capped && !line.Contains(" FATAL ", StringComparison.Ordinal) && !line.Contains(" ERROR ", StringComparison.Ordinal)) continue;
                if (!_capped && _file.Length + line.Length > _maxBytes)
                {
                    _capped = true;
                    _out.WriteLine(LogText.Line(DateTimeOffset.Now, LogLevel.Warn, "log",
                        $"this file reached {_maxBytes / (1024 * 1024)} MB: only errors are written from here on"));
                }
                if (_capped && _file.Length > _maxBytes + 1024 * 1024) continue; // even errors stop 1 MB past the cap
                long dropped = Interlocked.Exchange(ref _droppedUnnoted, 0);
                if (dropped > 0) _out.WriteLine(LogText.Line(DateTimeOffset.Now, LogLevel.Warn, "log", $"{dropped} lines dropped (too many at once)"));
                _out.WriteLine(line);
                wrote = true;
            }
        }
        return wrote;
    }

    private void FlushFile()
    {
        lock (_fileGate) _out.Flush();
    }
}
