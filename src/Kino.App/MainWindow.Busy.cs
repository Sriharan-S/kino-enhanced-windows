using Kino.Core;
using Kino.Core.Ui;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Kino;

/// <summary>
/// Feedback while something takes a moment (owner request 2026-12-13, 0.6.1). Over the video: a small ring on a subtle
/// dark circle while libmpv opens a file or waits for data or a seek (<see cref="Kino.Player.MpvPlayer.IsBusy"/>), shown
/// only after <see cref="BusyFeedback.ShowAfterMs"/> so quick seeks don't flash it, with "Buffering…" (or "Loading…")
/// under it after <see cref="BusyFeedback.TextAfterMs"/>, and gone as soon as playback goes on; in fullscreen too. On
/// buttons that start something slow (Join, Create, Check for updates): a ring inside the button and what it's doing
/// ("Joining…"), the button disabled meanwhile, and the button as it was afterwards.
/// </summary>
public sealed partial class MainWindow
{
    private DispatcherQueueTimer? _busyTimer;
    private long _busySince = -1; // Environment.TickCount64 when the player became busy, -1 when it isn't
    private bool _busyShown;

    /// <summary>The player's busy state changed (from libmpv's thread, marshalled here), or the page or a dialog did.</summary>
    private void UpdateBusy()
    {
        if (_closing) return;
        bool busy = (_player.IsBusy || _ytExtracting) && !_ytActive && _page == Page.Video && _loadedFileName is not null; // also while yt-dlp reads a YouTube video
        if (!busy)
        {
            if (_busySince >= 0 && _busyShown) Log.Info("ui", $"busy indicator off after {(Environment.TickCount64 - _busySince) / 1000.0:0.0} s");
            _busySince = -1;
            _busyTimer?.Stop();
            ShowBusy(false);
            return;
        }
        if (_busySince < 0) _busySince = Environment.TickCount64;
        if (_busyTimer is null)
        {
            _busyTimer = _ui.CreateTimer();
            _busyTimer.Interval = TimeSpan.FromMilliseconds(100);
            _busyTimer.Tick += (_, _) => BusyTick();
        }
        if (!_busyTimer.IsRunning) _busyTimer.Start();
        BusyTick();
    }

    private void BusyTick()
    {
        if (_busySince < 0 || _closing)
        {
            _busyTimer?.Stop();
            return;
        }
        var stage = BusyFeedback.Stage(Environment.TickCount64 - _busySince);
        if (stage == BusyStage.Hidden) return;
        if (!_busyShown) Log.Info("ui", $"busy indicator on ({(_player.IsBusy && _player.IsBuffering ? "buffering" : "opening")})");
        BusyText.Text = _player.IsBuffering ? "Buffering…" : "Loading…";
        ShowBusy(true, withText: stage == BusyStage.RingAndText);
        if (stage == BusyStage.RingAndText) _busyTimer?.Stop(); // nothing more to change until it ends
    }

    private void ShowBusy(bool show, bool withText = false)
    {
        bool open = show && OverlaysAllowed && VideoArea.XamlRoot is not null;
        BusyTextBox.Opacity = open && withText ? 1 : 0;
        if (open == _busyShown && BusyPopup.IsOpen == open) return;
        _busyShown = open;
        BusyRing.IsActive = open;
        if (open)
        {
            BusyPopup.XamlRoot ??= VideoArea.XamlRoot;
            LayoutBusy(VideoArea.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(0, 0)));
        }
        BusyPopup.IsOpen = open;
    }

    /// <summary>The middle of the video. Called from <see cref="LayoutOverlays"/>.</summary>
    private void LayoutBusy(Windows.Foundation.Point origin)
    {
        if (!BusyPopup.IsOpen && !_busyShown) return;
        var (x, y) = BusyFeedback.Centre(VideoArea.ActualWidth, VideoArea.ActualHeight, BusyBox.Width);
        Place(BusyPopup, origin.X + x, origin.Y + y);
    }

    // ---- Buttons that start something slow -----------------------------------------------------------------

    private readonly Dictionary<Button, (object? Content, string Name)> _busyButtons = [];

    /// <summary>
    /// <paramref name="busyText"/>: the button shows a small ring and the text ("Joining…") and can't be clicked; null: it
    /// shows what it showed before (its enabled state is the caller's to set again).
    /// </summary>
    private void SetButtonBusy(Button button, string? busyText)
    {
        if (busyText is null)
        {
            if (_busyButtons.Remove(button, out var was))
            {
                button.Content = was.Content;
                AutomationProperties.SetName(button, was.Name);
            }
            return;
        }
        _busyButtons.TryAdd(button, (button.Content, AutomationProperties.GetName(button)));
        button.Content = BusyContent(busyText);
        AutomationProperties.SetName(button, busyText);
        button.IsEnabled = false;
    }

    /// <summary>A small ring and the text, as a button's content.</summary>
    internal static StackPanel BusyContent(string text)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        panel.Children.Add(new ProgressRing { Width = 16, Height = 16, IsActive = true, VerticalAlignment = VerticalAlignment.Center });
        panel.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        return panel;
    }
}
