using Kino.Core.Ui;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace Kino;

/// <summary>
/// The app's transitions in one place (<see cref="Motion"/>): opacity, scale and offset storyboards on Fluent's curves
/// (exact cubic Béziers, as key splines), all independent animations that run on the composition thread without layout.
/// With Windows' animation effects off they jump straight to the end and still call <c>done</c>.
/// </summary>
internal static class Anim
{
    /// <summary>Windows' "Animation effects" setting, read once (as the rest of the app does).</summary>
    public static readonly bool Enabled = new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;

    /// <summary>Fades <paramref name="element"/> to <paramref name="to"/>; returns the storyboard (null when not animated).</summary>
    public static Storyboard? Fade(UIElement element, double to, int ms, CubicBezier curve, Action? done = null)
    {
        var duration = Motion.Duration(ms, Enabled);
        if (duration == TimeSpan.Zero)
        {
            element.Opacity = to;
            done?.Invoke();
            return null;
        }
        var sb = new Storyboard();
        Add(sb, element, "Opacity", null, to, duration, curve);
        if (done is not null) sb.Completed += (_, _) => done();
        sb.Begin();
        return sb;
    }

    /// <summary>A card appearing: fades in and grows from 96 % (Fluent's dialog entrance), or shows at once.</summary>
    public static void PopIn(UIElement card, ScaleTransform scale, int ms = Motion.NormalMs)
    {
        var duration = Motion.Duration(ms, Enabled);
        if (duration == TimeSpan.Zero)
        {
            card.Opacity = 1;
            scale.ScaleX = scale.ScaleY = 1;
            return;
        }
        var sb = new Storyboard();
        Add(sb, card, "Opacity", 0, 1, duration, Motion.Decelerate);
        Add(sb, scale, "ScaleX", 0.96, 1, duration, Motion.Decelerate);
        Add(sb, scale, "ScaleY", 0.96, 1, duration, Motion.Decelerate);
        sb.Begin();
    }

    /// <summary>A pop-up bubble arriving: fades in while rising 8 DIPs into place.</summary>
    public static void RiseIn(FrameworkElement element)
    {
        var duration = Motion.Duration(Motion.FastMs, Enabled);
        if (duration == TimeSpan.Zero) return;
        var move = new TranslateTransform();
        element.RenderTransform = move;
        element.Opacity = 0;
        var sb = new Storyboard();
        Add(sb, element, "Opacity", 0, 1, duration, Motion.Decelerate);
        Add(sb, move, "Y", 8, 0, duration, Motion.Decelerate);
        sb.Begin();
    }

    /// <summary>One property from <paramref name="from"/> (null: where it is) to <paramref name="to"/> along <paramref name="curve"/>.</summary>
    private static void Add(Storyboard sb, DependencyObject target, string property, double? from, double to, TimeSpan duration, CubicBezier curve)
    {
        var a = new DoubleAnimationUsingKeyFrames();
        if (from is double f) a.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = f });
        a.KeyFrames.Add(new SplineDoubleKeyFrame
        {
            KeyTime = duration,
            Value = to,
            KeySpline = new KeySpline
            {
                ControlPoint1 = new Windows.Foundation.Point(curve.X1, curve.Y1),
                ControlPoint2 = new Windows.Foundation.Point(curve.X2, curve.Y2),
            },
        });
        Storyboard.SetTarget(a, target);
        Storyboard.SetTargetProperty(a, property);
        sb.Children.Add(a);
    }
}
