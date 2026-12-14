using Kino.Core.Protocol;

namespace Kino.Core;

/// <summary>What plays alone, as the new screen's first item: a file, a link or a YouTube video.</summary>
/// <param name="Kind"><c>local</c>, <c>url</c> or <c>youtube</c>.</param>
/// <param name="Name">The file name, the link's name, or the video's title.</param>
/// <param name="Duration">Its length in seconds, when known (the theatre ends the item there).</param>
/// <param name="Url">The link (url), or the watch address (youtube).</param>
/// <param name="VideoId">The YouTube video's id (youtube).</param>
public sealed record SoloSource(string Kind, string Name, double? Duration, string? Url = null, string? VideoId = null)
{
    public bool IsLocal => Kind == "local";

    public static SoloSource File(string fileName, double? duration) => new("local", fileName, Clean(duration));
    public static SoloSource Link(string url, string name, double? duration) => new("url", name, Clean(duration), url);
    public static SoloSource YouTube(string videoId, string title, double? duration) =>
        new("youtube", title, Clean(duration), Media.YouTube.WatchUrl(videoId), videoId);

    /// <summary>The item sent with <c>load</c>, named and cleaned as every other way of adding one.</summary>
    public ScreenSession.NewItem ToItem() => Kind switch
    {
        "local" => ScreenSession.NewItem.Local(Name, Duration),
        "youtube" => ScreenSession.NewItem.YouTube(VideoId!, Name, Duration),
        _ => ScreenSession.NewItem.Link(Url!, Name, Duration),
    };

    /// <summary>The permission adding it needs: <c>playlist.add</c> for a file, <c>playlist.add_external</c> otherwise.</summary>
    public string AddPermission => IsLocal ? Permissions.PlaylistAdd : Permissions.PlaylistAddExternal;

    /// <summary>Why it can't be a screen's item, or null: a link must be http(s) and at most 2048 characters (the theatre's limits).</summary>
    public string? Problem => Kind != "url" ? null
        : Url is not { } u || !(u.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || u.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            ? "only http and https links can be shared in a screen"
        : u.Length > Media.LinkName.TheatreMaxUrl ? $"the link is over {Media.LinkName.TheatreMaxUrl} characters" : null;

    private static double? Clean(double? d) => d is double v && double.IsFinite(v) && v > 0 ? Math.Round(v, 3) : null;
}

/// <summary>Where the player alone is at a moment: its position (s) and whether it is playing.</summary>
public readonly record struct SoloPosition(double Position, bool Playing);

/// <summary>What the hand-over needs from the new screen (<see cref="ScreenSession"/>; a fake in tests).</summary>
public interface IHandoverScreen
{
    bool Can(string permission);
    Item? CurrentItem { get; }
    IReadOnlyList<Item> Playlist { get; }
    Anchor? Anchor { get; }
    double TheatreNowMs { get; }
    double RttMs { get; }
    Task LoadAsync(ScreenSession.NewItem item);
    Task SeekAsync(double seconds);
    Task PlayAsync();
}

/// <summary>How a hand-over ended.</summary>
/// <param name="Item">The screen's item for what played alone, once it is current.</param>
/// <param name="Problem">Why it couldn't be handed over (it then keeps playing alone), or null.</param>
/// <param name="Sent">The commands sent, in order (<c>load</c>, <c>seek 600.25</c>, <c>play</c>), for the log and tests.</param>
public sealed record HandoverResult(Item? Item, Anchor? Anchor, string? Problem, IReadOnlyList<string> Sent)
{
    public bool Ok => Problem is null;
}

/// <summary>
/// Make it a screen (0.7.1, docs §13.9, C-13.24): the new screen starts with what plays alone, at its current position
/// and in its play/pause state, and the player carries on without reloading. The new session's sync engine is held
/// (<see cref="ScreenSession.CreateAsync"/> with <c>holdPlayback</c>) so nothing drives the player meanwhile; then:
/// <list type="number">
/// <item><c>load</c> (Open now): the theatre makes it the current item, paused at 0.</item>
/// <item>Once it is current, the app adopts the file already playing as that item's (no reload).</item>
/// <item>The position is read and <c>seek</c> sent (with <c>playback.seek</c>, a position past 0): while playing, ahead by
/// the time until the theatre's scheduled start (<see cref="StartDelaySeconds"/>), so the timeline's start lands where
/// the player is by then.</item>
/// <item>Playing: <c>play</c> (with <c>playback.toggle</c>); the theatre schedules the start a moment ahead.</item>
/// <item>Once that anchor is back, and its start has come, the engine takes over (the app releases it): what's left is a
/// small drift that the speed eases away, never a jump or a pause.</item>
/// </list>
/// A refusal (no permission, an error, nothing back in time) is reported; the app then leaves the screen and keeps
/// playing alone with the reason.
/// </summary>
public static class SoloHandover
{
    public static readonly TimeSpan ItemTimeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan AnchorTimeout = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(20);

    /// <summary>The theatre's round trip before any is reported (screen.ts DEFAULT_RTT_MS).</summary>
    public const double DefaultRttMs = 200;

    /// <summary>Below this the player is at the start: no seek is sent.</summary>
    public const double MinSeek = 0.05;

    /// <summary>
    /// Seconds from reading the position to the theatre's scheduled start: half the round trip for the commands to
    /// arrive, then the theatre's lead (<c>clamp(rtt / 2 + 150 ms, 200 ms, 800 ms)</c>, docs §14.5; this screen's only
    /// viewer is us).
    /// </summary>
    public static double StartDelaySeconds(double rttMs)
    {
        double rtt = double.IsFinite(rttMs) && rttMs > 0 ? rttMs : DefaultRttMs;
        double lead = Math.Clamp(rtt / 2 + 150, 200, 800);
        return (rtt / 2 + lead) / 1000.0;
    }

    /// <summary>Where the seek puts the timeline for a player at <paramref name="at"/>.</summary>
    public static double SeekTarget(SoloPosition at, double rttMs) =>
        Math.Round(Math.Max(0, at.Position) + (at.Playing ? StartDelaySeconds(rttMs) : 0), 3);

    /// <summary>Runs the hand-over on a screen just created (its engine held). <paramref name="adopt"/> runs once the item is current.</summary>
    /// <param name="now">Reads the player alone (position and playing) at the moment it is called.</param>
    /// <param name="delay">Waits (tests pass a fake clock's).</param>
    /// <param name="refusal">The theatre's refusal of a command sent here (an error), checked while waiting; null while none.</param>
    public static async Task<HandoverResult> RunAsync(IHandoverScreen screen, SoloSource source, Func<SoloPosition> now, Action<Item> adopt,
        Func<TimeSpan, CancellationToken, Task>? delay = null, Func<string?>? refusal = null, CancellationToken ct = default)
    {
        delay ??= Task.Delay;
        refusal ??= () => null;
        var sent = new List<string>();
        HandoverResult Fail(string why) => new(null, screen.Anchor, why, sent);

        if (source.Problem is { } problem) return Fail(problem);
        if (!screen.Can(source.AddPermission))
            return Fail(source.IsLocal ? "this screen doesn't let you add files" : "this screen doesn't let you add links");

        var before = screen.Playlist.Select(i => i.Id).ToHashSet();
        long seqBefore = screen.Anchor?.Seq ?? -1;
        var item = source.ToItem();
        await screen.LoadAsync(item);
        sent.Add("load");

        // 1. The theatre makes it current (paused at 0).
        Item? current = null;
        Anchor? anchor = null;
        if (!await WaitAsync(() =>
            {
                if (refusal() is not null) return true;
                current = screen.CurrentItem;
                anchor = screen.Anchor;
                return current is not null && current.Kind == item.Kind && !before.Contains(current.Id)
                       && anchor is not null && anchor.ItemId == current.Id && anchor.Seq > seqBefore;
            }, ItemTimeout, delay, ct))
            return Fail("the theatre didn't start the screen with it");
        if (refusal() is { } refused) return Fail(refused);

        adopt(current!);

        // 2. Where the player is now, and the commands that put the timeline there.
        var at = now();
        double to = SeekTarget(at, screen.RttMs);
        bool seek = at.Position >= MinSeek && screen.Can(Permissions.PlaybackSeek);
        bool play = at.Playing && screen.Can(Permissions.PlaybackToggle);
        long seqLoaded = anchor!.Seq;
        if (seek)
        {
            await screen.SeekAsync(to);
            sent.Add(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"seek {to}"));
        }
        if (play)
        {
            await screen.PlayAsync();
            sent.Add("play");
        }
        if (!seek && !play) return new(current, anchor, null, sent);

        // 3. The anchor that says so (a late one still lets the engine take over: it follows whatever the timeline is).
        await WaitAsync(() =>
        {
            if (refusal() is not null) return true;
            anchor = screen.Anchor;
            return anchor is not null && anchor.ItemId == current!.Id && anchor.Seq > seqLoaded
                   && (!play || anchor.IsPlaying) && (!seek || Math.Abs(anchor.Position - to) < 0.002);
        }, AnchorTimeout, delay, ct);

        if (refusal() is { } late) return new(current, screen.Anchor, late, sent);

        // 4. Playing: the engine takes over once the scheduled start has come (before it, it would pause and wait).
        if (play && anchor is { IsPlaying: true } a)
            await WaitAsync(() => screen.TheatreNowMs >= a.At, StartTimeout, delay, ct);
        return new(current, anchor, null, sent);
    }

    private static async Task<bool> WaitAsync(Func<bool> done, TimeSpan timeout, Func<TimeSpan, CancellationToken, Task> delay, CancellationToken ct)
    {
        for (var waited = TimeSpan.Zero; ; waited += Poll)
        {
            if (done()) return true;
            if (waited >= timeout) return false;
            await delay(Poll, ct);
        }
    }
}
