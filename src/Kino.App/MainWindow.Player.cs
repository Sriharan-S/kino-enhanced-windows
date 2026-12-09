using Kino.Core.Media;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace Kino;

/// <summary>
/// Local player features (spec §15.4, §16): picture and sound settings, audio tracks, personal sync offset, volume boost,
/// mute and resume positions (fullscreen and keyboard shortcuts: MainWindow.Chrome.cs). None of this is ever sent to a theatre.
/// </summary>
public sealed partial class MainWindow
{
    private LocalPrefs _prefs = new();
    private string _prefsFile = "";
    private string? _viewKey;          // prefs key of the loaded file
    private bool _syncingViewControls; // true while filling the flyout from settings
    private bool _fullscreen;
    private GridLength _sideWidthBeforeFullscreen;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _resumeTimer;

    private const string ResumedPrefix = "Resumed at ";

    private void InitPlayerFeatures()
    {
        _prefsFile = LocalPrefs.PathFor(_opt.Profile);
        _prefs = LocalPrefs.Load(_prefsFile);
        OverlayToggle.IsChecked = _prefs.SyncDetailsShown; // C-20.8: the release decides until the viewer does

        foreach (var a in ViewSettings.Aspects) AspectBox.Items.Add(a == "original" ? "Original" : a);
        foreach (var (label, _) in FitModes) FitBox.Items.Add(label);
        InitSubtitles();

        _resumeTimer = _ui.CreateTimer();
        _resumeTimer.Interval = TimeSpan.FromSeconds(5);
        _resumeTimer.Tick += (_, _) => RememberPosition();
        _resumeTimer.Start();
    }

    private static readonly (string Label, FitMode Mode)[] FitModes =
        [("Fit", FitMode.Fit), ("Fit width", FitMode.FitWidth), ("Fit height", FitMode.FitHeight), ("Stretch", FitMode.Stretch), ("Fill (crop)", FitMode.Fill)];

    // ---- Per-file view settings ------------------------------------------------------------------

    private ViewSettings CurrentView => _prefs.ViewFor(_viewKey);

    /// <summary>A file finished loading: apply its picture settings, offset and (solo only) resume position.</summary>
    private void OnFileReady(string pathOrUrl)
    {
        _viewKey = LocalPrefs.KeyFor(pathOrUrl);
        ApplyView();
        _ = ApplySubtitlesAsync();
        if (_session is null && _prefs.ResumeAt(_viewKey) is double at)
        {
            _player.SeekAbsolute(at);
            Toast($"{ResumedPrefix}{PlaylistRow.Format(at)} · Home restarts");
        }
    }

    private void ApplyView()
    {
        var v = CurrentView;
        double aspect = VideoArea.ActualHeight > 0 ? VideoArea.ActualWidth / VideoArea.ActualHeight : 16.0 / 9;
        _player.ApplyView(v, aspect);
        if (_session is { } s) s.Engine.PersonalOffsetMs = v.SyncOffsetMs; // applied inside the drift formula (§14.15)
    }

    private void SaveView(ViewSettings v)
    {
        v = v.Clamped();
        if (_viewKey is not null && (PerFileBox.IsChecked == true || _prefs.HasOverride(_viewKey))) _prefs.PerFile[_viewKey] = v;
        else _prefs.Defaults = v;
        _prefs.Save(_prefsFile);
        ApplyView();
    }

    private void OnPictureFlyoutOpening(object sender, object e)
    {
        FitFlyout(PictureScroll, PictureButton);
        _syncingViewControls = true;
        var v = CurrentView;
        ZoomSlider.Value = Math.Round(v.Zoom * 100);
        ZoomSlider.Header = $"Zoom: {ZoomSlider.Value:0}%";
        PanXSlider.Value = v.PanX * 100;
        PanYSlider.Value = v.PanY * 100;
        PanRow.Visibility = v.Zoom > 1.0 ? Visibility.Visible : Visibility.Collapsed;
        AspectBox.SelectedIndex = Math.Max(0, Array.IndexOf(ViewSettings.Aspects, v.Aspect));
        FitBox.SelectedIndex = Math.Max(0, Array.FindIndex(FitModes, f => f.Mode == v.Fit));
        SyncOffsetBox.Value = v.SyncOffsetMs;
        SyncOffsetBox.IsEnabled = _session is not null;
        PerFileBox.IsEnabled = _viewKey is not null;
        PerFileBox.IsChecked = _prefs.HasOverride(_viewKey);

        _syncingViewControls = false;
    }

    /// <summary>
    /// A control bar flyout opens above its button, right-aligned with it, so it stays inside the window; its content
    /// scrolls within the room above the button instead of running off the screen.
    /// </summary>
    private void FitFlyout(ScrollViewer content, FrameworkElement button)
    {
        double top = button.TransformToVisual(Root).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
        content.MaxHeight = Math.Max(200, top - 48); // the flyout's own padding and a margin under the title bar
    }

    private void OnViewControlChanged(object sender, object e)
    {
        if (_syncingViewControls || _player is null || _prefsFile.Length == 0) return; // also fires while XAML loads
        double zoom = ZoomSlider.Value / 100;
        ZoomSlider.Header = $"Zoom: {ZoomSlider.Value:0}%"; // the value in the label, not in a tip over it
        PanRow.Visibility = zoom > 1.0 ? Visibility.Visible : Visibility.Collapsed;
        SaveView(CurrentView with
        {
            Zoom = zoom,
            PanX = zoom > 1.0 ? PanXSlider.Value / 100 : 0,
            PanY = zoom > 1.0 ? PanYSlider.Value / 100 : 0,
            Aspect = ViewSettings.Aspects[Math.Max(0, AspectBox.SelectedIndex)],
            Fit = FitModes[Math.Max(0, FitBox.SelectedIndex)].Mode,
        });
    }

    private void OnSyncOffsetChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_syncingViewControls || _player is null || _prefsFile.Length == 0 || double.IsNaN(args.NewValue)) return;
        SaveView(CurrentView with { SyncOffsetMs = Math.Round(args.NewValue) });
    }

    private void OnPerFileToggle(object sender, RoutedEventArgs e)
    {
        if (_viewKey is null) return;
        if (PerFileBox.IsChecked == true) _prefs.PerFile[_viewKey] = CurrentView;
        else _prefs.PerFile.Remove(_viewKey);
        _prefs.Save(_prefsFile);
        ApplyView();
    }

    private void OnResetViewClick(object sender, RoutedEventArgs e)
    {
        if (_viewKey is not null) _prefs.PerFile.Remove(_viewKey);
        _prefs.Defaults = new ViewSettings();
        _prefs.Save(_prefsFile);
        ApplyView();
        OnPictureFlyoutOpening(this, EventArgs.Empty);
    }

    // ---- Volume, boost and mute --------------------------------------------------------------------

    private bool _restoringVolume;

    private void OnVolumeChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_player is null || _restoringVolume) return;
        if (e.NewValue > 100 && !_prefs.BoostAccepted)
        {
            // One-time disclaimer before going above 100% (spec §16).
            _restoringVolume = true;
            VolumeSlider.Value = 100;
            _restoringVolume = false;
            FlyoutBase.ShowAttachedFlyout(VolumeSlider);
            return;
        }
        _player.SetVolume(e.NewValue);
        UpdateVolumeIcon();
        _yt?.SetVolume(Math.Min(100, e.NewValue)); // YouTube has no boost
        _prefs.Volume = e.NewValue;
    }

    private void OnBoostAccept(object sender, RoutedEventArgs e)
    {
        _prefs.BoostAccepted = true;
        _prefs.Save(_prefsFile);
        BoostFlyout.Hide();
        VolumeSlider.Value = 120;
    }

    private void OnBoostDecline(object sender, RoutedEventArgs e) => BoostFlyout.Hide();

    private void OnMuteToggle(object sender, RoutedEventArgs e) => SetMuted(!_muted);

    private void SetMuted(bool muted)
    {
        _muted = muted;
        UpdateVolumeIcon();
        _player.SetMuted(muted);
        _yt?.SetMuted(muted);
    }

    private (double Target, long At)? _pendingSeek;

    /// <summary>
    /// Relative seek from the active player's position (libmpv, or YouTube during YouTube items). For 2 s after a press
    /// the next one builds on its target, so quick presses add up before the screen's new anchor reaches the player.
    /// </summary>
    private void SeekBy(double seconds)
    {
        long now = Environment.TickCount64;
        double? from = _pendingSeek is { } p && now - p.At < 2000
            ? p.Target + (IsPlaying ? (now - p.At) / 1000.0 : 0)
            : _switch.Position;
        if (from is not double pos) return;
        double target = Math.Max(0, pos + seconds);
        SeekTo(target);
    }

    /// <summary>Solo: seek here. In a screen: seek for everyone, if allowed.</summary>
    private async void SeekTo(double seconds)
    {
        _pendingSeek = (seconds, Environment.TickCount64); // the next relative seek builds on this one
        if (_session is null) _player.SeekAbsolute(seconds);
        else if (_session.Can(Kino.Core.Protocol.Permissions.PlaybackSeek)) await _session.SeekAsync(seconds);
    }

    // ---- Resume positions (§13.7) ----------------------------------------------------------------------

    private void RememberPosition()
    {
        if (_viewKey is null || _paused) return;
        // In a screen, only the current item's own file, once it is the one loaded (as the web).
        if (_session is { } s && (s.CurrentItem is not { } item || s.Engine.LoadedItemId != item.Id || item.IsYouTube)) return;
        double pos = _player.GetPosition();
        if (!double.IsFinite(pos)) return;
        _prefs.SetResume(_viewKey, pos, double.IsNaN(_duration) ? null : _duration, DateTimeOffset.Now);
        _prefs.Save(_prefsFile);
    }

    private const string ResumeOfferPrefix = "You were at ";
    private string? _resumeOfferKey, _resumeAnswered;

    /// <summary>
    /// In a screen (C-13.21, the web's rule and words): someone who may seek is offered "Resume from m:ss" for a file they
    /// watched before, while the screen is still near its start; it seeks for everyone. Never applied by itself. Checked
    /// on every sync tick, so the offer goes once the item is past its start or the permission goes.
    /// </summary>
    private void UpdateResumeOffer()
    {
        double? at = null;
        string? key = null;
        if (_session is { CurrentItem: { IsYouTube: false } item, Engine.Anchor: { } anchor } s && s.Engine.LoadedItemId == item.Id && _viewKey is { } k)
        {
            key = k;
            at = _prefs.ResumeOffer(k, anchor.ExpectedAt(s.Clock.TheatreNowMs), s.Can(Kino.Core.Protocol.Permissions.PlaybackSeek), _resumeAnswered);
        }
        if (at is not double seconds)
        {
            if (_resumeOfferKey is not null) RemoveToasts(ResumeOfferPrefix);
            _resumeOfferKey = null;
            return;
        }
        if (_resumeOfferKey == key) return; // already shown
        _resumeOfferKey = key;
        var session = _session!;
        string time = PlaylistRow.Format(seconds);
        void Accept()
        {
            _resumeAnswered = key;
            Kino.Core.Diag.Add("ui", $"resume from {seconds:0.0}");
            if (_session == session) _ = session.SeekAsync(seconds);
        }
        Toast($"{ResumeOfferPrefix}{time} last time.", sticky: true, action: ($"Resume from {time}", Accept),
              dismissed: () => _resumeAnswered = key);
    }
}
