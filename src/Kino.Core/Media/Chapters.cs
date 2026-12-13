using System.Security.Cryptography;
using System.Text;

namespace Kino.Core.Media;

/// <summary>One row of the Chapters drop-up: its start, the time as shown, and its name.</summary>
public sealed record ChapterRow(int Index, double Time, string TimeText, string Title)
{
    /// <summary>What a screen reader says for the row: "Chapter 3, Opening titles, 00:04:12".</summary>
    public string AccessibleName => $"Chapter {Index + 1}, {Title}, {TimeText}";
}

/// <summary>The Chapters drop-up's list (owner request 2026-12-13): only for items with chapters.</summary>
public static class ChapterList
{
    /// <summary>How far into a chapter its picture is taken: past a fade from black, not into the next chapter.</summary>
    public const double ThumbOffset = 3;

    /// <summary>
    /// The rows, in time order: chapters with an unknown time are left out, an untitled one is "Chapter n", and the time
    /// is shown as on the seek bar (hh:mm:ss).
    /// </summary>
    public static IReadOnlyList<ChapterRow> From(IReadOnlyList<(double Time, string? Title)> chapters)
    {
        var rows = new List<ChapterRow>();
        foreach (var (time, title) in chapters.Where(c => double.IsFinite(c.Time) && c.Time >= 0).OrderBy(c => c.Time))
        {
            int i = rows.Count;
            string name = string.IsNullOrWhiteSpace(title) ? $"Chapter {i + 1}" : title.Trim();
            rows.Add(new ChapterRow(i, time, TimeText.Format(time), name));
        }
        return rows;
    }

    /// <summary>The chapter playing at <paramref name="position"/> (the last one started), or -1 before the first.</summary>
    public static int Current(IReadOnlyList<ChapterRow> rows, double position)
    {
        int found = -1;
        foreach (var r in rows)
            if (r.Time <= position + 0.001) found = r.Index;
        return found;
    }

    /// <summary>The drop-up's pictures are this wide; each row is as tall as its picture (0.6.1).</summary>
    public const double ThumbWidth = 160;

    /// <summary>
    /// A row's picture height at <paramref name="width"/>: the picture's own shape (16:9 → 90, 2.35:1 → 68 at 160 wide), or
    /// the video's while the picture isn't there yet; 16:9 when neither is known or the shape is unlikely.
    /// </summary>
    public static double ThumbHeight(double width, double? aspect)
    {
        double a = aspect is double x && double.IsFinite(x) && x >= 0.5 && x <= 4 ? x : 16.0 / 9;
        return Math.Round(width / a);
    }

    /// <summary>The Chapters button's label (0.6.1): the chapter playing, or "Chapters" before the first one.</summary>
    public static string ButtonText(IReadOnlyList<ChapterRow> rows, int current) =>
        current >= 0 && current < rows.Count ? rows[current].Title : "Chapters";

    /// <summary>Where a chapter's picture is taken: <see cref="ThumbOffset"/> in, but at most halfway to the next chapter and before the end.</summary>
    public static double ThumbTime(IReadOnlyList<ChapterRow> rows, int index, double duration)
    {
        double start = rows[index].Time;
        double next = index + 1 < rows.Count ? rows[index + 1].Time : double.IsFinite(duration) && duration > 0 ? duration : start + 2 * ThumbOffset;
        double t = start + Math.Min(ThumbOffset, Math.Max(0, next - start) / 2);
        if (duration > 0 && double.IsFinite(duration)) t = Math.Min(t, Math.Max(0, duration - 0.5));
        return Math.Max(0, t);
    }
}

/// <summary>A source opened for taking pictures (one hidden libmpv instance in the app).</summary>
public interface IThumbnailSession : IDisposable
{
    /// <summary>Writes the picture at <paramref name="seconds"/> to <paramref name="path"/> (a small JPEG). False if it couldn't.</summary>
    Task<bool> CaptureAsync(double seconds, string path, CancellationToken ct);
}

/// <summary>Opens a source (a file path or a link) for <see cref="IThumbnailSession"/>.</summary>
public interface IThumbnailSource
{
    Task<IThumbnailSession?> OpenAsync(string source, CancellationToken ct);
}

/// <summary>
/// Chapter pictures for the drop-up (owner request 2026-12-13): taken in the background by a second, hidden player
/// (<see cref="IThumbnailSource"/>), one chapter after another in order, never on the UI thread and never from the
/// main player. Each picture is a small JPEG in a cache folder, named by the file and the time, so a file's pictures are
/// taken once; the folder is kept under <see cref="MaxCacheBytes"/> (oldest first). Starting another file, or
/// <see cref="Cancel"/>, stops the work in progress and closes the hidden player. Only the file names are kept in
/// memory; the drop-up loads the pictures it shows.
/// </summary>
public sealed class ChapterThumbs
{
    public const long MaxCacheBytes = 64L * 1024 * 1024;

    private readonly IThumbnailSource _source;
    private readonly string _dir;
    private readonly long _maxBytes;
    private CancellationTokenSource? _cts;
    private readonly object _gate = new();

    public ChapterThumbs(IThumbnailSource source, string cacheDir, long maxBytes = MaxCacheBytes)
    {
        _source = source;
        _dir = cacheDir;
        _maxBytes = maxBytes;
    }

    /// <summary>The key of the job running or done last (the file's key), or null.</summary>
    public string? Key { get; private set; }

    /// <summary>The cached picture of chapter <paramref name="index"/> at <paramref name="time"/> of the file with <paramref name="key"/>.</summary>
    public string PathFor(string key, int index, double time) =>
        Path.Combine(_dir, $"{Hash(key)}-{index:000}-{(long)Math.Round(time * 1000)}.jpg");

    /// <summary>
    /// Takes the pictures of <paramref name="times"/> for <paramref name="source"/> (cached under <paramref name="key"/>),
    /// calling <paramref name="ready"/> (index, path) for each as it is there, from a background thread; those already
    /// cached at once. Replaces any job in progress. Returns when all are done, or it is cancelled.
    /// </summary>
    public Task RunAsync(string source, string key, IReadOnlyList<double> times, Action<int, string> ready)
    {
        CancellationTokenSource cts;
        lock (_gate)
        {
            _cts?.Cancel();
            _cts = cts = new CancellationTokenSource();
            Key = key;
        }
        var missing = new List<int>();
        for (int i = 0; i < times.Count; i++)
        {
            string path = PathFor(key, i, times[i]);
            if (File.Exists(path)) ready(i, path);
            else missing.Add(i);
        }
        if (missing.Count == 0) return Task.CompletedTask;
        return Task.Run(() => TakeAsync(source, key, times, missing, ready, cts.Token));
    }

    private async Task TakeAsync(string source, string key, IReadOnlyList<double> times, List<int> missing, Action<int, string> ready, CancellationToken ct)
    {
        try
        {
            Directory.CreateDirectory(_dir);
            using var session = await _source.OpenAsync(source, ct);
            if (session is null) return;
            foreach (int i in missing)
            {
                ct.ThrowIfCancellationRequested();
                string path = PathFor(key, i, times[i]);
                string partial = path + ".part";
                bool ok;
                try { ok = await session.CaptureAsync(times[i], partial, ct); }
                catch (Exception e) when (e is IOException or InvalidOperationException) { ok = false; }
                ct.ThrowIfCancellationRequested();
                if (ok && File.Exists(partial))
                {
                    File.Move(partial, path, overwrite: true);
                    ready(i, path);
                }
                else TryDelete(partial);
            }
        }
        catch (OperationCanceledException) { /* another file, or the drop-up's item changed */ }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Diag.Add("chapters", $"pictures: {e.Message}"); }
        finally
        {
            Prune();
        }
    }

    /// <summary>Stops the job in progress (the item changed, Kino closing).</summary>
    public void Cancel()
    {
        lock (_gate)
        {
            _cts?.Cancel();
            _cts = null;
            Key = null;
        }
    }

    /// <summary>Keeps the cache folder under its size, deleting the least recently written pictures first.</summary>
    public void Prune()
    {
        try
        {
            if (!Directory.Exists(_dir)) return;
            var files = new DirectoryInfo(_dir).GetFiles("*.jpg").OrderByDescending(f => f.LastWriteTimeUtc).ToList();
            long total = 0;
            foreach (var f in files)
            {
                total += f.Length;
                if (total > _maxBytes) TryDelete(f.FullName);
            }
            foreach (var p in new DirectoryInfo(_dir).GetFiles("*.part").Where(f => f.LastWriteTimeUtc < DateTime.UtcNow.AddMinutes(-5)))
                TryDelete(p.FullName);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* best effort */ }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>A short, stable name for a file's key (its path or link never appears in the cache).</summary>
    public static string Hash(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16].ToLowerInvariant();
}
