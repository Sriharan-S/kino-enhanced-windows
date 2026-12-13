using Kino.Core.Protocol;

namespace Kino.Core.Media;

/// <summary>
/// What to do about one part of an item's tracks for everyone: select a track (<see cref="Select"/>; null leaves the
/// player's own or automatic choice), say so (<see cref="Notice"/>, a 4 s toast) and a note kept in the panel while it
/// holds (<see cref="Note"/>: no match on this device, or a lock that doesn't apply here).
/// </summary>
public sealed record TrackDecision(TrackPick? Select, string? Notice, string? Note);

/// <summary>
/// Applying tracks for everyone on this device (docs §13.8, Reference-Subtitles-View-and-Storage §3.4 "Applying"): per item
/// and part, the revision applied last and the viewer's own pick with the revision it was made under; in memory for the
/// session. The app asks it when an item's tracks are known (<see cref="OnItemLoaded"/>) and on every <c>playlist</c> and
/// <c>item</c> message (<see cref="OnUpdate"/>), and tells it the viewer's own picks (<see cref="RecordOwnPick"/>).
/// Holders of <c>tracks.control</c> are <c>exempt</c>: a lock doesn't hold them on their own device (a default still applies).
/// </summary>
public sealed class TrackPolicy
{
    private sealed class State
    {
        public long? Applied;
        public TrackPick? Own;
        public long? OwnRev;
        public string? Note;
    }

    private readonly Dictionary<(string Item, TrackKind Kind), State> _states = [];

    private State Of(string itemId, TrackKind kind)
    {
        if (!_states.TryGetValue((itemId, kind), out var st)) _states[(itemId, kind)] = st = new State();
        return st;
    }

    /// <summary>The revision applied last for this item and part (null: none).</summary>
    public long? AppliedRev(string itemId, TrackKind kind) => _states.TryGetValue((itemId, kind), out var st) ? st.Applied : null;

    /// <summary>The note to show in the panel for this item and part, if any.</summary>
    public string? Note(string itemId, TrackKind kind) => _states.TryGetValue((itemId, kind), out var st) ? st.Note : null;

    /// <summary>The viewer's own pick for this item and part, if they made one (and no newer setting replaced it).</summary>
    public TrackPick? OwnPick(string itemId, TrackKind kind) => _states.TryGetValue((itemId, kind), out var st) ? st.Own : null;

    /// <summary>A new session: everything is forgotten.</summary>
    public void Reset() => _states.Clear();

    /// <summary>The viewer picked a track themselves: remembered with the revision applied now.</summary>
    public void RecordOwnPick(string itemId, TrackKind kind, TrackPick pick)
    {
        var st = Of(itemId, kind);
        st.Own = pick;
        st.OwnRev = st.Applied;
    }

    /// <summary>
    /// The item's tracks are known (it loaded, or loaded again after a reconnect or a reload of the same video):
    /// a part with a default selects its match instead of the automatic choice, unless the viewer's own pick for the item,
    /// made under the same revision, is allowed; a lock alone keeps the current track if allowed, else the first allowed.
    /// <paramref name="current"/> is what plays now (the automatic choice).
    /// </summary>
    public TrackDecision OnItemLoaded(string itemId, TrackKind kind, TrackPart? part, IReadOnlyList<TrackRef> tracks, TrackPick current, bool exempt)
    {
        var st = Of(itemId, kind);
        if (part is null)
        {
            st.Applied = null;
            st.Note = null;
            return new TrackDecision(null, null, null);
        }
        var allowed = exempt ? null : TrackMatch.Allowed(part, tracks);
        st.Applied = part.Rev;
        if (st.Own is { } own && st.OwnRev == part.Rev && (allowed is null || allowed.Allows(own)))
        {
            st.Note = LockNote(part, tracks, kind, exempt);
            return new TrackDecision(null, null, st.Note);
        }
        var d = Decide(part, tracks, kind, current, exempt, notify: false);
        st.Note = d.Note;
        if (d.Select is not null) st.Own = null;
        return d;
    }

    /// <summary>
    /// A <c>playlist</c> or <c>item</c> message carried the loaded item's part: with a revision higher than the one applied,
    /// it applies at once (the viewer's own pick no longer counts) with a notice, unless it is this viewer's own change
    /// (<paramref name="ownChange"/>). A part that became null frees the viewer (the track stays). Null when nothing changes.
    /// </summary>
    public TrackDecision? OnUpdate(string itemId, TrackKind kind, TrackPart? part, IReadOnlyList<TrackRef> tracks, TrackPick current, bool exempt, bool ownChange = false)
    {
        var st = Of(itemId, kind);
        if (part is null)
        {
            if (st.Applied is null && st.Note is null) return null;
            st.Applied = null;
            st.Note = null;
            return new TrackDecision(null, null, null);
        }
        if (st.Applied is long applied && part.Rev <= applied) return null;
        st.Applied = part.Rev;
        st.Own = null;
        var d = Decide(part, tracks, kind, current, exempt, notify: !ownChange);
        st.Note = d.Note;
        return d;
    }

    private static TrackDecision Decide(TrackPart part, IReadOnlyList<TrackRef> tracks, TrackKind kind, TrackPick current, bool exempt, bool notify)
    {
        var allowed = exempt ? null : TrackMatch.Allowed(part, tracks);
        string? lockNote = LockNote(part, tracks, kind, exempt);
        if (part.Default is { } def)
        {
            if (TrackMatch.Match(def, tracks) is { } m)
                return new TrackDecision(m, notify ? Texts.Chose(kind, part.By, LabelOf(m, tracks)) : null, lockNote);
            string noMatch = Texts.NoMatch(kind, TrackMatch.Label(def));
            // The default isn't in this copy: the automatic choice stays, within the lock if it holds here.
            TrackPick? fallback = allowed is not null && !allowed.Allows(current) ? TrackMatch.FirstAllowed(part, tracks) : null;
            return new TrackDecision(fallback, notify ? noMatch : null, lockNote is null ? noMatch : $"{noMatch} {lockNote}");
        }
        // A lock alone: the track stays if it is allowed, else the first allowed one this copy has.
        if (allowed is null || allowed.Allows(current)) return new TrackDecision(null, notify && lockNote is not null ? lockNote : null, lockNote);
        var first = TrackMatch.FirstAllowed(part, tracks);
        return new TrackDecision(first, notify && first is not null ? Texts.Limited(kind, part.By, LabelOf(first, tracks)) : null, lockNote);
    }

    /// <summary>The note for a lock that doesn't apply on this device (nothing allowed is in this copy and Off isn't allowed).</summary>
    private static string? LockNote(TrackPart part, IReadOnlyList<TrackRef> tracks, TrackKind kind, bool exempt) =>
        !exempt && part.Allowed is not null && TrackMatch.Allowed(part, tracks) is null ? Texts.LockMissing(kind) : null;

    /// <summary>A pick's label on this device: "Off", or the matched track's label.</summary>
    public static string LabelOf(TrackPick pick, IReadOnlyList<TrackRef> tracks) =>
        pick.IsOff ? "Off" : tracks.FirstOrDefault(t => t.Index == pick.Index) is { } t ? TrackMatch.Label(t) : $"Track {pick.Index}";

    /// <summary>The words of tracks for everyone (docs §13.8), in one place.</summary>
    public static class Texts
    {
        public static string Chose(TrackKind kind, string by, string label) => kind == TrackKind.Audio
            ? $"{by} chose the audio track for everyone: {label}"
            : $"{by} chose the subtitles for everyone: {label}";

        public static string Limited(TrackKind kind, string by, string label) => kind == TrackKind.Audio
            ? $"{by} limited the audio tracks; switched to {label}"
            : $"{by} limited the subtitles; switched to {label}";

        public static string NoMatch(TrackKind kind, string label) => kind == TrackKind.Audio
            ? $"Your copy doesn't have the audio track chosen for everyone ({label}), so Kino kept its own choice."
            : $"Your copy doesn't have the subtitles chosen for everyone ({label}), so Kino kept its own choice.";

        public static string LockMissing(TrackKind kind) => kind == TrackKind.Audio
            ? "None of the audio tracks allowed for everyone are in your copy, so you can pick any."
            : "None of the subtitles allowed for everyone are in your copy, so you can pick any.";

        public static string ForEveryone(string label, string by) => $"For everyone: {label} (chosen by {by})";

        public static string ViewersMayChoose(IEnumerable<string> labels) => $"Viewers may choose: {string.Join(", ", labels)}";

        public const string LockedForViewers = "Locked for viewers";

        public static string LockedBy(string by) => $"Locked by {by}";
    }

    /// <summary>
    /// What the Audio or Subtitles panel shows about a part (Reference §3.4 "Showing it"): "For everyone: …", "Viewers may
    /// choose: …", "Locked for viewers" for holders; and the allowed set that disables the other tracks (null: nothing
    /// disabled, for holders and when the lock doesn't apply here).
    /// </summary>
    public static PanelState Panel(TrackPart? part, IReadOnlyList<TrackRef> tracks, bool exempt)
    {
        if (part is null) return new PanelState([], null, null);
        var lines = new List<string>();
        if (part.Default is { } def)
        {
            string label = TrackMatch.Match(def, tracks) is { } m ? LabelOf(m, tracks) : TrackMatch.Label(def);
            lines.Add(Texts.ForEveryone(label, part.By));
        }
        if (part.Allowed is { } allowed)
        {
            lines.Add(Texts.ViewersMayChoose(allowed.Select(a => TrackMatch.Match(a, tracks) is { } m ? LabelOf(m, tracks) : TrackMatch.Label(a))));
            if (exempt) lines.Add(Texts.LockedForViewers);
        }
        var set = exempt ? null : TrackMatch.Allowed(part, tracks);
        return new PanelState(lines, set, set is null ? null : Texts.LockedBy(part.By));
    }

    public sealed record PanelState(IReadOnlyList<string> Lines, AllowedSet? Allowed, string? LockedTip);
}
