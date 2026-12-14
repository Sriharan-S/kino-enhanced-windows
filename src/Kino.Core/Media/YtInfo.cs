using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Kino.Core.Media;

/// <summary>One of a YouTube video's formats from yt-dlp's JSON (<c>-J</c>), in yt-dlp's order (worst first, best last).</summary>
public sealed record YtFormat(
    string Id, string Protocol, string? Ext, string? VCodec, string? ACodec, int? Width, int? Height, double? Fps,
    string? Language, int? LanguagePreference, int? AudioChannels, string? Note, string Url, bool HasDrm)
{
    /// <summary>Has a picture: a known video codec other than "none" (yt-dlp's <c>bv*</c>, unknown codecs left out).</summary>
    public bool HasVideo => VCodec is { Length: > 0 } v && v != "none";

    /// <summary>Has sound: a known audio codec other than "none".</summary>
    public bool HasAudio => ACodec is { Length: > 0 } a && a != "none";

    /// <summary>Sound only (yt-dlp's <c>ba</c>): no video at all and a known audio codec.</summary>
    public bool IsAudioOnly => VCodec == "none" && HasAudio;

    /// <summary>libmpv can open it: a plain download or HLS, no DRM, not a storyboard.</summary>
    public bool Playable => !HasDrm && Url.Length > 0 && Ext != "mhtml" && Protocol is "https" or "http" or "m3u8" or "m3u8_native";
}

/// <summary>A caption track: the uploader's, or YouTube's automatic captions in the video's own language.</summary>
public sealed record YtCaption(string Lang, string Title, bool Auto, string Url, string Ext);

/// <summary>One audio language of a video with several (YouTube's dubbed tracks), with its best format.</summary>
public sealed record YtAudioLanguage(string? Lang, string? Name, bool Original, YtFormat Format);

/// <summary>
/// What Kino needs of yt-dlp's JSON for one video (native YouTube, docs §15.6): its formats in yt-dlp's order, the audio
/// languages (original first), the captions (the uploader's, then automatic ones in the video's own language only), the
/// HTTP headers the stream hosts expect, and whether it is live.
/// </summary>
public sealed record YtInfo(
    string Id, string? Title, double? Duration, string? LiveStatus, string? Language,
    IReadOnlyList<YtFormat> Formats, IReadOnlyList<YtAudioLanguage> AudioLanguages, IReadOnlyList<YtCaption> Captions,
    IReadOnlyDictionary<string, string> Headers)
{
    /// <summary>The video's chapters (start in seconds, title), in order; empty without.</summary>
    public IReadOnlyList<(double Time, string? Title)> Chapters { get; init; } = [];

    /// <summary>
    /// The chapters as an FFmpeg metadata file for libmpv's <c>chapters-file</c> (the edl:// address has none of its own;
    /// libmpv's chapter-list can't be set as text), or null without any. Each runs to the next one (the last to the end).
    /// </summary>
    public string? ChaptersFile()
    {
        if (Chapters.Count == 0) return null;
        var sb = new StringBuilder(";FFMETADATA1\n");
        for (int i = 0; i < Chapters.Count; i++)
        {
            long start = (long)Math.Round(Chapters[i].Time * 1000);
            double endTime = i + 1 < Chapters.Count ? Chapters[i + 1].Time : Math.Max(Duration ?? 0, Chapters[i].Time + 1);
            long end = Math.Max(start + 1, (long)Math.Round(endTime * 1000));
            sb.Append("[CHAPTER]\nTIMEBASE=1/1000\nSTART=").Append(start.ToString(CultureInfo.InvariantCulture))
              .Append("\nEND=").Append(end.ToString(CultureInfo.InvariantCulture))
              .Append("\ntitle=").Append(FfEscape(Chapters[i].Title ?? "")).Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>FFmpeg metadata escapes = ; # and backslash with a backslash; a line break becomes a space.</summary>
    private static string FfEscape(string s)
    {
        var sb = new StringBuilder();
        foreach (char c in s)
        {
            if (c is '=' or ';' or '#' or '\\') sb.Append('\\').Append(c);
            else if (c is '\n' or '\r') sb.Append(' ');
            else sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>A live stream (or one about to start): Kino doesn't play these natively.</summary>
    public bool IsLive => LiveStatus is "is_live" or "is_upcoming" or "post_live";

    /// <summary>The picture heights the video offers (playable video formats), highest first.</summary>
    public IReadOnlyList<int> Heights =>
        [.. Formats.Where(f => f.Playable && f.HasVideo && f.Height is > 0).Select(f => f.Height!.Value).Distinct().OrderByDescending(h => h)];

    /// <summary>Parses yt-dlp's <c>-J</c> output. Throws <see cref="YtException"/> when it isn't a single video's JSON.</summary>
    public static YtInfo Parse(string json)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (JsonException) { throw new YtException("yt-dlp's answer couldn't be read"); }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new YtException("yt-dlp's answer couldn't be read");
            if (Str(root, "_type") is "playlist" || !root.TryGetProperty("formats", out var fs) || fs.ValueKind != JsonValueKind.Array)
                throw new YtException("yt-dlp found no video formats");

            var formats = new List<YtFormat>();
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in fs.EnumerateArray())
            {
                if (f.ValueKind != JsonValueKind.Object || Str(f, "url") is not { Length: > 0 } url) continue;
                var fmt = new YtFormat(
                    Str(f, "format_id") ?? "?", Str(f, "protocol") ?? "", Str(f, "ext"), Str(f, "vcodec"), Str(f, "acodec"),
                    Int(f, "width"), Int(f, "height"), Num(f, "fps"), Str(f, "language"), Int(f, "language_preference"),
                    Int(f, "audio_channels"), Str(f, "format_note"), url, f.TryGetProperty("has_drm", out var drm) && drm.ValueKind == JsonValueKind.True);
                formats.Add(fmt);
                if (headers.Count == 0 && fmt.Playable && f.TryGetProperty("http_headers", out var h) && h.ValueKind == JsonValueKind.Object)
                    foreach (var p in h.EnumerateObject())
                        if (p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() is { } v) headers[p.Name] = v;
            }

            string? language = Str(root, "language");
            var chapters = new List<(double, string?)>();
            if (root.TryGetProperty("chapters", out var cs) && cs.ValueKind == JsonValueKind.Array)
                foreach (var c in cs.EnumerateArray())
                    if (c.ValueKind == JsonValueKind.Object && Num(c, "start_time") is double t && t >= 0) chapters.Add((t, Str(c, "title")));
            return new YtInfo(
                Str(root, "id") ?? "", Str(root, "title"), Num(root, "duration"), Str(root, "live_status"), language,
                formats, AudioLanguagesOf(formats), CaptionsOf(root, language), headers)
            { Chapters = [.. chapters.OrderBy(c => c.Item1)] };
        }
    }

    /// <summary>
    /// The audio languages: audio-only formats grouped by language, each with its best (last) format; the one yt-dlp ranks
    /// first (YouTube's original: the highest language preference, then the best format) first, then the others in yt-dlp's
    /// order, best first. Named by YouTube (the part of yt-dlp's format note before its quality: "English (United States)
    /// original"), or by the language's English name.
    /// </summary>
    private static List<YtAudioLanguage> AudioLanguagesOf(List<YtFormat> formats)
    {
        var audio = formats.Where(f => f.Playable && f.IsAudioOnly).ToList();
        var byLang = new Dictionary<string, (YtFormat Best, int Pos)>();
        for (int i = 0; i < audio.Count; i++) byLang[audio[i].Language ?? ""] = (audio[i], i); // the last (best) wins
        bool several = byLang.Count > 1;
        var list = byLang.Values
            .OrderByDescending(x => x.Best.LanguagePreference ?? -1)
            .ThenByDescending(x => x.Pos)
            .Select(x => x.Best)
            .ToList();
        return [.. list.Select((f, i) => new YtAudioLanguage(
            string.IsNullOrEmpty(f.Language) ? null : f.Language,
            several ? NameFromNote(f.Note) ?? LanguageName(f.Language) : LanguageName(f.Language),
            several ? (f.LanguagePreference ?? -1) >= 10 || (i == 0 && (f.Note?.Contains("original", StringComparison.OrdinalIgnoreCase) ?? false)) : true,
            f))];
    }

    /// <summary>"English (United States) original, medium" → "English (United States) original"; a note that is only a quality → null.</summary>
    internal static string? NameFromNote(string? note)
    {
        if (string.IsNullOrWhiteSpace(note)) return null;
        string first = note.Split(',')[0].Trim();
        return first.Length == 0 || IsQualityWord(first) ? null : first;
    }

    private static bool IsQualityWord(string s) =>
        s.ToLowerInvariant() is "low" or "medium" or "high" or "ultralow" or "default" or "drc" or "tiny" or "small" or "large";

    /// <summary>A language code's English name ("en" → "English", "pt-BR" → "Portuguese (Brazil)"), or null.</summary>
    public static string? LanguageName(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        try
        {
            var c = CultureInfo.GetCultureInfo(code.Trim());
            return c.EnglishName is { Length: > 0 } n && !n.StartsWith("Unknown", StringComparison.Ordinal) && n != code ? n : null;
        }
        catch (CultureNotFoundException) { return null; }
    }

    /// <summary>
    /// The captions: the uploader's (yt-dlp's <c>subtitles</c>, without the live chat), then YouTube's automatic captions in
    /// the video's own language (yt-dlp's <c>{lang}-orig</c> keys, or the video's language), titled "{language}
    /// (auto-generated)"; YouTube's machine translations are left out. WebVTT preferred, else SRT.
    /// </summary>
    private static List<YtCaption> CaptionsOf(JsonElement root, string? language)
    {
        var list = new List<YtCaption>();
        if (root.TryGetProperty("subtitles", out var subs) && subs.ValueKind == JsonValueKind.Object)
            foreach (var p in subs.EnumerateObject())
                if (p.Name != "live_chat" && Pick(p.Value) is { } c)
                    list.Add(new YtCaption(p.Name, c.Name ?? LanguageName(p.Name) ?? p.Name, false, c.Url, c.Ext));
        if (root.TryGetProperty("automatic_captions", out var auto) && auto.ValueKind == JsonValueKind.Object)
        {
            var origs = auto.EnumerateObject().Where(p => p.Name.EndsWith("-orig", StringComparison.Ordinal)).ToList();
            if (origs.Count == 0 && language is { Length: > 0 } && auto.TryGetProperty(language, out var own)) origs = [.. auto.EnumerateObject().Where(p => p.Name == language)];
            foreach (var p in origs)
            {
                if (Pick(p.Value) is not { } c) continue;
                string lang = p.Name.EndsWith("-orig", StringComparison.Ordinal) ? p.Name[..^5] : p.Name;
                string name = (c.Name ?? LanguageName(lang) ?? lang).Replace(" (Original)", "", StringComparison.Ordinal).Trim();
                list.Add(new YtCaption(lang, $"{name} (auto-generated)", true, c.Url, c.Ext));
            }
        }
        return list;

        static (string Url, string Ext, string? Name)? Pick(JsonElement formats)
        {
            if (formats.ValueKind != JsonValueKind.Array) return null;
            foreach (string ext in new[] { "vtt", "srt" })
                foreach (var f in formats.EnumerateArray())
                    if (Str(f, "ext") == ext && Str(f, "url") is { Length: > 0 } url) return (url, ext, Str(f, "name"));
            return null;
        }
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int? Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double d) && double.IsFinite(d) ? (int)Math.Round(d) : null;

    private static double? Num(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double d) && double.IsFinite(d) ? d : null;
}

/// <summary>yt-dlp couldn't give Kino a video it can play: the reason in plain words (for the notice and the log).</summary>
public sealed class YtException(string reason) : Exception(reason)
{
    public string Reason => Message;
}

/// <summary>The streams chosen for one quality: a video format and, unless it has its own sound, an audio format.</summary>
public sealed record YtChoice(YtFormat Video, YtFormat? Audio, YtChoiceKind Kind);

/// <summary>Which step of yt-dlp's format <c>bv*[height&lt;=H]+ba/b[height&lt;=H]/wv*+ba/w</c> gave the choice.</summary>
public enum YtChoiceKind { BestUnderCap, BestMuxedUnderCap, Smallest }

/// <summary>
/// Native YouTube's stream choice (docs §15.6, Reference §3.5): yt-dlp's format <c>bv*[height&lt;=H]+ba/b[height&lt;=H]/wv*+ba/w</c>
/// applied to the formats of <c>-J</c> (yt-dlp lists them worst first, so "best" is the last that fits), so a quality
/// change needs no second extraction; and the <c>edl://</c> address that hands libmpv the video, the chosen audio and the
/// other audio languages (opened only when chosen) as one file with one timeline.
/// </summary>
public static class YtStreams
{
    /// <summary>The streams for a height cap (null: no cap) and an audio language (null: YouTube's original, else the first).</summary>
    public static YtChoice Choose(YtInfo info, int? maxHeight, string? audioLang = null)
    {
        var playable = info.Formats.Where(f => f.Playable).ToList();
        bool Fits(YtFormat f) => f.Height is int h && h > 0 && (maxHeight is not int cap || h <= cap);
        YtFormat? audio = BestAudio(info, audioLang);

        if (playable.LastOrDefault(f => f.HasVideo && Fits(f)) is { } bv) return new YtChoice(bv, audio, YtChoiceKind.BestUnderCap);
        if (playable.LastOrDefault(f => f.HasVideo && f.HasAudio && Fits(f)) is { } b) return new YtChoice(b, null, YtChoiceKind.BestMuxedUnderCap);
        if (playable.FirstOrDefault(f => f.HasVideo) is { } wv) return new YtChoice(wv, wv.HasAudio && audio is null ? null : audio, YtChoiceKind.Smallest);
        if (playable.FirstOrDefault(f => f.HasAudio) is { } w) return new YtChoice(w, null, YtChoiceKind.Smallest);
        throw new YtException("YouTube offered no stream Kino can play");
    }

    /// <summary>yt-dlp's <c>ba</c> in a language: the best audio-only format of that language, else of the original.</summary>
    public static YtFormat? BestAudio(YtInfo info, string? lang) =>
        (lang is not null ? info.AudioLanguages.FirstOrDefault(a => a.Lang == lang) : null)?.Format
        ?? info.AudioLanguages.FirstOrDefault()?.Format;

    /// <summary>mpv's codec name for one of yt-dlp's (for streams opened later), or null when unknown.</summary>
    public static string? MpvCodec(string? codec)
    {
        if (string.IsNullOrEmpty(codec) || codec == "none") return null;
        string c = codec.ToLowerInvariant();
        if (c.StartsWith("avc1", StringComparison.Ordinal) || c.StartsWith("avc3", StringComparison.Ordinal)) return "h264";
        if (c.StartsWith("vp09", StringComparison.Ordinal) || c == "vp9") return "vp9";
        if (c.StartsWith("av01", StringComparison.Ordinal)) return "av1";
        if (c.StartsWith("mp4a", StringComparison.Ordinal)) return "aac";
        if (c == "opus") return "opus";
        if (c == "ec-3") return "eac3";
        if (c == "ac-3") return "ac3";
        return null;
    }

    /// <summary>A value in an EDL line, escaped by length ("%5%a,b;c").</summary>
    public static string EdlEscape(string value) => $"%{Encoding.UTF8.GetByteCount(value).ToString(CultureInfo.InvariantCulture)}%{value}";

    /// <summary>
    /// The address for libmpv: the video stream, then one audio stream per language in <see cref="YtInfo.AudioLanguages"/>
    /// order (so audio track N is language N), each named and tagged with its language; only the chosen language's stream
    /// is opened at once, the others when chosen. A video with its own sound and no separate audio is its plain URL.
    /// Returns the address and the audio track (1-based) to play.
    /// </summary>
    public static (string Address, int? AudioTrack) Edl(YtInfo info, YtChoice choice)
    {
        if (choice.Audio is null) return (choice.Video.Url, null);
        var streams = new List<string> { Stream(choice.Video.Url, meta: null, delay: null, length: null) };
        var languages = info.AudioLanguages.Count > 0 ? info.AudioLanguages : [new YtAudioLanguage(choice.Audio.Language, null, true, choice.Audio)];
        int? play = null;
        string? length = info.Duration is double d && d > 0 ? Math.Ceiling(d).ToString(CultureInfo.InvariantCulture) : null;
        for (int i = 0; i < languages.Count; i++)
        {
            var lang = languages[i];
            bool chosen = lang.Format.Id == choice.Audio.Id || (play is null && lang.Lang == choice.Audio.Language && lang.Lang is not null);
            var format = chosen ? choice.Audio : lang.Format;
            if (chosen) play ??= i + 1;
            var meta = new List<string>();
            if (lang.Lang is { } l) meta.Add("lang=" + EdlEscape(l));
            if (lang.Name is { } n) meta.Add("title=" + EdlEscape(n));
            string? delay = chosen ? null : "media_type=audio" + (MpvCodec(format.ACodec) is { } codec ? ",codec=" + codec : "");
            streams.Add(Stream(format.Url, meta.Count > 0 ? string.Join(",", meta) : null, delay, chosen ? null : length));
        }
        if (play is null)
        {
            // The chosen audio isn't one of the languages (shouldn't happen): add it, opened, last.
            streams.Add(Stream(choice.Audio.Url, null, null, null));
            play = languages.Count + 1;
        }
        return ("edl://" + string.Join(";", streams), play);

        static string Stream(string url, string? meta, string? delay, string? length)
        {
            var sb = new StringBuilder("!new_stream;!no_clip;!no_chapters;");
            // libmpv: !delay_open makes the track, so its !track_meta comes after it (before it, a second track appeared).
            if (delay is not null) sb.Append("!delay_open,").Append(delay).Append(';');
            if (meta is not null) sb.Append("!track_meta,").Append(meta).Append(';');
            sb.Append(EdlEscape(url));
            if (length is not null) sb.Append(",length=").Append(length);
            return sb.ToString();
        }
    }

    /// <summary>libmpv's per-file options for a YouTube stream: the hosts' headers, its user agent, the audio track to play.</summary>
    public static string LoadOptions(YtInfo info, int? audioTrack, double? startAt = null, string? chaptersFile = null)
    {
        var sb = new StringBuilder(audioTrack is int a ? $"aid={a.ToString(CultureInfo.InvariantCulture)}" : "aid=auto").Append(",sid=no");
        if (info.Headers.TryGetValue("User-Agent", out var ua)) sb.Append(",user-agent=").Append(MpvRules.Escape(ua));
        var other = info.Headers.Where(h => !h.Key.Equals("User-Agent", StringComparison.OrdinalIgnoreCase)).Select(h => $"{h.Key}: {h.Value}").ToList();
        // A list option: its items are separated by commas, so a value with one (Accept: …, …) is left out rather than split.
        var safe = other.Where(h => !h.Contains(',', StringComparison.Ordinal)).ToList();
        if (safe.Count > 0) sb.Append(",http-header-fields=").Append(MpvRules.Escape(string.Join(",", safe)));
        if (startAt is double s && s > 0) sb.Append(",start=").Append(s.ToString("0.###", CultureInfo.InvariantCulture));
        if (chaptersFile is not null) sb.Append(",chapters-file=").Append(MpvRules.Escape(chaptersFile));
        return sb.ToString();
    }

    /// <summary>The address as the log shows it: host and path of each stream, never a query (it is signed and names the viewer's IP).</summary>
    public static string LogText(string address)
    {
        var hosts = System.Text.RegularExpressions.Regex.Matches(address, @"https?://[^/\s;%,]+(/[^?\s;%,]*)?")
            .Select(m => Kino.Core.LogText.HostAndPath(m.Value)).Distinct().ToList();
        return address.StartsWith("edl://", StringComparison.Ordinal) ? $"edl ({string.Join(", ", hosts)})" : hosts.FirstOrDefault() ?? "a stream";
    }
}
