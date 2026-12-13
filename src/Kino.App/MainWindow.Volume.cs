using Kino.Core.Media;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace Kino;

/// <summary>
/// Volume, boost and mute (owner requests 2026-12-13, spec §16). The slider's 0–100% is the normal range; past a tick at
/// 100% its track is the boost zone (to 200%), marked in the caution colour, and the percentage beside it turns that
/// colour too. Dragging past 100% asks first, once per session (<see cref="VolumeRules"/>): "Boost anyway" or "Keep at
/// 100%". Why 0.5.0 never asked: the warning was "one-time" for ever (saved in prefs.json), so after one "Allow" it never
/// showed again, and the ↑ key stopped at 100% without saying why. The mouse wheel over the video changes the volume in
/// 5% steps (stopping at 100% unless boost was accepted this session), as ↑/↓ do; after any change the volume shows top
/// left over the video for 1.5 s, as VLC does.
/// </summary>
public sealed partial class MainWindow
{
    private bool _restoringVolume;
    private bool _boostAccepted; // this session only
    private double _boostWanted;
    private int _wheelRemainder;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _volumePopupTimer;
    private static readonly SolidColorBrush BoostBrush = new(Windows.UI.Color.FromArgb(0xFF, 0xF2, 0xC0, 0x63)); // the bar is always dark

    private void InitVolume()
    {
        BoostWarningText.Text = VolumeRules.Warning;
        VolumeBox.SizeChanged += (_, _) => DrawBoostMarks();
        _videoHost.Wheel += delta => _ui.TryEnqueue(() => OnVideoWheel(delta)); // after the window procedure returns
        VideoArea.PointerWheelChanged += (_, e) => // YouTube items: the web view lets the wheel through to the area under it
        {
            OnVideoWheel(e.GetCurrentPoint(VideoArea).Properties.MouseWheelDelta);
            e.Handled = true;
        };
        UpdateVolumeIcon();
    }

    private void OnVolumeChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_player is null || _restoringVolume) return;
        var change = VolumeRules.Slider(e.NewValue, _boostAccepted);
        if (change.Warn)
        {
            _boostWanted = e.NewValue;
            SetSliderQuietly(VolumeRules.Normal);
            ApplyVolume(VolumeRules.Normal);
            if (!BoostFlyout.IsOpen) FlyoutBase.ShowAttachedFlyout(VolumeSlider);
            return;
        }
        ApplyVolume(change.Volume);
    }

    private void SetSliderQuietly(double value)
    {
        _restoringVolume = true;
        VolumeSlider.Value = value;
        _restoringVolume = false;
    }

    private void ApplyVolume(double volume)
    {
        _player.SetVolume(volume);
        _yt?.SetVolume(Math.Min(VolumeRules.Normal, volume)); // YouTube has no boost
        _prefs.Volume = volume;
        UpdateVolumeIcon();
        ShowVolumeIndicator();
    }

    private void OnBoostAccept(object sender, RoutedEventArgs e)
    {
        _boostAccepted = true;
        Kino.Core.Diag.Add("ui", "volume boost accepted for this session");
        BoostFlyout.Hide();
        VolumeSlider.Value = Math.Clamp(Math.Round(_boostWanted / VolumeRules.Step) * VolumeRules.Step, VolumeRules.Normal + VolumeRules.Step, VolumeRules.Max);
    }

    private void OnBoostDecline(object sender, RoutedEventArgs e) => BoostFlyout.Hide();

    private void OnMuteToggle(object sender, RoutedEventArgs e) => SetMuted(!_muted);

    private void SetMuted(bool muted)
    {
        _muted = muted;
        UpdateVolumeIcon();
        _player.SetMuted(muted);
        _yt?.SetMuted(muted);
        ShowVolumeIndicator();
    }

    /// <summary>↑/↓ and the mouse wheel: 5% steps, stopping at 100% unless boost was accepted this session.</summary>
    private void NudgeVolume(double steps)
    {
        double next = VolumeRules.Nudge(VolumeSlider.Value, steps, _boostAccepted);
        if (next == VolumeSlider.Value) ShowVolumeIndicator(atStop: steps > 0 && next >= VolumeRules.Normal && !_boostAccepted);
        else VolumeSlider.Value = next;
    }

    private void OnVideoWheel(int delta)
    {
        if (_page != Page.Video || _dialog != DialogKind.None) return;
        int steps = VolumeRules.WheelSteps(ref _wheelRemainder, delta);
        if (steps != 0) NudgeVolume(steps);
    }

    /// <summary>The mute button's icon and name, the percentage beside the slider, and the boost colour.</summary>
    private void UpdateVolumeIcon()
    {
        double v = VolumeSlider.Value;
        bool boost = VolumeRules.IsBoost(v);
        string icon = VolumeRules.Icon(v, _muted);
        IconPath.SetIcon(VolumeIcon, icon == "VolumeBoost" ? "VolumeHigh" : icon);
        if (boost && !_muted) VolumeIcon.Foreground = BoostBrush;
        else VolumeIcon.ClearValue(IconElement.ForegroundProperty);
        string label = _muted ? "Unmute" : "Mute";
        AutomationProperties.SetName(MuteToggle, label);
        ToolTipService.SetToolTip(MuteToggle, $"{label} (M)");
        VolumeText.Text = $"{Math.Round(v):0}%";
        if (boost)
        {
            VolumeText.Foreground = BoostBrush;
            VolumeSlider.Foreground = BoostBrush;
        }
        else
        {
            VolumeText.ClearValue(TextBlock.ForegroundProperty);
            VolumeSlider.ClearValue(Control.ForegroundProperty);
        }
        ToolTipService.SetToolTip(VolumeText, boost ? "Boost: above 100% can distort the sound" : null);
        AutomationProperties.SetItemStatus(VolumeSlider, boost ? "Boost" : "");
    }

    /// <summary>The tick at 100% and the boost zone's line under the track (100–200%), in the caution colour.</summary>
    private void DrawBoostMarks()
    {
        BoostMarks.Children.Clear();
        double w = VolumeBox.ActualWidth;
        if (w <= SeekBar.ThumbWidth) return;
        double x100 = SeekBar.XAt(VolumeRules.Normal, w, VolumeRules.Max), end = SeekBar.XAt(VolumeRules.Max, w, VolumeRules.Max);
        var tick = new Rectangle { Width = 2, Height = 6, Fill = BoostBrush, RadiusX = 1, RadiusY = 1 };
        Canvas.SetLeft(tick, x100 - 1);
        Canvas.SetTop(tick, 0);
        var zone = new Rectangle { Width = Math.Max(0, end - x100), Height = 2, Fill = BoostBrush, Opacity = 0.75, RadiusX = 1, RadiusY = 1 };
        Canvas.SetLeft(zone, x100);
        Canvas.SetTop(zone, 21);
        BoostMarks.Children.Add(tick);
        BoostMarks.Children.Add(zone);
    }

    // ---- The indicator over the video --------------------------------------------------------------

    /// <summary>"Volume 85%", "Volume 150% (boost)" or "Muted", top left over the video for 1.5 s.</summary>
    private void ShowVolumeIndicator(bool atStop = false)
    {
        if (!_volumeReady || !OverlaysAllowed || _page != Page.Video) return;
        string text = VolumeRules.Indicator(VolumeSlider.Value, _muted);
        VolumePopupText.Text = atStop ? $"{text} · drag the slider past 100% for boost" : text;
        VolumePopup.IsOpen = true;
        LayoutVolumePopup();
        if (_volumePopupTimer is null)
        {
            _volumePopupTimer = _ui.CreateTimer();
            _volumePopupTimer.Interval = TimeSpan.FromMilliseconds(1500);
            _volumePopupTimer.IsRepeating = false;
            _volumePopupTimer.Tick += (_, _) => VolumePopup.IsOpen = false;
        }
        _volumePopupTimer.Stop();
        _volumePopupTimer.Start();
    }

    /// <summary>Set once the window is up, so the start-up volume doesn't flash the indicator.</summary>
    private bool _volumeReady;

    /// <summary>Top left of the video, clear of the fullscreen bar, below the sync overlay when it shows.</summary>
    private void LayoutVolumePopup()
    {
        if (!VolumePopup.IsOpen || VideoArea.XamlRoot is null) return;
        var origin = VideoArea.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(0, 0));
        var (top, _) = BarInsets();
        double below = 0;
        if (OverlayPopup.IsOpen && OverlayPopup.Child is FrameworkElement overlay)
        {
            overlay.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            below = Math.Max(overlay.ActualHeight, overlay.DesiredSize.Height) + 8;
        }
        VolumePopup.HorizontalOffset = origin.X + 16;
        VolumePopup.VerticalOffset = origin.Y + 16 + top + below;
    }
}
