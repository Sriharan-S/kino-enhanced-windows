using Kino.Core;
using Kino.Core.Media;
using Kino.Player;
using Microsoft.UI.Xaml;

namespace Kino;

/// <summary>
/// HDR (owner request 2026-12-13). libmpv renders with vo=gpu-next on Direct3D 11; its <c>target-colorspace-hint</c>
/// (<c>auto</c>, 0.42's default) sets the swap chain to HDR10 when the window's display is in Windows' HDR mode, so HDR
/// video passes through. The Picture panel names the video's format (HDR10, HLG, Dolby Vision or SDR, from libmpv's
/// video-params and the track's Dolby Vision profile) and, only when an HDR video is on a display with HDR on
/// (<see cref="DisplayHdr"/>, DXGI), shows an HDR switch: off sets the hint to <c>no</c>, so the picture is tone-mapped
/// to SDR. The choice is kept for every video. The display is checked again when the window moves to another monitor,
/// and every 5 s while an HDR video is loaded (Windows' HDR switched on or off). What libmpv reports is logged.
/// </summary>
public sealed partial class MainWindow
{
    private bool _displayHdr;
    private IntPtr _hdrMonitor;
    private DynamicRange _dynamicRange = DynamicRange.Unknown;
    private int _hdrTicks;
    private bool _fillingHdr;

    private void InitHdr()
    {
        _player.SetHdr(_prefs.Hdr);
        _player.VideoParamsChanged += () => _ui.TryEnqueue(OnVideoParamsChanged);
        AppWindow.Changed += (_, a) => { if (a.DidPositionChange || a.DidSizeChange || a.DidPresenterChange) CheckDisplayHdr(force: false); };
        CheckDisplayHdr(force: true);
    }

    /// <summary>The window's display: read again when it is another monitor (or <paramref name="force"/>).</summary>
    private void CheckDisplayHdr(bool force)
    {
        if (_closing) return;
        IntPtr monitor = DisplayHdr.MonitorOf(_hwnd);
        if (!force && monitor == _hdrMonitor) return;
        _hdrMonitor = monitor;
        bool hdr = DisplayHdr.IsOn(_hwnd);
        if (hdr == _displayHdr && !force) return;
        if (hdr != _displayHdr) Diag.Add("hdr", $"display HDR {(hdr ? "on" : "off")}");
        _displayHdr = hdr;
        if (PictureFlyout.IsOpen) UpdateHdrControls();
    }

    /// <summary>From the 200 ms chrome tick: every 5 s while an HDR video is loaded, the display again.</summary>
    private void HdrTick()
    {
        if (!Hdr.IsHdr(_dynamicRange) || ++_hdrTicks < 25) return;
        _hdrTicks = 0;
        CheckDisplayHdr(force: true);
    }

    private void OnVideoParamsChanged()
    {
        if (_closing) return;
        var range = _player.DynamicRange;
        if (range == _dynamicRange) return;
        _dynamicRange = range;
        if (Hdr.IsHdr(range))
        {
            CheckDisplayHdr(force: true);
            LogColourLater();
        }
        if (PictureFlyout.IsOpen) UpdateHdrControls();
    }

    /// <summary>What libmpv reports a moment after a change (the output's parameters follow the first frames).</summary>
    private void LogColourLater()
    {
        var timer = _ui.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(2);
        timer.IsRepeating = false;
        timer.Tick += (_, _) =>
        {
            if (_closing) return;
            string head = $"{Hdr.Name(_dynamicRange)} video, display HDR {(_displayHdr ? "on" : "off")}, HDR {(_prefs.Hdr ? "on" : "off")}";
            _ = Task.Run(() => Diag.Add("hdr", $"{head}: {_player.ColourReport()}")); // calls into libmpv: never on the UI thread
        };
        timer.Start();
    }

    /// <summary>The Picture panel's format line, the HDR switch (HDR video on an HDR display only) and why.</summary>
    private void UpdateHdrControls()
    {
        _fillingHdr = true;
        var range = _ytActive ? DynamicRange.Unknown : _dynamicRange;
        string? name = Hdr.Name(range);
        DynamicRangeText.Text = name is null ? "" : $"Format: {name}";
        DynamicRangeText.Visibility = name is null ? Visibility.Collapsed : Visibility.Visible;
        bool show = Hdr.ShowSwitch(range, _displayHdr);
        HdrSwitch.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        HdrSwitch.IsOn = _prefs.Hdr;
        string hint = Hdr.Explain(range, _displayHdr, _prefs.Hdr);
        HdrHint.Text = hint;
        HdrHint.Visibility = hint.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _fillingHdr = false;
    }

    private void OnHdrToggled(object sender, RoutedEventArgs e)
    {
        if (_fillingHdr || _player is null || _prefsFile.Length == 0) return;
        _prefs.Hdr = HdrSwitch.IsOn;
        _prefs.Save(_prefsFile);
        _player.SetHdr(_prefs.Hdr);
        UpdateHdrControls();
        LogColourLater();
    }
}
