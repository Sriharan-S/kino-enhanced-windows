using System.Text.Json;

namespace Kino.Core.Media;

/// <summary>
/// Picture/sound preferences and resume positions, stored only on this device (spec §13.7, §16):
/// <c>%LOCALAPPDATA%\Kino\&lt;profile&gt;\prefs.json</c>. Nothing here is ever sent to a theatre.
/// </summary>
public sealed class LocalPrefs
{
    public const int MaxResumeEntries = 500;

    /// <summary>Not worth resuming near the start; treated as finished near the end.</summary>
    public const double ResumeMinSeconds = 10, ResumeEndMarginSeconds = 15;

    public ViewSettings Defaults { get; set; } = new();
    public Dictionary<string, ViewSettings> PerFile { get; set; } = [];
    public double Volume { get; set; } = 100;

    /// <summary>The name others see (C-3.1), kept for the next launch; null until one is used.</summary>
    public string? DisplayName { get; set; }

    /// <summary>A name as it is used and saved: trimmed, at most 32 characters, or null when nothing is left.</summary>
    public static string? CleanName(string? name)
    {
        string t = (name ?? "").Trim();
        if (t.Length > 32) t = t[..32].TrimEnd();
        return t.Length == 0 ? null : t;
    }

    /// <summary>Sync details over the video, as last chosen; null until chosen (then <see cref="ReleaseDefaults"/>).</summary>
    public bool? ShowSyncDetails { get; set; }

    public bool SyncDetailsShown => ShowSyncDetails ?? ReleaseDefaults.ShowSyncDetails;

    /// <summary>
    /// Kept only so older prefs files still read; no longer used. Boost above 100% is accepted once per session
    /// (<see cref="VolumeRules"/>), not for ever: 0.5.0 and earlier asked once and never again, so people who had
    /// accepted it once got no warning at all (owner report 2026-12-13).
    /// </summary>
    public bool BoostAccepted { get; set; }

    public Dictionary<string, ResumeEntry> Resume { get; set; } = [];

    /// <summary>How subtitles look (global) and each file's subtitle timing offset in ms (spec §17.4).</summary>
    public SubtitleStyle Subtitles { get; set; } = new();
    public Dictionary<string, double> SubtitleOffsets { get; set; } = [];

    /// <summary>Reactions this profile has sent, for the quick bar of the most used (<see cref="Chat.Reactions.Quick"/>).</summary>
    public Dictionary<string, Chat.ReactionUse> ReactionUses { get; set; } = [];

    /// <summary>
    /// This viewer's own YouTube quality (C-14.17, Reference §3.5): "screen" (the screen's setting), "auto" (this display
    /// decides) or a height. Kept for every screen and video until "Screen default" is chosen again.
    /// </summary>
    [System.Text.Json.Serialization.JsonPropertyName("youtubeQuality")]
    public string YouTubeQuality { get; set; } = Media.YouTubeQuality.ScreenPref;

    public sealed record ResumeEntry(double Position, double? Duration, DateTimeOffset UpdatedAt);

    /// <summary>Paths compare case-insensitively on Windows; links as-is.</summary>
    public static string KeyFor(string pathOrUrl) => pathOrUrl.Contains("://") ? pathOrUrl : Path.GetFullPath(pathOrUrl).ToLowerInvariant();

    public ViewSettings ViewFor(string? key) =>
        (key is not null && PerFile.TryGetValue(key, out var v) ? v : Defaults).Clamped();

    public bool HasOverride(string? key) => key is not null && PerFile.ContainsKey(key);

    /// <summary>Where to resume this file, or null.</summary>
    public double? ResumeAt(string key) =>
        Resume.TryGetValue(key, out var e) && e.Position >= ResumeMinSeconds ? e.Position : null;

    /// <summary>
    /// In a screen, where to offer "Resume from m:ss" (C-13.21, the web's rule): never applied by itself (the shared
    /// timeline rules), only offered to someone who may seek, while the screen's item is still near its start, and not
    /// again once they answered it for this file (<paramref name="dismissedKey"/>).
    /// </summary>
    public double? ResumeOffer(string? key, double screenPosition, bool canSeek, string? dismissedKey) =>
        key is not null && canSeek && key != dismissedKey && screenPosition < ResumeMinSeconds ? ResumeAt(key) : null;

    /// <summary>
    /// Remembers the position; forgets it near the end (finished); ignores the first seconds (an earlier position is
    /// kept, so a restart doesn't lose it, as on the web); keeps the newest entries only.
    /// </summary>
    public void SetResume(string key, double position, double? duration, DateTimeOffset now)
    {
        if (!double.IsFinite(position)) return;
        if (duration is double d && d > 0 && position >= d - ResumeEndMarginSeconds)
        {
            Resume.Remove(key);
            return;
        }
        if (position < ResumeMinSeconds) return;
        Resume[key] = new ResumeEntry(Math.Round(position, 1), duration, now);
        if (Resume.Count > MaxResumeEntries)
            foreach (var old in Resume.OrderBy(kv => kv.Value.UpdatedAt).Take(Resume.Count - MaxResumeEntries).Select(kv => kv.Key).ToList())
                Resume.Remove(old);
    }

    // ---- Chat: mute someone's pop-ups or hide their chat, on this device only (C-18.9, C-18.10) -----------------

    public const int MaxQuietScreens = 200;

    /// <summary>Per screen id, per viewer id: "mute" (no pop-ups; messages stay in the chat) or "hide" (not shown).</summary>
    public Dictionary<string, Dictionary<string, string>> ChatQuiet { get; set; } = [];

    /// <summary>When each screen's choices were last changed: the oldest go first past <see cref="MaxQuietScreens"/>.</summary>
    public Dictionary<string, DateTimeOffset> ChatQuietUsed { get; set; } = [];

    /// <summary>At most this many screens are remembered as joined (newest first), as on the web.</summary>
    public const int MaxJoinedScreens = 100;

    /// <summary>
    /// Screens this device has joined or created (screen ids, newest first). The theatre lets members back into a
    /// private screen without its password (C-6.8), so these don't ask for it again.
    /// </summary>
    public List<string> JoinedScreens { get; set; } = [];

    public bool IsMember(string screenId) => JoinedScreens?.Contains(screenId) == true;

    public void RememberMember(string screenId)
    {
        JoinedScreens ??= [];
        JoinedScreens.Remove(screenId);
        JoinedScreens.Insert(0, screenId);
        if (JoinedScreens.Count > MaxJoinedScreens) JoinedScreens.RemoveRange(MaxJoinedScreens, JoinedScreens.Count - MaxJoinedScreens);
    }

    /// <summary>"mute", "hide" or null.</summary>
    public string? QuietOf(string screenId, string? viewerId) =>
        viewerId is not null && ChatQuiet.TryGetValue(screenId, out var m) && m is not null && m.TryGetValue(viewerId, out var q) ? q : null;

    /// <summary>No pop-ups from them (muted or hidden).</summary>
    public bool Silenced(string screenId, string? viewerId) => QuietOf(screenId, viewerId) is not null;

    public bool Hidden(string screenId, string? viewerId) => QuietOf(screenId, viewerId) == "hide";

    public void SetQuiet(string screenId, string viewerId, string? quiet, DateTimeOffset? now = null)
    {
        if (quiet is not (null or "mute" or "hide")) throw new ArgumentOutOfRangeException(nameof(quiet));
        if (!ChatQuiet.TryGetValue(screenId, out var m) || m is null)
        {
            if (quiet is null) return;
            ChatQuiet[screenId] = m = [];
        }
        if (quiet is null) m.Remove(viewerId);
        else m[viewerId] = quiet;
        ChatQuietUsed[screenId] = now ?? DateTimeOffset.UtcNow;
        if (m.Count == 0)
        {
            ChatQuiet.Remove(screenId);
            ChatQuietUsed.Remove(screenId);
        }
        // The least recently changed screens go first (a Dictionary's order isn't the order things were added).
        while (ChatQuiet.Count > MaxQuietScreens)
        {
            string oldest = ChatQuiet.Keys.MinBy(k => ChatQuietUsed.GetValueOrDefault(k, DateTimeOffset.MinValue))!;
            ChatQuiet.Remove(oldest);
            ChatQuietUsed.Remove(oldest);
        }
    }

    /// <summary>Shows everyone hidden in this screen again (they may have left, so their row isn't listed).</summary>
    public void ShowAllHidden(string screenId)
    {
        if (!ChatQuiet.TryGetValue(screenId, out var m) || m is null) return;
        foreach (var id in m.Where(kv => kv.Value == "hide").Select(kv => kv.Key).ToList()) SetQuiet(screenId, id, null);
    }

    // ---- Your own link for a screen's link item (owner request 2026-12-13) ---------------------------------------

    /// <summary>At most this many screens keep own links (the least recently changed go first), and this many items each.</summary>
    public const int MaxOwnLinkScreens = 200, MaxOwnLinksPerScreen = 500;

    /// <summary>
    /// Per screen id, per item id: the link this viewer plays instead of the shared one (only here; the item, its
    /// position and sync are the screen's). Like a file mapping, it never leaves this PC.
    /// </summary>
    public Dictionary<string, Dictionary<string, OwnLink>> OwnLinks { get; set; } = [];

    /// <summary>When each screen's own links were last changed.</summary>
    public Dictionary<string, DateTimeOffset> OwnLinksUsed { get; set; } = [];

    /// <summary>A viewer's own link for an item: the URL and the name it was given (from its server, as Add link names it).</summary>
    public sealed record OwnLink(string Url, string Name);

    /// <summary>This viewer's own link for the item, or null (then the shared link plays).</summary>
    public OwnLink? OwnLinkOf(string? screenId, string? itemId) =>
        screenId is not null && itemId is not null && OwnLinks.TryGetValue(screenId, out var m) && m is not null
        && m.TryGetValue(itemId, out var link) && link is { Url.Length: > 0 } ? link : null;

    /// <summary>Sets (or with null, removes: "Use the shared link") this viewer's own link for an item.</summary>
    public void SetOwnLink(string screenId, string itemId, OwnLink? link, DateTimeOffset? now = null)
    {
        if (!OwnLinks.TryGetValue(screenId, out var m) || m is null)
        {
            if (link is null) return;
            OwnLinks[screenId] = m = [];
        }
        if (link is null) m.Remove(itemId);
        else
        {
            m[itemId] = link;
            while (m.Count > MaxOwnLinksPerScreen) m.Remove(m.Keys.First(k => k != itemId)); // never the one just set
        }
        OwnLinksUsed[screenId] = now ?? DateTimeOffset.UtcNow;
        if (m.Count == 0)
        {
            OwnLinks.Remove(screenId);
            OwnLinksUsed.Remove(screenId);
        }
        while (OwnLinks.Count > MaxOwnLinkScreens)
        {
            string oldest = OwnLinks.Keys.MinBy(k => OwnLinksUsed.GetValueOrDefault(k, DateTimeOffset.MinValue))!;
            OwnLinks.Remove(oldest);
            OwnLinksUsed.Remove(oldest);
        }
    }

    /// <summary>Forgets own links for items no longer on the screen's playlist.</summary>
    /// <returns>True if any were removed (then save).</returns>
    public bool DropOwnLinksNotIn(string screenId, IEnumerable<string> itemIds)
    {
        if (!OwnLinks.TryGetValue(screenId, out var m) || m is null) return false;
        var keep = itemIds.ToHashSet();
        var gone = m.Keys.Where(id => !keep.Contains(id)).ToList();
        foreach (var id in gone) m.Remove(id);
        if (m.Count == 0)
        {
            OwnLinks.Remove(screenId);
            OwnLinksUsed.Remove(screenId);
        }
        return gone.Count > 0;
    }

    // ---- Volume, time label, HDR (owner requests 2026-12-13) ------------------------------------------------------

    /// <summary>The time left of the seek bar shows the time remaining ("−1:23:45") instead of the time elapsed.</summary>
    public bool ShowRemaining { get; set; }

    /// <summary>HDR video plays as HDR on an HDR display (the Picture panel's HDR switch); off: tone-mapped to SDR.</summary>
    public bool Hdr { get; set; } = true;

    // ---- The last screen created (0.7.1, Make it a screen) ------------------------------------------------------

    /// <summary>The name of the last screen created here; the Create card and Make it a screen start with it. Never a password.</summary>
    public string? LastScreenName { get; set; }

    /// <summary>The last screen created here was private (the next starts private too; its password is asked again).</summary>
    public bool LastScreenPrivate { get; set; }

    /// <summary>The last screen's most viewers (2–25), or null for the default 10.</summary>
    public int? LastMaxViewers { get; set; }

    /// <summary>Remembers a screen just created: its name (cleaned as the theatre keeps it, at most 64), visibility and size.</summary>
    public void RememberCreated(string name, bool isPrivate, int maxViewers)
    {
        string t = string.Join(' ', (name ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        LastScreenName = t.Length == 0 ? LastScreenName : t.Length > 64 ? t[..64].TrimEnd() : t;
        LastScreenPrivate = isPrivate;
        LastMaxViewers = Math.Clamp(maxViewers, 2, 25);
    }

    // ---- Storage --------------------------------------------------------------------------------

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = false };

    public static string PathFor(string profile) =>
        KinoPaths.For(profile, "prefs.json");

    public static LocalPrefs Load(string file)
    {
        try
        {
            return File.Exists(file) ? JsonSerializer.Deserialize<LocalPrefs>(File.ReadAllText(file), Json) ?? new() : new();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return new();
        }
    }

    public void Save(string file)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            string tmp = file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
            File.Move(tmp, file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* best effort */ }
    }
}
