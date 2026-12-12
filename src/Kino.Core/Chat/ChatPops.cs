namespace Kino.Core.Chat;

/// <summary>
/// Chat pop-ups over the video (owner request 2026-12-12, the same on every client; it reverses the bottom-left
/// placement of 2026-12-08): bottom right, newest at the bottom, right-aligned, 16 px from the right and the bottom (plus
/// the fullscreen bottom bar while it shows). In fullscreen a new pop-up also lights the edge of the whole video, the
/// screen glow (<see cref="GlowFrames"/>): an inset outline 3 px wide in the sender's colour that pulses and fades. Owner
/// correction 2026-12-12: the outline is around the screen, not around the bubble.
/// </summary>
public static class ChatPops
{
    /// <summary>Distance from the video's right and bottom edges (DIPs).</summary>
    public const double Margin = 16;

    /// <summary>
    /// Each bubble keeps this much room on its right (and top) for its mute icon, which sits on its top right corner. The
    /// stack is placed so the bubbles themselves are <see cref="Margin"/> from the right.
    /// </summary>
    public const double MuteRoom = 8;

    /// <summary>Gap kept between the pop-ups and the notices (toasts) beside or above them.</summary>
    public const double Gap = 8;

    /// <summary>The screen glow's width: an inset outline along the video's four edges, in the sender's colour.</summary>
    public const double GlowWidth = 3;

    /// <summary>How long the glow pulses (or, with animations off, simply shows).</summary>
    public static readonly TimeSpan PulseLength = TimeSpan.FromSeconds(1.6);

    /// <summary>How long the glow takes to fade out after the pulse.</summary>
    public static readonly TimeSpan FadeLength = TimeSpan.FromSeconds(0.4);

    /// <summary>One point of the glow's opacity over time. <c>Step</c>: jump there (no animation) rather than ease.</summary>
    public readonly record struct Frame(TimeSpan At, double Opacity, bool Step = false);

    /// <summary>
    /// The glow's opacity over its life. With animations: 0 → 1 → 0.35, twice, over 1.6 s, then a fade to 0 over 0.4 s.
    /// Without (Windows' animation setting off): no pulse, shown at full opacity for 1.6 s, then hidden at once. A new
    /// pop-up while it shows starts it again from the first frame, in the new sender's colour.
    /// </summary>
    public static IReadOnlyList<Frame> GlowFrames(bool animations)
    {
        if (!animations)
            return [new(TimeSpan.Zero, 1, Step: true), new(PulseLength, 0, Step: true)];
        double q = PulseLength.TotalSeconds / 4; // 0.4 s per rise or fall
        return
        [
            new(TimeSpan.Zero, 0),
            new(TimeSpan.FromSeconds(q), 1),
            new(TimeSpan.FromSeconds(2 * q), 0.35),
            new(TimeSpan.FromSeconds(3 * q), 1),
            new(PulseLength, 0.35),
            new(PulseLength + FadeLength, 0),
        ];
    }

    /// <summary>How long the glow lasts from a pop-up until it is gone: 2 s, or 1.6 s without animations.</summary>
    public static TimeSpan GlowLength(bool animations) => animations ? PulseLength + FadeLength : PulseLength;

    /// <summary>
    /// Whether a pop-up lights the screen: only in fullscreen, and only when it really popped up (a muted or hidden
    /// sender's message never pops up, so it never glows either).
    /// </summary>
    public static bool Glows(bool fullscreen, bool popped) => fullscreen && popped;

    /// <summary>
    /// The glow's four edge strips inside a video of this size (DIPs): top, bottom, left, right, as (x, y, width, height).
    /// The top and bottom span the whole width; the sides fit between them, so no corner is drawn twice.
    /// </summary>
    public static (double X, double Y, double Width, double Height)[] GlowEdges(double width, double height)
    {
        double w = Math.Max(0, width), h = Math.Max(0, height), g = Math.Min(GlowWidth, Math.Min(w, h) / 2);
        double side = Math.Max(0, h - 2 * g);
        return [(0, 0, w, g), (0, h - g, w, g), (0, g, g, side), (w - g, g, g, side)];
    }

    /// <summary>
    /// The pop-up stack's left edge within the video: right-aligned, the bubbles <see cref="Margin"/> from the right (the
    /// stack's own right edge is <see cref="MuteRoom"/> closer, for the mute icons).
    /// </summary>
    public static double StackLeft(double videoWidth, double stackWidth) => Math.Max(0, videoWidth - Margin + MuteRoom - stackWidth);

    /// <summary>
    /// Where the notices (toasts, bottom centre) go while pop-ups show: centred if they clear the pop-ups; else just left of
    /// them; and only when even that doesn't fit (a narrow window), lifted above them. Returns the notices' left edge
    /// within the video and how far to lift them.
    /// </summary>
    public static (double Left, double Lift) ToastPlacement(double videoWidth, double toastWidth, double popsWidth, double popsHeight)
    {
        double centred = Math.Max(Margin, (videoWidth - toastWidth) / 2);
        if (popsHeight <= 0 || popsWidth <= 0) return (centred, 0);
        double popsLeft = StackLeft(videoWidth, popsWidth);
        if (centred + toastWidth <= popsLeft - Gap) return (centred, 0);
        double beside = popsLeft - Gap - toastWidth;
        if (beside >= Margin) return (beside, 0);
        return (centred, popsHeight + Gap);
    }
}
