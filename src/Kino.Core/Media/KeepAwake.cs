namespace Kino.Core.Media;

/// <summary>
/// Keeps the display (and the PC) awake while something plays, and lets it sleep again when playback pauses or stops
/// (C-12.11). Kino does this itself rather than relying on libmpv's <c>stop-screensaver</c>, which only covers its own
/// video while libmpv plays it (not YouTube items, not a screen paused on the last frame). The request is passed to
/// <paramref name="apply"/> only when it changes, so it can be called on every tick.
/// </summary>
public sealed class KeepAwake(Action<bool> apply)
{
    private bool? _on;

    /// <summary>Whether the display is being kept awake now.</summary>
    public bool IsOn => _on == true;

    public void Update(bool playing)
    {
        if (_on == playing) return;
        _on = playing;
        apply(playing);
    }

    /// <summary>Lets the display sleep again (leaving, closing the window).</summary>
    public void Release() => Update(false);
}
