using Kino.Core.Chat;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace Kino;

/// <summary>
/// The fullscreen attention glow (owner correction 2026-12-12, the same spec on every client; <see cref="ChatPops"/>):
/// when a chat pop-up appears in fullscreen, the edge of the whole video gets an inset outline, 3 px of the sender's
/// colour, that pulses (0 → 1 → 0.35, twice, over 1.6 s) and fades over 0.4 s; a new pop-up restarts it in the new
/// colour. Solid colour, no blur, no gradient. Four thin windowed popups (the only XAML drawn over the native video), one
/// per edge, that take no clicks. Since 0.6.2 they are open only while a glow runs (opened when it starts, closed when it
/// ends): four idle windows over the video for the whole of fullscreen made Windows compose the video's swap chain all the
/// time (the owner's hitches on HDR). Opened after the bars, the 3 px strips are drawn over the bars' outer edge.
/// </summary>
public sealed partial class MainWindow
{
    private readonly Popup[] _glowEdges = new Popup[4];
    private readonly SolidColorBrush _glowBrush = new(Microsoft.UI.Colors.Transparent);
    private Storyboard? _glow;

    private void OpenGlowEdges()
    {
        if (VideoArea.XamlRoot is null) return;
        for (int i = 0; i < _glowEdges.Length; i++)
        {
            _glowEdges[i] ??= new Popup
            {
                ShouldConstrainToRootBounds = false,
                IsHitTestVisible = false,
                Child = new Border { Background = _glowBrush, IsHitTestVisible = false, Opacity = 0 },
            };
            _glowEdges[i].XamlRoot = VideoArea.XamlRoot;
            _glowEdges[i].IsOpen = true;
        }
        LayoutGlow(VideoArea.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(0, 0)));
    }

    private void CloseGlowEdges() => StopGlow();

    /// <summary>Places the four strips along the video's edges. Called from <see cref="LayoutOverlays"/>.</summary>
    private void LayoutGlow(Windows.Foundation.Point origin)
    {
        if (_glowEdges[0] is null || !_glowEdges[0].IsOpen) return;
        var edges = ChatPops.GlowEdges(VideoArea.ActualWidth, VideoArea.ActualHeight);
        for (int i = 0; i < edges.Length; i++)
        {
            var (x, y, w, h) = edges[i];
            Place(_glowEdges[i], origin.X + x, origin.Y + y);
            var border = (Border)_glowEdges[i].Child;
            if (border.Width != w) border.Width = w;
            if (border.Height != h) border.Height = h;
        }
    }

    /// <summary>A pop-up appeared: in fullscreen, pulse the screen's edge in <paramref name="colour"/> (from the start again).</summary>
    private void StartGlow(Windows.UI.Color colour)
    {
        if (!ChatPops.Glows(_fullscreen, popped: true) || !OverlaysAllowed) return;
        if (_glowEdges[0] is not { IsOpen: true }) OpenGlowEdges();
        _glow?.Stop();
        _glowBrush.Color = colour;
        var story = new Storyboard();
        foreach (var popup in _glowEdges)
        {
            var frames = new DoubleAnimationUsingKeyFrames();
            foreach (var f in ChatPops.GlowFrames(Anim.Enabled))
                frames.KeyFrames.Add(f.Step
                    ? new DiscreteDoubleKeyFrame { KeyTime = f.At, Value = f.Opacity }
                    : new LinearDoubleKeyFrame { KeyTime = f.At, Value = f.Opacity });
            Storyboard.SetTarget(frames, popup.Child);
            Storyboard.SetTargetProperty(frames, "Opacity");
            story.Children.Add(frames);
        }
        story.Completed += (_, _) =>
        {
            if (_glow != story) return; // a newer glow took over
            _glow = null;
            CloseGlowEdges();
        };
        _glow = story;
        story.Begin();
    }

    private void StopGlow()
    {
        _glow?.Stop(); // back to the strips' own opacity: 0
        _glow = null;
        foreach (var p in _glowEdges) if (p is { IsOpen: true }) p.IsOpen = false;
    }
}
