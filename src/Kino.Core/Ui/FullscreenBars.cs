namespace Kino.Core.Ui;

/// <summary>Where the pointer is, read on each tick of the fullscreen check.</summary>
/// <param name="Known">The position could be read (not on a locked desktop).</param>
/// <param name="Moved">It moved since the last tick.</param>
/// <param name="InZone">It is in a hot zone: the band at the top or bottom of the video as tall as that bar (<see cref="FullscreenBars.InHotZone"/>).</param>
public readonly record struct PointerSample(bool Known, bool Moved, bool InZone);

/// <summary>What a tick does to the bars.</summary>
public enum BarsChange { None, Show, Hide }

/// <summary>
/// The fullscreen bars and pointer (owner request 2026-12-13, C-23.3.6). Moving the mouse over the picture no longer
/// brings the bars back: only the pointer in a hot zone does, the band at the top of the screen as tall as the top bar
/// or the band at the bottom as tall as the bottom bar, and then both bars show at once. They stay while the pointer is
/// on them, and fade <see cref="HideAfterMs"/> after it leaves (or after the last key). Keys, a click on the video,
/// pausing, open flyouts and dialogs keep their rules: a key or a click shows them; paused, or with a flyout or dialog
/// open, they stay. The pointer itself hides after <see cref="HideAfterMs"/> without moving over the picture while
/// playing, and comes back as soon as it moves.
/// </summary>
public sealed class FullscreenBars
{
    /// <summary>The bars fade, and the pointer hides, after this long.</summary>
    public const int HideAfterMs = 3000;

    private long _barsActivity, _pointerActivity;

    public bool BarsShown { get; private set; }

    public bool CursorHidden { get; private set; }

    /// <summary>Entering fullscreen: the bars show (then fade as usual), the pointer shows.</summary>
    public void Enter(long now)
    {
        BarsShown = true;
        CursorHidden = false;
        _barsActivity = _pointerActivity = now;
    }

    /// <summary>A key (any key but text entry) or a click on the video: the bars show and the countdown restarts.</summary>
    /// <returns>True if they were hidden (show them now).</returns>
    public bool Wake(long now)
    {
        bool was = BarsShown;
        BarsShown = true;
        CursorHidden = false;
        _barsActivity = _pointerActivity = now;
        return !was;
    }

    /// <summary>Every check (200 ms): decides from the pointer, the time, and whether something holds the bars up.</summary>
    /// <param name="playing">Playing (paused, the bars come back and stay).</param>
    /// <param name="holding">A flyout, a dialog or another page is open: the bars stay and the pointer shows.</param>
    public BarsChange Tick(PointerSample pointer, long now, bool playing, bool holding)
    {
        var change = BarsChange.None;
        if (pointer.Known && pointer.Moved) _pointerActivity = now;
        if (!playing || holding || (pointer.Known && pointer.InZone))
        {
            _barsActivity = now;
            if (!BarsShown) change = BarsChange.Show;
            BarsShown = true;
        }
        else if (BarsShown && now - _barsActivity > HideAfterMs)
        {
            BarsShown = false;
            change = BarsChange.Hide;
        }
        CursorHidden = playing && !holding && !(pointer.Known && pointer.InZone) && now - _pointerActivity > HideAfterMs;
        return change;
    }

    /// <summary>
    /// The pointer at (<paramref name="x"/>, <paramref name="y"/>) over a video <paramref name="width"/> ×
    /// <paramref name="height"/> is in a hot zone: the top <paramref name="top"/> or the bottom <paramref name="bottom"/>
    /// (the bars' heights, in the same units).
    /// </summary>
    public static bool InHotZone(double x, double y, double width, double height, double top, double bottom) =>
        x >= 0 && x <= width && ((y >= 0 && y <= top) || (y >= height - bottom && y <= height));
}
