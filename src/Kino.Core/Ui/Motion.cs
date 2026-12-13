namespace Kino.Core.Ui;

/// <summary>
/// One set of transitions for the whole app (owner request 2026-12-12): short (150–250 ms), Fluent's easing curves, and
/// none at all when Windows' "Animation effects" is off (<c>UISettings.AnimationsEnabled</c>).
/// </summary>
public static class Motion
{
    /// <summary>Small things: a fade, a pop-up appearing or going, the bars hiding.</summary>
    public const int FastMs = 150;

    /// <summary>The side panel opening or closing, a dialog appearing, a page fading in.</summary>
    public const int NormalMs = 200;

    /// <summary>The longest transition in the app.</summary>
    public const int SlowMs = 250;

    /// <summary>A transition's length: <paramref name="ms"/>, or zero (jump straight to the end) with animations off.</summary>
    public static TimeSpan Duration(int ms, bool animations) => animations ? TimeSpan.FromMilliseconds(Math.Clamp(ms, 0, SlowMs)) : TimeSpan.Zero;

    /// <summary>Fluent's decelerate curve, for things coming in: fast at first, settling gently.</summary>
    public static readonly CubicBezier Decelerate = new(0.1, 0.9, 0.2, 1);

    /// <summary>Fluent's accelerate curve, for things going away.</summary>
    public static readonly CubicBezier Accelerate = new(0.7, 0, 1, 0.5);

    /// <summary>Fluent's standard curve, for something moving from one place to another on screen.</summary>
    public static readonly CubicBezier Standard = new(0.8, 0, 0.2, 1);

    /// <summary>
    /// Where a transition is after <paramref name="elapsed"/> of <paramref name="duration"/>, eased: 0 at the start, 1 at
    /// the end (and from then on). A zero duration is already at the end.
    /// </summary>
    public static double Progress(TimeSpan elapsed, TimeSpan duration, CubicBezier curve)
    {
        if (duration <= TimeSpan.Zero) return 1;
        double t = Math.Clamp(elapsed.TotalMilliseconds / duration.TotalMilliseconds, 0, 1);
        return curve.Ease(t);
    }

    public static double Lerp(double from, double to, double p) => from + (to - from) * p;

    /// <summary>
    /// The side panel's column width at a point of its open or close animation. Rounded to whole DIPs, so the video
    /// window (moved once per frame) isn't resized for sub-pixel changes.
    /// </summary>
    public static double PanelWidth(double from, double to, TimeSpan elapsed, TimeSpan duration)
    {
        var curve = to > from ? Decelerate : Accelerate;
        double width = Math.Round(Lerp(from, to, Progress(elapsed, duration, curve)));
        // Never outside the two ends (a column can't be negative; 0.6.1): whatever the curve or the clock does.
        return double.IsFinite(width) ? Math.Clamp(width, Math.Min(from, to), Math.Max(from, to)) : to;
    }
}

/// <summary>A CSS-style cubic Bézier easing curve from (0, 0) to (1, 1) through two control points.</summary>
public readonly record struct CubicBezier(double X1, double Y1, double X2, double Y2)
{
    /// <summary>The eased value at time <paramref name="t"/> (0–1): solve x(s) = t for s, then return y(s).</summary>
    public double Ease(double t)
    {
        if (t <= 0) return 0;
        if (t >= 1) return 1;
        double s = t;
        for (int i = 0; i < 8; i++) // Newton's method, then bisection if it stalls
        {
            double x = Sample(X1, X2, s) - t;
            if (Math.Abs(x) < 1e-6) return Sample(Y1, Y2, s);
            double d = Slope(X1, X2, s);
            if (Math.Abs(d) < 1e-6) break;
            s -= x / d;
        }
        double lo = 0, hi = 1;
        s = t;
        for (int i = 0; i < 40; i++)
        {
            double x = Sample(X1, X2, s);
            if (Math.Abs(x - t) < 1e-7) break;
            if (x < t) lo = s; else hi = s;
            s = (lo + hi) / 2;
        }
        return Sample(Y1, Y2, s);
    }

    private static double Sample(double a, double b, double s) => ((1 - 3 * b + 3 * a) * s + (3 * b - 6 * a)) * s * s + 3 * a * s;

    private static double Slope(double a, double b, double s) => 3 * (1 - 3 * b + 3 * a) * s * s + 2 * (3 * b - 6 * a) * s + 3 * a;
}
