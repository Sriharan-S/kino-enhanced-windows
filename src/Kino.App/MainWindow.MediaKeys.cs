using Kino.Core.Protocol;
using Microsoft.UI.Xaml;
using Windows.Media;
using Windows.Media.Playback;

namespace Kino;

/// <summary>
/// Media keys and Windows' media overlay (C-12.10): they show what's playing and send play, pause, next and previous
/// through the screen, with the same permissions as the buttons, never straight to the local player. A MediaPlayer
/// with its own commands off gives the window a System Media Transport Controls session without playing anything.
/// </summary>
public sealed partial class MainWindow
{
    private MediaPlayer? _smtcOwner;
    private SystemMediaTransportControls? _smtc;
    private string? _smtcTitle, _smtcSubtitle;
    private (bool Toggle, bool Next, bool Previous, bool Playing)? _smtcState;

    private void InitMediaControls()
    {
        try
        {
            _smtcOwner = new MediaPlayer();
            _smtcOwner.CommandManager.IsEnabled = false; // its own play/pause would act on the (empty) MediaPlayer
            _smtc = _smtcOwner.SystemMediaTransportControls;
            _smtc.IsEnabled = false; // until something is loaded
            _smtc.ButtonPressed += (_, e) => _ui.TryEnqueue(() => OnMediaButton(e.Button));
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            Kino.Core.Diag.Add("media", $"no system media controls: {e.Message}");
            _smtc = null;
        }
    }

    private void DisposeMediaControls()
    {
        if (_smtc is not null) _smtc.IsEnabled = false;
        _smtcOwner?.Dispose();
        _smtcOwner = null;
        _smtc = null;
    }

    private void OnMediaButton(SystemMediaTransportControlsButton button)
    {
        switch (button)
        {
            case SystemMediaTransportControlsButton.Play when !IsPlaying:
            case SystemMediaTransportControlsButton.Pause when IsPlaying:
                OnPlayPauseClick(this, new RoutedEventArgs()); // checks the screen's permission itself
                break;
            case SystemMediaTransportControlsButton.Next when NextButton.IsEnabled:
                OnNextClick(this, new RoutedEventArgs());
                break;
            case SystemMediaTransportControlsButton.Previous when PreviousButton.IsEnabled:
                OnPreviousClick(this, new RoutedEventArgs());
                break;
        }
    }

    /// <summary>The overlay's title, state and buttons, from what the window shows. Cheap when nothing changed.</summary>
    private void UpdateMediaControls()
    {
        if (_smtc is not { } c) return;
        string? title = _session is { } s ? s.CurrentItem?.Name : _loadedFileName;
        if (string.IsNullOrWhiteSpace(title))
        {
            if (c.IsEnabled) c.IsEnabled = false;
            _smtcTitle = null;
            _smtcState = null;
            return;
        }
        if (!c.IsEnabled) c.IsEnabled = true;

        // Called on every position update: only talk to Windows when something changed.
        var state = (Toggle: _session?.Can(Permissions.PlaybackToggle) ?? true, Next: NextButton.IsEnabled,
            Previous: PreviousButton.IsEnabled, Playing: IsPlaying);
        if (state != _smtcState)
        {
            _smtcState = state;
            c.IsPlayEnabled = c.IsPauseEnabled = state.Toggle;
            c.IsNextEnabled = state.Next;
            c.IsPreviousEnabled = state.Previous;
            c.PlaybackStatus = state.Playing ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused;
        }

        string subtitle = _session?.Screen?.Name is { Length: > 0 } screen ? $"Kino · {screen}" : "Kino";
        if (title == _smtcTitle && subtitle == _smtcSubtitle) return;
        _smtcTitle = title;
        _smtcSubtitle = subtitle;
        var d = c.DisplayUpdater;
        d.Type = MediaPlaybackType.Video;
        d.VideoProperties.Title = title;
        d.VideoProperties.Subtitle = subtitle;
        d.Update();
    }
}
