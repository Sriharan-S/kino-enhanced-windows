using Kino.Core.Media;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace Kino;

/// <summary>
/// Notices over the bottom of the video (C-19.4): a rejected action, a rate limit, "Resumed at…" stay 6 s; errors that
/// need an action (a file that won't play, a codec, YouTube) stay until dismissed or the item changes. At most 3. Nothing
/// else writes here, unlike the sync overlay, which rewrites itself every tick.
/// </summary>
public sealed partial class MainWindow
{
    private const int ToastSeconds = 6, MaxToasts = 3;
    private const double ToastWidth = 380;

    /// <summary>Shows a notice; the same text again replaces the old one (and restarts its time).</summary>
    /// <param name="action">A button before Dismiss (e.g. "Resume from 12:34"); pressing it also closes the notice.</param>
    /// <param name="dismissed">Called when Dismiss is pressed.</param>
    private void Toast(string text, bool sticky = false, (string Label, Action Run)? action = null, Action? dismissed = null)
    {
        foreach (var old in ToastStack.Children.OfType<Border>().Where(b => (b.Tag as ToastTag)?.Text == text).ToList())
            ToastStack.Children.Remove(old);

        var message = new TextBlock { Text = text, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(message);
        var box = new Border
        {
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xE6, 0x20, 0x20, 0x20)),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 8, 8, 8),
            Child = grid,
            Tag = new ToastTag(text, sticky),
        };
        if (action is var (label, run))
        {
            var act = new Button { Content = label, Padding = new Thickness(8, 2, 8, 2), RequestedTheme = ElementTheme.Dark, Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
            act.Click += (_, _) =>
            {
                RemoveToast(box);
                run();
            };
            Grid.SetColumn(act, 1);
            grid.Children.Add(act);
        }
        if (sticky)
        {
            var close = new Button { Content = "Dismiss", Padding = new Thickness(8, 2, 8, 2), RequestedTheme = ElementTheme.Dark };
            close.Click += (_, _) =>
            {
                RemoveToast(box);
                dismissed?.Invoke();
            };
            Grid.SetColumn(close, 2);
            grid.Children.Add(close);
        }
        ToastStack.Children.Add(box);
        while (ToastStack.Children.Count > MaxToasts) ToastStack.Children.RemoveAt(0);
        if (!sticky)
        {
            var timer = _ui.CreateTimer();
            timer.Interval = TimeSpan.FromSeconds(ToastSeconds);
            timer.IsRepeating = false;
            timer.Tick += (_, _) => RemoveToast(box);
            timer.Start();
        }
        UpdateToasts();
    }

    private void RemoveToast(Border box)
    {
        ToastStack.Children.Remove(box);
        UpdateToasts();
    }

    /// <summary>A new item or file: errors about the old one no longer apply.</summary>
    private void ClearStickyToasts()
    {
        foreach (var b in ToastStack.Children.OfType<Border>().Where(b => (b.Tag as ToastTag)?.Sticky == true).ToList())
            ToastStack.Children.Remove(b);
        UpdateToasts();
    }

    /// <summary>Removes the notices whose text starts with <paramref name="prefix"/>.</summary>
    private void RemoveToasts(string prefix)
    {
        foreach (var b in ToastStack.Children.OfType<Border>().Where(b => (b.Tag as ToastTag)?.Text.StartsWith(prefix, StringComparison.Ordinal) == true).ToList())
            ToastStack.Children.Remove(b);
        UpdateToasts();
    }

    private void ClearToasts()
    {
        ToastStack.Children.Clear();
        UpdateToasts();
    }

    private void UpdateToasts()
    {
        ToastPopup.IsOpen = ToastStack.Children.Count > 0 && OverlaysAllowed;
        if (ToastPopup.IsOpen) LayoutOverlays();
    }

    /// <summary>Bottom centre of the video, clear of the fullscreen bars. Called from <see cref="LayoutOverlays"/>.</summary>
    /// <remarks>Chat pop-ups (bottom right, <paramref name="popsWidth"/> wide and <paramref name="popsHeight"/> tall) move the notices left of them, or up when there is no room.</remarks>
    private void LayoutToasts(Point origin, double bottomInset, double popsWidth = 0, double popsHeight = 0)
    {
        double width = Math.Min(ToastWidth, Math.Max(200, VideoArea.ActualWidth - 32));
        if (ToastStack.Width != width) ToastStack.Width = width;
        ToastStack.Measure(new Size(width, double.PositiveInfinity));
        // Bottom centre; left of the chat pop-ups (bottom right) when they would overlap, above them only if there's no room.
        var (left, lift) = Kino.Core.Chat.ChatPops.ToastPlacement(VideoArea.ActualWidth, width, popsWidth, popsHeight);
        Place(ToastPopup, origin.X + left, origin.Y + Math.Max(0, VideoArea.ActualHeight - 16 - bottomInset - lift - ToastStack.DesiredSize.Height));
    }

    private sealed record ToastTag(string Text, bool Sticky);

    /// <summary>
    /// libmpv's errors. A link that won't play says why (C-14.11, as the web): first the general reason, then what the
    /// server answered (a refusal with its status, a web page, or no answer at all) once it has been asked. In a screen, a
    /// link item's notice offers "Use my own link…" (or "Use the shared link" when your own one failed).
    /// </summary>
    private void OnPlayerError(string message)
    {
        if (OnNativeYouTubeError(message)) return; // a YouTube stream: retried once, else YouTube's own player
        string? source = _loadingPath ?? _loadedPath;
        if (message.StartsWith("Can't play", StringComparison.Ordinal) && source is { } url && url.Contains("://", StringComparison.Ordinal))
        {
            Toast(LinkProbe.General, sticky: true, action: OwnLinkAction());
            _ = ExplainLinkAsync(url);
            return;
        }
        Toast(message, sticky: NeedsAction(message));
    }

    private async Task ExplainLinkAsync(string url)
    {
        string? reason;
        if (GoogleDrive.IsDrive(url))
        {
            // Drive's own reason (private, download limit, virus scan, gone) rather than "a web page" (0.6.1).
            var answer = await LinkProbe.ProbeAsync(Http, url, pageBytes: GoogleDrive.PageBytes);
            reason = GoogleDrive.Explain(GoogleDrive.Classify(answer)) ?? LinkProbe.Explain(answer);
        }
        else reason = await LinkProbe.ExplainAsync(Http, url);
        Kino.Core.Diag.Add("media", $"link probe: {reason ?? "nothing more"}");
        if (reason is null || (_loadingPath ?? _loadedPath) != url) return; // nothing to add, or another file since
        RemoveToasts(LinkProbe.General);
        Toast(reason, sticky: true, action: OwnLinkAction());
    }

    /// <summary>libmpv's errors: a file or codec it can't play needs an action; a failed command is only worth a moment.</summary>
    private static bool NeedsAction(string playerError) =>
        playerError.StartsWith("Can't play", StringComparison.Ordinal) || playerError.Contains("codec", StringComparison.OrdinalIgnoreCase);
}
