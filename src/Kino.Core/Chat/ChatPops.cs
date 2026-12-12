namespace Kino.Core.Chat;

/// <summary>
/// Chat pop-ups over the video (owner request 2026-12-12, the same on every client; it reverses the bottom-left
/// placement of 2026-12-08): bottom right, newest at the bottom, right-aligned, 16 px from the right and the bottom (plus
/// the fullscreen bottom bar while it shows). In fullscreen each new bubble gets a 2 px outline in the sender's colour and
/// an outer ring, 3 px wide, in that colour at 45 % opacity, that pulses and then fades, leaving the outline.
/// </summary>
public static class ChatPops
{
    /// <summary>Distance from the video's right and bottom edges (DIPs).</summary>
    public const double Margin = 16;

    /// <summary>
    /// Each bubble keeps this much room on its right (and top) for its mute icon, which sits on its top right corner. The
    /// stack is placed so the bubbles themselves (in fullscreen, their rings) are <see cref="Margin"/> from the right.
    /// </summary>
    public const double MuteRoom = 8;

    /// <summary>Gap kept between the pop-ups and the notices (toasts) beside or above them.</summary>
    public const double Gap = 8;

    /// <summary>The outline's width in fullscreen, and the ring's.</summary>
    public const double OutlineWidth = 2, RingWidth = 3;

    /// <summary>The ring's colour opacity (its colour is the sender's).</summary>
    public const double RingAlpha = 0.45;

    /// <summary>How long the ring pulses (or, with animations off, simply shows).</summary>
    public static readonly TimeSpan PulseLength = TimeSpan.FromSeconds(1.6);

    /// <summary>How long the ring takes to fade out after the pulse.</summary>
    public static readonly TimeSpan FadeLength = TimeSpan.FromSeconds(0.4);

    /// <summary>One point of the ring's opacity over time. <c>Step</c>: jump there (no animation) rather than ease.</summary>
    public readonly record struct Frame(TimeSpan At, double Opacity, bool Step = false);

    /// <summary>
    /// The ring's opacity over its life. With animations: 0 → 1 → 0.35, twice, over 1.6 s, then a fade to 0. Without
    /// (Windows' animation setting off): no pulse, shown at full opacity for 1.6 s, then hidden at once.
    /// </summary>
    public static IReadOnlyList<Frame> RingFrames(bool animations)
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

    /// <summary>The ring's colour: the sender's, at <see cref="RingAlpha"/> (as an 8-bit alpha).</summary>
    public static byte RingAlphaByte => (byte)Math.Round(RingAlpha * 255);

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
