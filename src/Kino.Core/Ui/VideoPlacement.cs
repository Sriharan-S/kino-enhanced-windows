namespace Kino.Core.Ui;

/// <summary>
/// Moving the native video window (0.6.2, the owner's fullscreen hitches and flashes on HDR). Every show and hide of the
/// fullscreen bars used to move it with <c>SetWindowPos(HWND_TOP, SWP_SHOWWINDOW)</c> even when nothing had changed, which
/// makes Windows recompose the video's swap chain. Now Windows is asked only when the place or size changed, when a
/// sibling window got above the video, or when it must be shown; the z-order is left alone unless it must change, and old
/// pixels are never copied (libmpv redraws for the new size).
/// </summary>
public static class VideoPlacement
{
    public const uint SwpNoZOrder = 0x0004, SwpNoActivate = 0x0010, SwpShowWindow = 0x0040, SwpNoCopyBits = 0x0100;

    /// <summary>Whether to call Windows: the bounds changed, the window isn't on top of its siblings, or it must be shown.</summary>
    public static bool NeedsMove((int X, int Y, int Width, int Height)? last, (int X, int Y, int Width, int Height) next, bool onTop, bool show) =>
        last != next || !onTop || show;

    /// <summary>The <c>SetWindowPos</c> flags: never activate or copy old pixels; keep the z-order when already on top.</summary>
    public static uint Flags(bool onTop, bool show) =>
        SwpNoActivate | SwpNoCopyBits | (onTop ? SwpNoZOrder : 0) | (show ? SwpShowWindow : 0);
}
