using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Kino.Core;

/// <summary>
/// Diagnostics log (roadmap C-19.8), the same format as the web client's: what this device received (anchors, items,
/// playlist, viewer statuses, errors), sent (commands), and did (clock syncs, sync zones, seeks, play, pause, speed,
/// loads, and jumps the player made by itself). Kept in memory only, the last <see cref="Max"/> entries; it holds no file
/// names (they are replaced by "…"). Saved by the user from Screen settings.
/// </summary>
public static class Diag
{
    public const int Max = 3000;
    private static readonly Lock Gate = new();
    private static readonly Queue<string> Lines = new();
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static readonly JsonSerializerOptions Readable = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static int Count { get { lock (Gate) return Lines.Count; } }

    public static void Add(string kind, string text)
    {
        string line = $"{DateTime.UtcNow:yyyy-MM-ddTHH:mm:ss.fffZ} {Clock.Elapsed.TotalSeconds,9:0.000} {kind,-7} {text}";
        lock (Gate)
        {
            Lines.Enqueue(line);
            while (Lines.Count > Max) Lines.Dequeue();
        }
        ToLog(kind, text);
    }

    private static long _zoneLoggedAt = long.MinValue / 2;
    private static int _zoneQuiet;

    /// <summary>
    /// Every entry also goes to the log file (<see cref="Log"/>), already free of names. Zone changes are debounced there
    /// (at most one line every 2 s, with how many changes it stands for), so a flapping zone doesn't fill the file.
    /// </summary>
    private static void ToLog(string kind, string text)
    {
        if (kind == "zone")
        {
            long now = Environment.TickCount64;
            if (now - Interlocked.Read(ref _zoneLoggedAt) < 2000)
            {
                Interlocked.Increment(ref _zoneQuiet);
                return;
            }
            Interlocked.Exchange(ref _zoneLoggedAt, now);
            int quiet = Interlocked.Exchange(ref _zoneQuiet, 0);
            if (quiet > 0) text += $" (and {quiet} quicker changes before it)";
        }
        var level = kind is "JUMP" ? LogLevel.Warn
            : text.Contains("failed", StringComparison.OrdinalIgnoreCase) || text.Contains("refused", StringComparison.OrdinalIgnoreCase) ? LogLevel.Warn
            : LogLevel.Info;
        Log.Write(level, kind, text);
    }

    public static void Clear() { lock (Gate) Lines.Clear(); }

    /// <summary>The log with a header (one "# " line each).</summary>
    public static string Text(IEnumerable<string> header)
    {
        var sb = new StringBuilder();
        foreach (var h in header) sb.Append("# ").AppendLine(h);
        lock (Gate) foreach (var l in Lines) sb.AppendLine(l);
        return sb.ToString();
    }

    /// <summary>A value as short JSON, with file and item names replaced by "…".</summary>
    public static string Short(object? value, int max = 300)
    {
        string json;
        try
        {
            var node = JsonSerializer.SerializeToNode(value, Protocol.ProtocolInfo.Json);
            Scrub(node);
            json = node?.ToJsonString(Readable) ?? "null";
        }
        catch (Exception e) when (e is JsonException or NotSupportedException or InvalidOperationException)
        {
            json = value?.ToString() ?? "null";
        }
        return json.Length <= max ? json : json[..(max - 1)] + "…";
    }

    /// <summary>
    /// Fields a log line never shows (C-19.8): names (people and files), chat text, GIF titles and secrets. The same
    /// list as the web client (`core/diag.ts`).
    /// </summary>
    public static readonly HashSet<string> ScrubbedKeys = new(StringComparer.OrdinalIgnoreCase)
        { "name", "fileName", "fromName", "by", "text", "title", "password", "claim", "token" };

    private static void Scrub(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var key in o.Select(p => p.Key).ToList())
                {
                    if (ScrubbedKeys.Contains(key)) o[key] = "…";
                    else Scrub(o[key]);
                }
                break;
            case JsonArray a:
                foreach (var item in a) Scrub(item);
                break;
        }
    }
}
