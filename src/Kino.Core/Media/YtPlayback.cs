namespace Kino.Core.Media;

/// <summary>What to do after a native YouTube stream failed: try once more natively, or play it in YouTube's player.</summary>
public enum YtNext { Retry, Fallback }

/// <summary>
/// Native YouTube's fallback rules (docs §15.6, Reference-Playlist-and-Media §14.6, C-14.15): an item plays in YouTube's own
/// player after yt-dlp failed (missing, won't start, an error, a wall, DRM, a live stream), after no picture within 20 s of
/// loading, or after the stream failed; one failure after playback started is first retried natively at the shared
/// position. Once fallen back, the item stays in YouTube's player for the rest of the session. One per session.
/// </summary>
public sealed class YtPlayback
{
    /// <summary>A stream that shows no picture this long after it was given to libmpv falls back.</summary>
    public static readonly TimeSpan PictureTimeout = TimeSpan.FromSeconds(20);

    private readonly Dictionary<string, string> _fallback = [];
    private string? _item;
    private bool _picture, _retried;
    private long _loadedAt;

    /// <summary>The notice shown when an item falls back.</summary>
    public static string Notice(string reason) => $"Playing this video in YouTube's own player: Kino couldn't open it directly ({reason}).";

    /// <summary>This item plays in YouTube's player for the rest of the session.</summary>
    public bool InFallback(string itemId) => _fallback.ContainsKey(itemId);

    /// <summary>Why it fell back, or null.</summary>
    public string? Reason(string itemId) => _fallback.GetValueOrDefault(itemId);

    /// <summary>The item now plays in YouTube's player for the session. False if it already did.</summary>
    public bool Fallback(string itemId, string reason)
    {
        if (_fallback.ContainsKey(itemId)) return false;
        _fallback[itemId] = reason;
        if (_item == itemId) _item = null;
        return true;
    }

    /// <summary>
    /// The stream was handed to libmpv (at <paramref name="nowMs"/>). A new item starts afresh; the same item again (a
    /// quality change, the retry) keeps its one retry used.
    /// </summary>
    public void Loading(string itemId, long nowMs)
    {
        if (_item != itemId) _retried = false;
        _item = itemId;
        _picture = false;
        _loadedAt = nowMs;
    }

    /// <summary>The item whose stream is loading or playing natively, or null.</summary>
    public string? Current => _item;

    /// <summary>The picture is showing: playback has started.</summary>
    public void Picture(string itemId)
    {
        if (_item == itemId) _picture = true;
    }

    public bool HasPicture => _picture;

    /// <summary>No picture <see cref="PictureTimeout"/> after loading: time to fall back.</summary>
    public bool PictureOverdue(long nowMs) => _item is not null && !_picture && nowMs - _loadedAt >= PictureTimeout.TotalMilliseconds;

    /// <summary>The stream failed: before a picture, fall back; after one, retry natively once, then fall back.</summary>
    public YtNext OnStreamError()
    {
        if (!_picture || _retried) return YtNext.Fallback;
        _retried = true;
        return YtNext.Retry;
    }

    /// <summary>Native playback of the item stopped (another item, the embed, leaving): no timer runs for it any more.</summary>
    public void Stop() => _item = null;

    /// <summary>A new session: every item may try natively again.</summary>
    public void Reset()
    {
        _fallback.Clear();
        _item = null;
        _picture = _retried = false;
    }
}
