namespace Kino.Core.Ui;

public enum BusyStage { Hidden, Ring, RingAndText }

/// <summary>
/// The buffering indicator over the video (owner request 2026-12-13, 0.6.1): nothing for the first
/// <see cref="ShowAfterMs"/> (a quick seek never flashes it), then a small ring, then a short word under it from
/// <see cref="TextAfterMs"/>; centred on the video.
/// </summary>
public static class BusyFeedback
{
    public const long ShowAfterMs = 300, TextAfterMs = 2000;

    /// <summary>The indicator's height: the 56 px circle, the gap and the word's line.</summary>
    public const double BoxHeight = 56 + 8 + 22;

    public static BusyStage Stage(long busyForMs) =>
        busyForMs < ShowAfterMs ? BusyStage.Hidden : busyForMs < TextAfterMs ? BusyStage.Ring : BusyStage.RingAndText;

    /// <summary>Where the indicator's box goes so its circle is in the middle of the video (never off its top or left).</summary>
    public static (double X, double Y) Centre(double videoWidth, double videoHeight, double boxWidth) =>
        (Math.Max(0, (videoWidth - boxWidth) / 2), Math.Max(0, videoHeight / 2 - 28));
}
