using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Kino.Core.Media;

/// <summary>One track of the loaded file, from libmpv's <c>track-list</c>.</summary>
public sealed record MediaTrack(int Id, string Type, string? Title, string? Lang, string? Codec, int? Channels, bool Selected, bool External, bool Default,
    bool? Forced = null, string? ExternalFile = null)
{
    /// <summary>"Commentary · ENG · ac3 · 6 ch", or "Track 2".</summary>
    public string Label
    {
        get
        {
            string channels = Channels is int ch ? $"{ch} ch" : "";
            string label = string.Join(" · ", new[] { Title, Lang?.ToUpperInvariant(), Codec, channels }.Where(x => !string.IsNullOrEmpty(x)));
            return label.Length > 0 ? label : $"Track {Id}";
        }
    }

    /// <summary>For the log: "audio 2 (eng, ac3, 6 ch, selected)" (no title: it can be a name).</summary>
    public string LogText =>
        $"{Type} {Id} ({string.Join(", ", new[] { Lang, Codec, Channels is int c ? $"{c} ch" : null, External ? "external" : null, Selected ? "selected" : null }.Where(x => !string.IsNullOrEmpty(x)))})";
}

/// <summary>
/// The rules Kino follows with libmpv (0.6.1, the owner's reports of track switches that froze or crashed Kino on links,
/// and of missing sound): reading the track list from one observed property instead of dozens of calls on the UI thread,
/// per-file options that put the track choice back to automatic for each file, a browser-like user agent for Google's
/// download hosts, which of libmpv's log messages reach the log file, and what to do when the sound output fails.
/// </summary>
public static class MpvRules
{
    /// <summary>libmpv's <c>track-list</c> (as JSON, what a string read of the property gives) as tracks; empty if it can't be read.</summary>
    public static IReadOnlyList<MediaTrack> ParseTracks(string? json)
    {
        var list = new List<MediaTrack>();
        if (string.IsNullOrWhiteSpace(json)) return list;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;
            foreach (var t in doc.RootElement.EnumerateArray())
            {
                if (t.ValueKind != JsonValueKind.Object || !t.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.Number || !idEl.TryGetInt32(out int id)) continue;
                string? Str(string name) => t.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                bool Flag(string name) => t.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
                int? channels = t.TryGetProperty("demux-channel-count", out var ch) && ch.ValueKind == JsonValueKind.Number && ch.TryGetInt32(out int n) ? n : null;
                bool? forced = t.TryGetProperty("forced", out var fo) && fo.ValueKind is JsonValueKind.True or JsonValueKind.False ? fo.GetBoolean() : null;
                list.Add(new MediaTrack(id, Str("type") ?? "", Str("title"), Str("lang"), Str("codec"), channels, Flag("selected"), Flag("external"), Flag("default"),
                    forced, Str("external-filename")));
            }
        }
        catch (JsonException) { /* an unreadable list is an empty one */ }
        return list;
    }

    /// <summary>libmpv's <c>chapter-list</c> (JSON: title and time each) as (time, title), in its order; empty if unreadable.</summary>
    public static IReadOnlyList<(double Time, string? Title)> ParseChapters(string? json)
    {
        var list = new List<(double, string?)>();
        if (string.IsNullOrWhiteSpace(json)) return list;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;
            foreach (var c in doc.RootElement.EnumerateArray())
            {
                if (c.ValueKind != JsonValueKind.Object || !c.TryGetProperty("time", out var t) || t.ValueKind != JsonValueKind.Number || !t.TryGetDouble(out double time) || !double.IsFinite(time)) continue;
                list.Add((time, c.TryGetProperty("title", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null));
            }
        }
        catch (JsonException) { }
        return list;
    }

    /// <summary>
    /// A track id to choose again after a file loaded (the viewer's earlier choice for this item), only if this file has
    /// that track; otherwise null and libmpv's own choice stands. Never a track that isn't there (that silences the sound).
    /// </summary>
    public static int? Reapply(IReadOnlyList<MediaTrack> tracks, string type, int? chosen) =>
        chosen is int id && tracks.Any(t => t.Type == type && t.Id == id) && !tracks.Any(t => t.Type == type && t.Id == id && t.Selected) ? id : null;

    /// <summary>A track that exists in the list (so selecting it can't leave the file without sound or subtitles).</summary>
    public static bool Exists(IReadOnlyList<MediaTrack> tracks, string type, int id) => tracks.Any(t => t.Type == type && t.Id == id);

    /// <summary>A browser's user agent, for hosts that answer a player's request differently from a browser's.</summary>
    public const string BrowserUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    /// <summary>libmpv's own user agent, which every other link gets.</summary>
    public const string PlayerUserAgent = "libmpv";

    /// <summary>Google's download hosts (Drive and googleusercontent.com) get a browser's user agent; everything else libmpv's.</summary>
    public static string UserAgentFor(string? url)
    {
        if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var u)) return PlayerUserAgent;
        string host = u.Host.ToLowerInvariant();
        bool google = host is "drive.google.com" or "docs.google.com" or "drive.usercontent.google.com" || host.EndsWith(".googleusercontent.com", StringComparison.Ordinal);
        return google ? BrowserUserAgent : PlayerUserAgent;
    }

    /// <summary>
    /// The options <c>loadfile</c> gives each file (they last for that file only): audio and subtitle choice back to
    /// automatic, since a track chosen during the last file otherwise carried over to the next one, where that track id may
    /// not exist (no sound at all; checked offscreen with libmpv 0.42); and the user agent for the link.
    /// </summary>
    public static string LoadOptions(string pathOrUrl)
    {
        var sb = new StringBuilder("aid=auto,sid=auto");
        if (pathOrUrl.Contains("://", StringComparison.Ordinal)) sb.Append(",user-agent=").Append(Escape(UserAgentFor(pathOrUrl)));
        return sb.ToString();
    }

    /// <summary>A value in libmpv's key=value lists, escaped by length ("%5%a,b c") so commas and spaces stay in it.</summary>
    public static string Escape(string value) => $"%{Encoding.UTF8.GetByteCount(value).ToString(CultureInfo.InvariantCulture)}%{value}";

    // ---- libmpv's log ---------------------------------------------------------------------------------------

    /// <summary>The modules whose verbose ("v") messages are kept while a track change is in progress.</summary>
    public static readonly string[] TrackModules = ["ffmpeg", "stream", "demux", "vd", "ad", "ao", "sub", "cplayer", "lavf", "file", "cache"];

    /// <summary>
    /// Whether a libmpv log message goes to the log file: everything at info and above; verbose ones only during a track
    /// change, and only from <see cref="TrackModules"/> (a prefix such as "ao/wasapi" counts as "ao").
    /// </summary>
    public static bool Keep(string? prefix, string? level, bool trackChange)
    {
        if (level is "fatal" or "error" or "warn" or "info") return true;
        if (level != "v" || !trackChange || prefix is null) return false;
        string module = prefix.Split('/')[0];
        return TrackModules.Contains(module, StringComparer.Ordinal) || prefix.StartsWith("ffmpeg", StringComparison.Ordinal);
    }

    /// <summary>The log file's level for a libmpv level.</summary>
    public static LogLevel LevelOf(string? level) => level switch
    {
        "fatal" or "error" => LogLevel.Error,
        "warn" => LogLevel.Warn,
        "info" => LogLevel.Info,
        _ => LogLevel.Debug,
    };

    /// <summary>The sound output couldn't start (libmpv's words for it), from a log message.</summary>
    public static bool IsAudioOutputFailure(string? prefix, string? text)
    {
        if (text is null) return false;
        return text.Contains("Could not open/initialize audio device", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Failed to initialize audio driver", StringComparison.OrdinalIgnoreCase)
            || (prefix is not null && prefix.StartsWith("ao", StringComparison.Ordinal) && text.Contains("init failed", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The sound output started ("AO: [wasapi] 48000Hz stereo 2ch float").</summary>
    public static bool IsAudioOutputStarted(string? text) => text is not null && text.StartsWith("AO: [", StringComparison.Ordinal);
}

/// <summary>What to try when the sound output fails (0.6.1): WASAPI explicitly, then libmpv's default list, then give up and say so.</summary>
public enum AudioFallbackStep { UseWasapi, UseDefault, GiveUp, Wait }

/// <summary>
/// The sound output's fallback (owner report: "sometimes audio doesn't work"): the first failure retries with
/// <c>ao=wasapi</c>, the next with libmpv's default list (and the default device), then Kino stops trying for this file
/// and says so. Failures less than <see cref="MinGapMs"/> apart count as one (libmpv logs several lines per failure). A
/// start that works, or a new file, begins again.
/// </summary>
public sealed class AudioFallback
{
    public const long MinGapMs = 3000;
    private int _attempts;
    private long _lastAt = long.MinValue / 2;

    public int Attempts => _attempts;

    public AudioFallbackStep OnFailure(long nowMs)
    {
        if (nowMs - _lastAt < MinGapMs) return AudioFallbackStep.Wait;
        _lastAt = nowMs;
        _attempts++;
        return _attempts switch
        {
            1 => AudioFallbackStep.UseWasapi,
            2 => AudioFallbackStep.UseDefault,
            3 => AudioFallbackStep.GiveUp,
            _ => AudioFallbackStep.Wait,
        };
    }

    public void Reset()
    {
        _attempts = 0;
        _lastAt = long.MinValue / 2;
    }
}
