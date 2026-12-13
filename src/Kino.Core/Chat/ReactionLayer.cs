namespace Kino.Core.Chat;

/// <summary>
/// Where reactions show over the video (0.6.2; the web's C-18.3.2 placement). Before 0.6.2 each reaction received was a
/// windowed popup of its own, closed in the middle of its animation when a seventh came: the owner's two crashes in XAML
/// (one 1.4 s after a burst of hearts) followed exactly that. Now one layer (a band along the bottom of the video) stays
/// open and the reactions are elements inside it: at most <see cref="Max"/> at once, the oldest element removed first.
/// </summary>
public static class ReactionLayer
{
    /// <summary>Reactions in flight at once; a new one beyond this removes the oldest.</summary>
    public const int Max = 6;

    /// <summary>Each reaction's box: the emoji, the name under it, and room above to rise into.</summary>
    public const double BoxWidth = 120, BoxHeight = 120;

    /// <summary>How far a reaction rises (when Windows' animations are on) while it fades over 3 s.</summary>
    public const double Rise = 40;

    /// <summary>The band's gap above the bottom of the video (or above the fullscreen bar while it shows).</summary>
    public const double BottomGap = 12;

    /// <summary>How many of the oldest to remove before adding one more to <paramref name="inFlight"/>.</summary>
    public static int ToRemove(int inFlight, int max = Max) => Math.Max(0, inFlight + 1 - max);

    /// <summary>
    /// The box's left edge in the band (as wide as the video): somewhere from 8 % to 78 % across, like the web, but left of
    /// the chat pop-ups when they show (<paramref name="popsWidth"/> &gt; 0), so a reaction never sits on their buttons.
    /// <paramref name="random"/> is in [0, 1).
    /// </summary>
    public static double Left(double videoWidth, double popsWidth, double random)
    {
        double span = videoWidth * 0.78;
        if (popsWidth > 0) span = Math.Min(span, videoWidth - 16 - popsWidth - 8 - BoxWidth / 2);
        double start = videoWidth * 0.08;
        double x = start + Math.Clamp(random, 0, 1) * Math.Max(0, span - start) - BoxWidth / 2;
        return Math.Clamp(x, 0, Math.Max(0, videoWidth - BoxWidth));
    }

    /// <summary>The band's top inside the video: its bottom <see cref="BottomGap"/> above the video's bottom or the bar.</summary>
    public static double Top(double videoHeight, double bottomInset) => Math.Max(0, videoHeight - BottomGap - bottomInset - BoxHeight);
}
