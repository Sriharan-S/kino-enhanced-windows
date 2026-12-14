using System.Runtime.InteropServices;
using Kino.Core.Media;
using Kino.Core.Protocol;
using Microsoft.UI;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.System;

namespace Kino;

/// <summary>
/// The player chrome (spec §15.4, C-23.7.5): top bar (title, viewers, screen, ping, theatre; screen settings), bottom bar
/// (seek bar with chapters; playback, panels, picture and sound, fullscreen), fullscreen bars that fade after 3 s without
/// input while playing and take the cursor with them, clicks on the video, and keyboard shortcuts (C-12.7).
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>A click on the video toggles play after this delay, unless it turns out to be a double-click.</summary>
    private const int ClickDelayMs = 300;

    private DispatcherQueueTimer? _chromeTimer;
    private DispatcherQueueTimer? _clickTimer;
    private bool _controlsShown = true;
    private POINT _lastCursor;

    /// <summary>The fullscreen bars' and pointer's rules (owner request 2026-12-13): hot zones at the edges, not any move.</summary>
    private readonly Kino.Core.Ui.FullscreenBars _bars = new();

    /// <summary>The bars' heights when last shown: the hot zones while they're hidden.</summary>
    private double _topBarHeight = 52, _bottomBarHeight = 96;
    private Storyboard? _fade;
    private int _openFlyouts;
    private bool? _shownPlaying;
    private long _lastSeekKeyAt;
    private bool _muted;
    private IReadOnlyList<(double Time, string? Title)> _chapters = [];
    private readonly bool _animations = Anim.Enabled;

    /// <summary>The display stays on while something plays, here or in the screen (C-12.11).</summary>
    private readonly KeepAwake _awake = new(DisplayAwake.Set);

    private void InitChrome()
    {
        // From the video window's procedure: handled after it returns (nothing heavy runs inside a window procedure).
        _videoHost.Clicked += () => _ui.TryEnqueue(OnVideoClicked);
        _videoHost.DoubleClicked += () => _ui.TryEnqueue(OnVideoDoubleClicked);

        _chromeTimer = _ui.CreateTimer();
        _chromeTimer.Interval = TimeSpan.FromMilliseconds(200);
        _chromeTimer.Tick += OnChromeTick;
        _chromeTimer.Start();

        foreach (var (f, name) in new (FlyoutBase, string)[]
                 {
                     (PictureFlyout, "Picture"), (SubtitlesFlyout, "Subtitles"), (AudioFlyout, "Audio"), (BoostFlyout, "Boost"),
                     (EmojiFlyout, "emoji picker"), (ChaptersFlyout, "Chapters"), (GifFlyout, "GIF picker"),
                 })
        {
            // Opened and closed go to the log (0.6.2: the owner's crash came with the GIF picker open).
            f.Opened += (_, _) => { _openFlyouts++; Kino.Core.Log.Info("ui", $"flyout opens: {name}"); Activity(); };
            f.Closed += (_, _) => { _openFlyouts = Math.Max(0, _openFlyouts - 1); Kino.Core.Log.Info("ui", $"flyout closes: {name}"); Activity(); };
        }
        // Only a real change of the bars' height moves the overlays (LayoutOverlays changes nothing when nothing moved).
        TopBar.SizeChanged += (_, e) => { if (_fullscreen && e.PreviousSize.Height != e.NewSize.Height) LayoutOverlays(); };
        TransportBar.SizeChanged += (_, e) => { if (_fullscreen && e.PreviousSize.Height != e.NewSize.Height) LayoutOverlays(); };
        SeekSlider.SizeChanged += (_, _) => DrawChapters();
        TimeTextConverter.Label = ChapterAt;
        // The slider handles the pointer itself, so listen to handled events too.
        SeekSlider.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(OnSeekPointer), true);
        SeekSlider.AddHandler(UIElement.PointerExitedEvent, new PointerEventHandler((_, _) => { _seekHover = null; UpdateSeekPreview(); }), true);
        SeekSlider.GotFocus += (_, _) => UpdateSeekPreview();
        SeekSlider.LostFocus += (_, _) => UpdateSeekPreview();

        // Shortcuts are handled on the way down (preview), before a focused control can take the key. The bars are
        // registered too: in fullscreen they live in popups, outside Root's tree.
        var keys = new KeyEventHandler(OnShortcutKey);
        foreach (var el in new UIElement[] { Root, TopBar, TransportBar }) el.AddHandler(UIElement.PreviewKeyDownEvent, keys, false);

        UpdatePlayPause();
        UpdateSessionChrome();
    }

    // ---- Top bar ----------------------------------------------------------------------------------------

    /// <summary>Connecting, reconnecting or disconnected; empty hides it.</summary>
    private void SetStatus(string text)
    {
        SessionText.Text = text;
        SessionText.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>What's playing, in the top bar and as the window's title (taskbar, Alt+Tab): "&lt;item&gt; – Kino", or "Kino".</summary>
    private void UpdateTitle()
    {
        string? name = _session is { } s ? s.CurrentItem?.Name : _loadedFileName;
        TitleText.Text = string.IsNullOrWhiteSpace(name) ? "Kino" : name;
        ToolTipService.SetToolTip(TitleText, string.IsNullOrWhiteSpace(name) ? null : name);
        string title = Kino.Core.Ui.WindowTitle.For(name, _opt.Profile);
        if (Title != title) Title = title;
        UpdateMediaControls();
        UpdateMakeScreenButton();
    }

    /// <summary>The room pill ("Movie night · Aurora · 42 ms"), the title, and which buttons apply.</summary>
    private void UpdateSessionChrome()
    {
        UpdateTitle();
        bool inScreen = _session is not null;
        SessionInfo.Visibility = inScreen ? Visibility.Visible : Visibility.Collapsed;
        LeaveButton.Visibility = inScreen ? Visibility.Visible : Visibility.Collapsed;
        // In a screen the only way back to the lobby is Leave (owner request 2026-12-12); playing alone, Lobby goes home.
        LobbyButton.Visibility = inScreen ? Visibility.Collapsed : Visibility.Visible;
        ChatButton.IsEnabled = PlaylistButton.IsEnabled = inScreen;
        UpdateRail();
        if (_session is not { } s)
        {
            ScreenSettingsButton.Visibility = Visibility.Collapsed;
            BackButton.IsEnabled = ForwardButton.IsEnabled = true;
            return;
        }
        ScreenNameText.Text = s.Screen?.Name ?? "";
        string role = s.IsHost ? "the host"
            : s.Self?.ActingHost == true ? "acting host"
            : s.Self?.CoHost is not null ? "a co-host"
            : "a viewer";
        // The code only for screen.invite holders (C-6.11).
        ToolTipService.SetToolTip(SessionInfo, Kino.Core.Ui.RoomPill.ToolTip(role, s.CanInvite ? s.Code : null));
        TheatreText.Text = _sessionTheatre?.Name ?? "";
        UpdatePing();

        // Anything on the settings page you may change: its settings, or a new invite code.
        ScreenSettingsButton.Visibility = s.Can(Permissions.ScreenSettings) || s.Can(Permissions.ScreenInvite)
            ? Visibility.Visible : Visibility.Collapsed;
        BackButton.IsEnabled = ForwardButton.IsEnabled = s.Can(Permissions.PlaybackSeek);
    }

    /// <summary>The pill's ping; "Reconnecting…" in its place while the connection is down (C-19.3), fullscreen too.</summary>
    private void UpdatePing()
    {
        if (_session is not { } s) return;
        double rtt = s.Clock.RttMs;
        PingText.Text = Kino.Core.Ui.RoomPill.Ping(rtt);
        PingText.Visibility = s.IsReconnecting ? Visibility.Collapsed : Visibility.Visible;
        ReconnectingText.Visibility = s.IsReconnecting ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(ScreenNameText,
            Kino.Core.Ui.RoomPill.AccessibleName(s.Screen?.Name ?? "", _sessionTheatre?.Name ?? "", rtt, s.IsReconnecting));
    }

    // The bottom bar's panel tabs open a tab; the open tab stays open (only the panel's close button folds it, as on the web).
    private void OnViewersCountClick(object sender, RoutedEventArgs e) => OpenSideTab(ViewersTab, toggle: false);

    private void OnChatButtonClick(object sender, RoutedEventArgs e) => OpenSideTab(ChatTab, toggle: false);

    private void OnPlaylistButtonClick(object sender, RoutedEventArgs e) => OpenSideTab(PlaylistTab, toggle: false);

    /// <summary>Opens the side panel on a tab; the same button again closes it.</summary>
    private void OpenSideTab(SelectorBarItem tab, bool toggle = true)
    {
        if (SidePanelOpen && toggle && SideTabs.SelectedItem == tab)
        {
            OpenSidePanel(false);
            return;
        }
        OpenSidePanel(true, tab: tab); // first: the chat box takes the focus on the tab change
        if (SideTabs.SelectedItem != tab) SideTabs.SelectedItem = tab; // the tab change does the rest
        else if (tab == ChatTab) ClearUnread();
        if (tab == ViewersTab) RenderViewers();
    }

    /// <summary>The side panel's close button: folds the panel; the bottom bar's tabs open it again.</summary>
    private void OnSideCloseClick(object sender, RoutedEventArgs e) => OpenSidePanel(false);

    // ---- The side panel opening and closing (owner request 2026-12-12) ------------------------------------
    //
    // The video adjusts smoothly instead of jumping: the panel's column grows (or shrinks) over 200 ms on Fluent's
    // decelerate (accelerate) curve, one width per frame from CompositionTarget.Rendering. Each width lays the stage out
    // once, and VideoArea.SizeChanged moves the native video window once (LayoutOverlays: one SetWindowPos per frame, without
    // copying old pixels, SWP_NOCOPYBITS). libmpv follows its host window and redraws at the new size; letterboxing is
    // black on black, so the few frames it may lag show no seam. The panel itself keeps its full width and slides with the
    // video's edge (clipped by the window), so its lists aren't laid out again on each frame; picture settings that depend
    // on the window shape are applied once at the end. 12 small layouts and 12 window moves at 60 Hz, then nothing. With
    // Windows' animation effects off, the panel opens and closes at once.

    private const int PanelMs = Kino.Core.Ui.Motion.NormalMs;
    private double _panelFrom, _panelTo;
    private long _panelStart;
    private bool _panelAnimating;

    /// <summary>Open, or opening (the state the tabs show, not the width this frame).</summary>
    private bool SidePanelOpen => (_panelAnimating ? _panelTo : SideColumn.Width.Value) > 0;

    /// <param name="tab">The tab it opens on, for the log (the tab changes just after).</param>
    private void OpenSidePanel(bool open, bool animate = true, SelectorBarItem? tab = null)
    {
        double to = open ? SidePanelWidth : 0, from = SideColumn.Width.Value;
        if (open != SidePanelOpen) Kino.Core.Log.Info("ui", open ? $"side panel opens: {(tab ?? SideTabs.SelectedItem)?.Text}" : "side panel closes");
        // Closing: what belongs to the panel goes before the slide starts (0.6.2): the GIF and emoji pickers, its menus and
        // tooltips, and its GIFs stop playing, so nothing of it is left open or animating in a column that collapses.
        if (!open && SidePanelOpen) HidePanelPopups();
        if (_panelAnimating && _panelTo == to && animate) return; // already on its way there
        var duration = Kino.Core.Ui.Motion.Duration(PanelMs, _animations && animate && !_closing && VideoArea.XamlRoot is not null);
        if (open) SidePanel.Visibility = Visibility.Visible;
        if (from == to || duration == TimeSpan.Zero)
        {
            StopPanelAnimation();
            SideColumn.Width = new GridLength(to);
            if (!open) SidePanel.Visibility = Visibility.Collapsed; // out of the tab order while folded
            UpdateRail();
            UpdateChatGifs();
            return;
        }
        _panelFrom = from; // from wherever it is now, also mid-way through the other direction
        _panelTo = to;
        _panelStart = System.Diagnostics.Stopwatch.GetTimestamp();
        if (!_panelAnimating)
        {
            _panelAnimating = true;
            CompositionTarget.Rendering += OnPanelFrame;
        }
        UpdateRail();
        UpdateChatGifs();
    }

    private void OnPanelFrame(object? sender, object e)
    {
        // A per-frame handler that throws takes Kino down: anything unexpected ends the slide where it was going (0.6.1).
        try
        {
            if (!_panelAnimating) return; // a frame already queued when the slide stopped
            var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(_panelStart);
            var duration = TimeSpan.FromMilliseconds(PanelMs);
            double width = Kino.Core.Ui.Motion.PanelWidth(_panelFrom, _panelTo, elapsed, duration);
            if (SideColumn.Width.Value != width) SideColumn.Width = new GridLength(width);
            if (elapsed < duration && !_closing) return;
            FinishPanelSlide();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Kino.Core.Log.Exception("ui", ex, "the side panel's slide failed; ending it");
            try { FinishPanelSlide(); }
            catch (Exception again) when (again is not OutOfMemoryException) { Kino.Core.Log.Exception("ui", again, "ending the slide failed too"); }
        }
    }

    /// <summary>The slide's end: the final width, the folded panel out of the tab order, the video window placed for good.</summary>
    private void FinishPanelSlide()
    {
        StopPanelAnimation();
        SideColumn.Width = new GridLength(Math.Max(0, _panelTo));
        if (_panelTo == 0) SidePanel.Visibility = Visibility.Collapsed; // out of the tab order while folded
        LayoutOverlays(); // once more without "live"
        // The picture settings for the final shape, once (0.6.2): after the layout of the last width, so the video area's
        // SizeChanged (which also applies them) and this don't both send them. Asynchronous in libmpv since 0.6.1.
        if (_viewKey is not null)
            _ui.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (!_closing && _viewKey is not null && !_panelAnimating) ApplyView(onlyIfChanged: true);
            });
    }

    private void StopPanelAnimation()
    {
        if (!_panelAnimating) return;
        _panelAnimating = false;
        CompositionTarget.Rendering -= OnPanelFrame;
    }

    private SolidColorBrush? _tabOnFill, _tabOnText;

    /// <summary>
    /// The panel tabs in the bottom bar (left of audio, subtitles, picture and fullscreen, a divider between): shown in a
    /// screen, fullscreen too (the panel then opens beside the video). The open tab's button gets Fluent's selected look
    /// (a subtle fill and the accent); Viewers shows the connected count, Playlist the item count, Chat the unread.
    /// </summary>
    private void UpdateRail()
    {
        PanelTabs.Visibility = _session is not null ? Visibility.Visible : Visibility.Collapsed;
        bool open = SidePanelOpen;
        var selected = open ? SideTabs.SelectedItem : null;
        foreach (var (button, tab, label) in new[] { (ViewersTabButton, ViewersTab, "Viewers"), (PlaylistButton, PlaylistTab, "Playlist"), (ChatButton, ChatTab, "Chat") })
        {
            bool on = tab == selected;
            // The bar is always dark (RequestedTheme), so fixed dark-theme colours, not the app theme's brushes.
            if (on)
            {
                button.Background = _tabOnFill ??= new SolidColorBrush(Windows.UI.Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF));
                button.Foreground = _tabOnText ??= new SolidColorBrush((Windows.UI.Color)Application.Current.Resources["SystemAccentColorLight2"]);
            }
            else
            {
                button.ClearValue(Control.BackgroundProperty); // PlayerButton's: transparent, the bar's text colour
                button.ClearValue(Control.ForegroundProperty);
            }
            // Only when it changes, so a tooltip that may be showing (the pointer on this button) isn't replaced for nothing.
            string tip = on ? label : $"{label}: open in the side panel";
            if (ToolTipService.GetToolTip(button) as string != tip) ToolTipService.SetToolTip(button, tip);
        }
        if (_session is { } s)
        {
            int here = s.Viewers.Count(v => v.Connected != false);
            ViewersBadge.Value = here;
            ViewersBadge.Visibility = here > 0 ? Visibility.Visible : Visibility.Collapsed;
            AutomationProperties.SetName(ViewersTabButton, $"Viewers, {here} here"); // the count the room pill no longer shows
            int items = s.Playlist.Count;
            PlaylistBadge.Value = items;
            PlaylistBadge.Visibility = items > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void ClearUnread()
    {
        _unread = 0;
        UpdateChatBadge();
        if (_chatItems.Count > 0) ChatList.ScrollIntoView(_chatItems[^1]);
        ChatInput.Focus(FocusState.Programmatic);
    }

    private void UpdateChatBadge()
    {
        ChatTab.Text = _unread > 0 ? $"Chat ({_unread})" : "Chat";
        ChatBadge.Value = _unread;
        ChatBadge.Visibility = _unread > 0 ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(ChatButton, _unread > 0 ? $"Chat, {_unread} unread" : "Chat");
    }

    // ---- Bottom bar -------------------------------------------------------------------------------------

    private bool IsPlaying => _session is { } s ? s.Engine.Anchor?.IsPlaying == true : !_paused && _loadedFileName is not null;

    /// <summary>Play or pause icon, from the screen's state in a screen (the local player may lag it).</summary>
    private void UpdatePlayPause()
    {
        bool playing = IsPlaying;
        UpdateMediaControls();
        if (_shownPlaying == playing) return;
        _shownPlaying = playing;
        IconPath.SetIcon(PlayPauseIcon, playing ? "Pause" : "Play");
        string label = playing ? "Pause" : "Play";
        AutomationProperties.SetName(PlayPauseButton, label);
        ToolTipService.SetToolTip(PlayPauseButton, $"{label} (Space or K)");
    }

    private void OnBack10Click(object sender, RoutedEventArgs e) => SeekBy(-10);

    private void OnForward10Click(object sender, RoutedEventArgs e) => SeekBy(10);

    // ---- Audio (owner request 2026-12-13: the sound options moved here from "Picture and sound") -------------

    private bool _fillingAudio;
    private IReadOnlyList<MediaTrack> _audioListed = [];
    private int _audioCurrent = -1;

    /// <summary>
    /// The Audio flyout: the file's audio tracks (a natively played YouTube video's audio languages, 0.7.0; in YouTube's own
    /// player, its own controls: its gear sets the quality, which other apps can't), tracks for everyone (MainWindow.Tracks.cs),
    /// the personal sync offset (a sound matter: +200 ms for Bluetooth headphones), and what boost means.
    /// </summary>
    private void OnAudioFlyoutOpening(object sender, object e)
    {
        FitFlyout(AudioScroll, AudioButton);
        _fillingAudio = true;
        bool youTube = _ytActive && _yt is not null;
        AudioTrackSection.Visibility = youTube ? Visibility.Collapsed : Visibility.Visible;
        YouTubeControlsSwitch.Visibility = youTube ? Visibility.Visible : Visibility.Collapsed;
        string? hint = null;
        if (youTube)
        {
            YouTubeControlsSwitch.IsOn = _yt!.NativeControls;
            hint = "YouTube picks the sound track itself. Its own controls set the quality and captions.";
        }
        else
        {
            RefreshAudioTracks();
            if (_audioListed.Count == 0) hint = "No audio track.";
        }
        BuildEveryonePart(AudioEveryone, Kino.Core.Media.TrackKind.Audio);
        if (hint is not null || _switchingTo is null || !_switchingTo.StartsWith("audio ", StringComparison.Ordinal))
        {
            AudioTracksHint.Text = hint ?? "";
            AudioTracksHint.Visibility = hint is null ? Visibility.Collapsed : Visibility.Visible;
        }

        _syncingViewControls = true;
        SyncOffsetBox.Value = CurrentView.SyncOffsetMs;
        SyncOffsetBox.IsEnabled = _session is not null;
        SyncOffsetHint.Text = _session is null
            ? "In a screen, this plays you a little later (+) or earlier (−) than the others, e.g. +200 for Bluetooth headphones."
            : "Plays you a little later (+) or earlier (−) than the others, e.g. +200 for Bluetooth headphones.";
        _syncingViewControls = false;

        BoostExplainText.Text = _boostAccepted
            ? "Boost is on for this session: the volume goes up to 200%. Above 100% can distort the sound and, with headphones, harm your hearing; keep your system volume low."
            : "The volume goes past 100% up to 200% for quiet videos. Kino asks first, once each time it starts: above 100% can distort the sound and, with headphones, harm your hearing.";
        _fillingAudio = false;
    }

    /// <summary>
    /// The audio tracks as radio buttons ticked from what libmpv plays (<see cref="TrackChoices"/>, 0.6.2): the tick follows
    /// what plays (also while the panel is open), the buttons are built again only when the tracks changed, and only a
    /// click acts.
    /// </summary>
    private void RefreshAudioTracks()
    {
        var tracks = _player.AllTracks.Where(t => t.Type == "audio").ToList();
        int current = TrackChoices.AudioIndex(tracks);
        _audioListed = tracks;
        _audioCurrent = current;
        // A lock for everyone (0.7.0) disables the tracks outside it, "Locked by {by}".
        var lockState = TrackPanelState(Kino.Core.Media.TrackKind.Audio);
        var withVideo = WithVideo("audio");
        string? Locked(int i) => lockState.Allowed is { } set && !set.Allows(tracks[i].External ? Kino.Core.Media.TrackPick.Other
            : Kino.Core.Media.TrackPick.Track(withVideo.FindIndex(t => t.Id == tracks[i].Id) + 1)) ? lockState.LockedTip : null;
        var labels = tracks.Select(AudioLabel).ToList();
        ShowRadioList(AudioTracks, "audio-track", labels,
            TrackChoices.Signature(tracks.Select((t, i) => $"{t.Id} {labels[i]} {Locked(i)}")),
            current, tracks.Count > 1, OnAudioTrackClick, ref _audioShown, ref _audioShownTick, Locked);
    }

    private string? _audioShown;
    private int _audioShownTick = -1;

    /// <summary>
    /// A list of radio buttons with the one at <paramref name="current"/> ticked: built again only when its options
    /// (<paramref name="options"/>) changed, else only the tick moves; only a click on one calls <paramref name="click"/>.
    /// </summary>
    private static void ShowRadioList(StackPanel list, string group, IReadOnlyList<string> labels, string options, int current, bool enabled,
        RoutedEventHandler click, ref string? shown, ref int shownTick, Func<int, string?>? locked = null)
    {
        if (list.Children.Count != labels.Count) shown = null;
        switch (TrackChoices.Update(shown, shownTick, options, current))
        {
            case ListUpdate.Rebuild:
                list.Children.Clear();
                for (int i = 0; i < labels.Count; i++)
                {
                    string? lockedBy = locked?.Invoke(i);
                    var b = new RadioButton { Content = labels[i], GroupName = group, IsChecked = i == current, Tag = i, IsEnabled = enabled && lockedBy is null };
                    if (lockedBy is not null) ToolTipService.SetToolTip(b, lockedBy); // tracks for everyone: outside the lock
                    b.Click += click;
                    list.Children.Add(b);
                }
                break;
            case ListUpdate.Tick:
                foreach (var b in list.Children.OfType<RadioButton>()) b.IsChecked = b.Tag is int i && i == current;
                break;
        }
        shown = options;
        shownTick = current;
    }

    private void OnAudioTrackClick(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: int i }) return;
        if (_fillingAudio || !TrackChoices.ShouldApply(i, _audioCurrent, _audioListed.Count))
        {
            // Already playing (or not one of the options): nothing to do, and the tick stays on what plays.
            _audioShownTick = int.MinValue;
            RefreshAudioTracks();
            return;
        }
        var track = _audioListed[i];
        Kino.Core.Log.Info("use", $"audio choice: {TrackChoices.LogName(track)}");
        _audioCurrent = _audioShownTick = i; // the button the click ticked
        int known = WithVideo("audio").FindIndex(t => t.Id == track.Id);
        RecordOwnTrackPick(Kino.Core.Media.TrackKind.Audio, known >= 0 ? Kino.Core.Media.TrackPick.Track(known + 1) : Kino.Core.Media.TrackPick.Other);
        SelectAudioTrack(track.Id);
    }

    private void OnYouTubeControlsToggled(object sender, RoutedEventArgs e)
    {
        if (_fillingAudio || _yt is not { } yt) return;
        yt.SetNativeControls(YouTubeControlsSwitch.IsOn);
        YouTubeView.IsHitTestVisible = YouTubeControlsSwitch.IsOn;
    }

    // ---- Seek bar preview (C-12.4) ---------------------------------------------------------------------

    private double? _seekHover; // the time under the pointer

    private void OnSeekPointer(object sender, PointerRoutedEventArgs e)
    {
        _seekHover = SeekBar.TimeAt(e.GetCurrentPoint(SeekSlider).Position.X, SeekSlider.ActualWidth, _duration);
        UpdateSeekPreview();
    }

    /// <summary>Above the seek bar: the drag's time, else the time under the pointer, else (with keyboard focus) the position.</summary>
    private void UpdateSeekPreview()
    {
        bool focused = ReferenceEquals(FocusManager.GetFocusedElement(Root.XamlRoot), SeekSlider);
        double? t = _seekDragging ? SeekSlider.Value : _seekHover ?? (focused ? SeekSlider.Value : null);
        if (t is not double seconds || !(_duration > 0) || SeekSlider.XamlRoot is null || (_fullscreen && !_controlsShown))
        {
            SeekPreviewPopup.IsOpen = false;
            return;
        }
        SeekPreviewText.Text = TimeTextConverter.Label?.Invoke(seconds) is { } chapter
            ? $"{TimeText.Format(seconds)} · {chapter}"
            : TimeText.Format(seconds);
        SeekPreviewBox.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = SeekPreviewBox.DesiredSize;
        Point origin = SeekSlider.TransformToVisual(null).TransformPoint(new Point(0, 0));
        double x = origin.X + SeekBar.XAt(seconds, SeekSlider.ActualWidth, _duration) - size.Width / 2;
        SeekPreviewPopup.HorizontalOffset = Math.Max(0, x);
        SeekPreviewPopup.VerticalOffset = origin.Y - size.Height - 2;
        SeekPreviewPopup.IsOpen = true;
    }

    // ---- Chapters on the seek bar -----------------------------------------------------------------------

    private string? _chaptersFor;

    /// <summary>The file loaded, or libmpv reported its chapters (observed; either may come first): the ticks and the drop-up.</summary>
    private void LoadChapters()
    {
        var chapters = _ytActive ? [] : _player.Chapters();
        if (_chaptersFor == _loadedPath && chapters.SequenceEqual(_chapters)) return; // already shown for this file
        _chaptersFor = _loadedPath;
        _chapters = chapters;
        DrawChapters();
        OnChaptersLoaded();
    }

    private SolidColorBrush? _tickBrush;

    private void DrawChapters()
    {
        ChapterTicks.Children.Clear();
        double width = SeekSlider.ActualWidth, max = SeekSlider.Maximum;
        if (width <= 0 || max <= 1 || _chapters.Count == 0) return;
        const double thumb = 18; // the thumb's centre runs from thumb/2 to width - thumb/2
        _tickBrush ??= new SolidColorBrush(Windows.UI.Color.FromArgb(200, 255, 255, 255));
        foreach (var (time, _) in _chapters)
        {
            if (time <= 0.5 || time >= max) continue; // the first chapter starts at the start
            var tick = new Rectangle { Width = 2, Height = 10, Fill = _tickBrush };
            Canvas.SetLeft(tick, thumb / 2 + (width - thumb) * time / max - 1);
            ChapterTicks.Children.Add(tick);
        }
    }

    /// <summary>The chapter title at a time, for the seek bar's tooltip, or null.</summary>
    private string? ChapterAt(double seconds) =>
        _chapters.LastOrDefault(c => c.Time <= seconds + 0.001).Title is { Length: > 0 } title ? title : null;

    // ---- Clicks on the video ----------------------------------------------------------------------------

    /// <summary>
    /// A click on the video no longer plays or pauses (owner request 2026-12-12, C-12.14: the play button, Space, K and the
    /// media keys do). It leaves a text field, and in fullscreen with the bars hidden it only brings them back
    /// (<see cref="Kino.Core.Ui.VideoClicks.Single"/>). It still waits out the double-click time, so a double click
    /// (fullscreen) is never also taken as a click.
    /// </summary>
    private void OnVideoClicked()
    {
        var action = Kino.Core.Ui.VideoClicks.Single(_fullscreen, _controlsShown); // before Activity() shows the bars
        FocusPlayer(force: true);
        Activity();
        if (_clickTimer is null)
        {
            _clickTimer = _ui.CreateTimer();
            _clickTimer.Interval = TimeSpan.FromMilliseconds(ClickDelayMs);
            _clickTimer.IsRepeating = false;
            _clickTimer.Tick += (_, _) => OnSingleVideoClick();
        }
        _pendingClick = action;
        _clickTimer.Stop();
        _clickTimer.Start();
    }

    private Kino.Core.Ui.VideoClick _pendingClick;

    /// <summary>A single click, once it is clear it wasn't a double click: nothing, or the bars back in fullscreen.</summary>
    private void OnSingleVideoClick()
    {
        if (_pendingClick == Kino.Core.Ui.VideoClick.ShowBars) ShowControls();
    }

    private void OnVideoDoubleClicked()
    {
        _clickTimer?.Stop();
        SetFullscreen(!_fullscreen);
    }

    // YouTube: the web view doesn't take the mouse, so clicks land on the area under it.
    private void OnVideoAreaTapped(object sender, TappedRoutedEventArgs e) => OnVideoClicked();

    private void OnVideoAreaDoubleTapped(object sender, DoubleTappedRoutedEventArgs e) => OnVideoDoubleClicked();

    /// <summary>
    /// Gives keyboard focus to the play button when nothing useful has it, so shortcuts work: after leaving the lobby or
    /// a settings page, or (with <paramref name="force"/>) when a click on the video should leave a text field.
    /// </summary>
    private void FocusPlayer(bool force = false)
    {
        var focused = FocusManager.GetFocusedElement(Root.XamlRoot) as DependencyObject;
        bool keep = focused is not null && !(force && IsTextEntry(focused)) && IsInside(focused, TopBar, TransportBar, SidePanel);
        if (!keep) PlayPauseButton.Focus(FocusState.Programmatic);
    }

    private static bool IsInside(DependencyObject? element, params DependencyObject[] ancestors)
    {
        for (var e = element; e is not null; e = VisualTreeHelper.GetParent(e))
            if (ancestors.Contains(e)) return true;
        return false;
    }

    // ---- Minimum window size (WIN-12.P2) ------------------------------------------------------------------

    /// <summary>Below this (in DIPs) the transport bar and the side panel overlap (C-23.6.1 proposes 720 × 480).</summary>
    private const double MinWindowWidth = 720, MinWindowHeight = 480;
    private double _minSizeScale;

    /// <summary>
    /// Sets the smallest size the window can be dragged to. The presenter takes physical pixels, so it is set again
    /// when the window moves to a display with another scale, and when the window leaves fullscreen.
    /// </summary>
    private void ApplyMinimumSize(double scale, bool force = false)
    {
        if (!(scale > 0) || (scale == _minSizeScale && !force) || AppWindow.Presenter is not OverlappedPresenter p) return;
        _minSizeScale = scale;
        p.PreferredMinimumWidth = (int)Math.Ceiling(MinWindowWidth * scale);
        p.PreferredMinimumHeight = (int)Math.Ceiling(MinWindowHeight * scale);
    }

    // ---- Fullscreen -------------------------------------------------------------------------------------

    private void OnFullscreenClick(object sender, RoutedEventArgs e) => SetFullscreen(!_fullscreen);

    /// <summary>
    /// Fullscreen moves the bars into popups over the video (windowed popups draw above the video window), hides the
    /// side panel and the app buttons. Windowed, the bars are rows above and below the video and always visible. Since
    /// 0.6.2 (the owner's hitches and flashes on HDR) the two bar popups are opened once when fullscreen starts and stay
    /// open until it ends: showing and hiding the bars fades their content and turns their clicks on and off, so no window
    /// opens or closes over the video each time (each did, and Windows recomposed the video's swap chain).
    /// </summary>
    private void SetFullscreen(bool on)
    {
        if (on == _fullscreen) return;
        _fullscreen = on;
        Kino.Core.Log.Info("ui", on ? "fullscreen on" : "fullscreen off");
        AppWindow.SetPresenter(on ? AppWindowPresenterKind.FullScreen : AppWindowPresenterKind.Overlapped);
        StopBarFades();
        if (on)
        {
            _sideWidthBeforeFullscreen = new GridLength(SidePanelOpen ? SidePanelWidth : 0);
            OpenSidePanel(false, animate: false); // the whole window changes at once anyway
            if (_page != Page.Video) ShowPage(Page.Video);
            Root.Children.Remove(TopBar);
            Root.Children.Remove(TransportBar);
            TopBar.Background = TransportBar.Background = Scrim();
            AppButtons.Visibility = Visibility.Collapsed;
            TopBar.Visibility = TransportBar.Visibility = Visibility.Visible;
            TopBarPopup.Child = TopBar;
            BottomBarPopup.Child = TransportBar;
            _controlsShown = false;
            _bars.Enter(Environment.TickCount64);
            LayoutOverlays();
            TopBarPopup.IsOpen = BottomBarPopup.IsOpen = true; // once, for the whole of fullscreen
            ShowControls();
        }
        else
        {
            TopBarPopup.IsOpen = BottomBarPopup.IsOpen = false;
            TopBarPopup.Child = BottomBarPopup.Child = null;
            CloseGlowEdges();
            TopBar.Width = TransportBar.Width = double.NaN;
            TopBar.Opacity = TransportBar.Opacity = 1; // a fade may have left them hidden
            TopBar.IsHitTestVisible = TransportBar.IsHitTestVisible = true;
            TopBarPopup.IsHitTestVisible = BottomBarPopup.IsHitTestVisible = true;
            TopBar.Background = TransportBar.Background = (Brush)Root.Resources["PlayerBarBrush"];
            AppButtons.Visibility = Visibility.Visible;
            Root.Children.Add(TopBar);
            Root.Children.Add(TransportBar);
            if (!SidePanelOpen && _sideWidthBeforeFullscreen.Value > 0) OpenSidePanel(true, animate: false);
            UpdateRail();
            if (Root.XamlRoot is not null) ApplyMinimumSize(Root.XamlRoot.RasterizationScale, force: true);
            _controlsShown = true;
            _videoHost.CursorHidden = false;
        }
        IconPath.SetIcon(FullscreenIcon, on ? "ExitFullScreen" : "FullScreen");
        AutomationProperties.SetName(FullscreenButton, on ? "Exit fullscreen" : "Fullscreen");
        ToolTipService.SetToolTip(FullscreenButton, on ? "Exit fullscreen (F or Esc)" : "Fullscreen (F)");
        LayoutOverlays();
        FocusPlayer();
    }

    /// <summary>A flat dark scrim (Kino uses no gradients), so the bars read over any video: black at 60%.</summary>
    private static SolidColorBrush Scrim() => new(Windows.UI.Color.FromArgb(153, 0, 0, 0));

    /// <summary>Places the fullscreen bars over the top and bottom of the video (only what changed). From <see cref="LayoutOverlays"/>.</summary>
    private void LayoutBars(Point origin)
    {
        if (!_fullscreen) return;
        double width = VideoArea.ActualWidth;
        if (TopBar.Width != width) TopBar.Width = width;
        if (TransportBar.Width != width) TransportBar.Width = width;
        TransportBar.Measure(new Size(width, double.PositiveInfinity));
        Place(TopBarPopup, origin.X, origin.Y);
        Place(BottomBarPopup, origin.X, origin.Y + VideoArea.ActualHeight - TransportBar.DesiredSize.Height);
        if (TopBar.ActualHeight > 0) _topBarHeight = TopBar.ActualHeight;
        if (TransportBar.DesiredSize.Height > 0) _bottomBarHeight = TransportBar.DesiredSize.Height;
    }

    /// <summary>How much of the video's top and bottom the fullscreen bars cover now (overlays move clear of them).</summary>
    private (double Top, double Bottom) BarInsets() =>
        _fullscreen && _controlsShown ? (TopBar.ActualHeight, TransportBar.DesiredSize.Height) : (0, 0);

    /// <summary>A key, a click on the video, a flyout or dialog opening or closing: show the bars and restart the countdown.</summary>
    private void Activity()
    {
        if (!_fullscreen) return;
        _bars.Wake(Environment.TickCount64);
        _videoHost.CursorHidden = false;
        if (!_controlsShown) ShowControls();
    }

    private void ShowControls()
    {
        _videoHost.CursorHidden = false;
        if (_controlsShown || !_fullscreen) return;
        _controlsShown = true;
        TopBar.IsHitTestVisible = TransportBar.IsHitTestVisible = true;
        TopBarPopup.IsHitTestVisible = BottomBarPopup.IsHitTestVisible = true;
        LayoutOverlays();
        Fade(1, Kino.Core.Ui.Motion.FastMs, Kino.Core.Ui.Motion.Decelerate);
    }

    private void HideControls()
    {
        _controlsShown = false;
        SeekPreviewPopup.IsOpen = false;
        TopBar.IsHitTestVisible = TransportBar.IsHitTestVisible = false; // faded out: no clicks (their popups stay open)
        TopBarPopup.IsHitTestVisible = BottomBarPopup.IsHitTestVisible = false;
        LayoutOverlays();
        Fade(0, Kino.Core.Ui.Motion.NormalMs, Kino.Core.Ui.Motion.Accelerate);
    }

    private Storyboard? _fadeBottom;

    /// <summary>
    /// The fullscreen bars fade together (150 ms in, 200 ms out) from wherever they are; with animations off they show or go
    /// at once. Their popups stay open either way.
    /// </summary>
    private void Fade(double to, int ms, Kino.Core.Ui.CubicBezier curve)
    {
        StopBarFades(); // each keeps the opacity it had reached, so a fade that turns round doesn't jump
        Storyboard? top = null, bottom = null;
        bottom = Anim.Fade(TransportBar, to, ms, curve, () => EndBarFade(TransportBar, bottom, to));
        top = Anim.Fade(TopBar, to, ms, curve, () => EndBarFade(TopBar, top, to));
        _fade = top;
        _fadeBottom = bottom;
    }

    /// <summary>
    /// A fade reached its end: the value becomes the bar's own and the storyboard lets go. A fade that was replaced or
    /// stopped meanwhile (its end can arrive a frame late, e.g. after leaving fullscreen) changes nothing.
    /// </summary>
    private void EndBarFade(UIElement bar, Storyboard? story, double to)
    {
        if (story is not null && story != _fade && story != _fadeBottom) return;
        bar.Opacity = to;
        story?.Stop();
    }

    private void StopBarFades()
    {
        foreach (var (story, bar) in new[] { (_fade, (UIElement)TopBar), (_fadeBottom, TransportBar) })
        {
            if (story is null) continue;
            double now = bar.Opacity; // the animated value showing now
            story.Stop();
            bar.Opacity = now;
        }
        _fade = _fadeBottom = null;
    }

    /// <summary>
    /// Every 200 ms: keep libmpv's windows from taking the mouse; in fullscreen, watch the pointer. Moving it over the picture
    /// shows the pointer but not the bars; only the hot zones at the top and bottom edges (as tall as the bars) show both
    /// bars, and they fade 3 s after the pointer leaves them (<see cref="Kino.Core.Ui.FullscreenBars"/>).
    /// </summary>
    private void OnChromeTick(DispatcherQueueTimer sender, object args)
    {
        if (_closing) return;
        _videoHost.ReleaseChildInput();
        _awake.Update(IsPlaying); // only calls Windows when it changes
        HdrTick();
        if (_page == Page.Lobby && _session is null) MaybeOfferUpdate(); // waits for the home page with nothing playing
        if (!_fullscreen) return;
        bool known = GetCursorPos(out var pt); // fails on a locked or disconnected desktop: then nothing moved
        bool moved = known && (pt.X != _lastCursor.X || pt.Y != _lastCursor.Y);
        if (moved) _lastCursor = pt;
        bool holding = _openFlyouts > 0 || _page != Page.Video || _dialog != DialogKind.None;
        // Paused (by anyone, from anywhere): the bars come back and stay, as on the web (§15.4).
        var change = _bars.Tick(new Kino.Core.Ui.PointerSample(known, moved, known && PointerInHotZone(pt)), Environment.TickCount64, IsPlaying, holding);
        if (change == Kino.Core.Ui.BarsChange.Show) ShowControls();
        else if (change == Kino.Core.Ui.BarsChange.Hide) HideControls();
        _videoHost.CursorHidden = _bars.CursorHidden;
    }

    /// <summary>The pointer (in screen pixels) is in a hot zone: the top or bottom band of the video, as tall as that bar.</summary>
    private bool PointerInHotZone(POINT screen)
    {
        if (VideoArea.XamlRoot is null) return false;
        var client = new POINT();
        if (!ClientToScreen(_hwnd, ref client)) return false;
        double scale = VideoArea.XamlRoot.RasterizationScale;
        Point o = VideoArea.TransformToVisual(null).TransformPoint(new Point(0, 0));
        double x = (screen.X - client.X) / scale - o.X, y = (screen.Y - client.Y) / scale - o.Y;
        return Kino.Core.Ui.FullscreenBars.InHotZone(x, y, VideoArea.ActualWidth, VideoArea.ActualHeight, _topBarHeight, _bottomBarHeight);
    }

    // ---- Keyboard shortcuts (C-12.7) --------------------------------------------------------------------

    /// <summary>
    /// The shortcuts of <see cref="Shortcuts"/>, whatever has focus except text entry (handled on the way down, before
    /// the focused control sees the key). Each obeys the same permission as its button; held seeks step four times a second.
    /// </summary>
    private void OnShortcutKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Handled || ModifierDown()) return;
        var focused = FocusManager.GetFocusedElement(Root.XamlRoot) as DependencyObject;
        if (Shortcuts.Resolve(e.Key.ToString(), FocusKind(focused), e.KeyStatus.WasKeyDown, _fullscreen) is not { } shortcut)
        {
            if (!IsTextEntry(focused)) Activity(); // any key brings the fullscreen controls back
            return;
        }
        Activity();
        e.Handled = true;
        switch (shortcut.Action)
        {
            case ShortcutAction.TogglePlay: OnPlayPauseClick(this, new RoutedEventArgs()); break;
            case ShortcutAction.Seek: SeekKey(shortcut.Seconds, e.KeyStatus.WasKeyDown); break;
            case ShortcutAction.VolumeUp: NudgeVolume(1); break;
            case ShortcutAction.VolumeDown: NudgeVolume(-1); break;
            case ShortcutAction.ToggleMute: SetMuted(!_muted); break;
            case ShortcutAction.ToggleFullscreen: SetFullscreen(!_fullscreen); break;
            case ShortcutAction.ExitFullscreen: SetFullscreen(false); break;
            case ShortcutAction.Next when NextButton.IsEnabled: OnNextClick(this, new RoutedEventArgs()); break;
            case ShortcutAction.Previous when PreviousButton.IsEnabled: OnPreviousClick(this, new RoutedEventArgs()); break;
            case ShortcutAction.Restart: SeekTo(0); break;
        }
    }

    private ShortcutFocus FocusKind(DependencyObject? focused) =>
        IsTextEntry(focused) ? ShortcutFocus.Text
        : focused is ListViewBase or SelectorItem or SelectorBarItem or RadioButton or MenuFlyoutItemBase
            || (focused is Slider slider && slider != SeekSlider) ? ShortcutFocus.OwnsArrows
        : focused is ButtonBase or ToggleSwitch ? ShortcutFocus.Button
        : ShortcutFocus.Other;

    private void SeekKey(double seconds, bool repeat)
    {
        long now = Environment.TickCount64;
        if (repeat && now - _lastSeekKeyAt < 250) return;
        _lastSeekKeyAt = now;
        SeekBy(seconds);
    }

    /// <summary>Elements that take every key: text entry, and drop-downs (which use the arrows and Space).</summary>
    private static bool IsTextEntry(DependencyObject? focused) =>
        focused is TextBox or PasswordBox or NumberBox or AutoSuggestBox or RichEditBox or ComboBox or ComboBoxItem;

    private static bool ModifierDown()
    {
        static bool Down(VirtualKey k) =>
            InputKeyboardSource.GetKeyStateForCurrentThread(k).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        return Down(VirtualKey.Control) || Down(VirtualKey.Menu) || Down(VirtualKey.LeftWindows) || Down(VirtualKey.RightWindows);
    }

    // ---- Win32 ------------------------------------------------------------------------------------------

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out POINT pt);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(IntPtr hwnd, ref POINT pt);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);
}

/// <summary>Seconds as hh:mm:ss, for the time labels and the seek bar's tooltip (with the chapter, if any).</summary>
public sealed partial class TimeTextConverter : Microsoft.UI.Xaml.Data.IValueConverter
{
    /// <summary>Adds a label to the tooltip, e.g. the chapter at that time.</summary>
    public static Func<double, string?>? Label { get; set; }

    public static string Format(double seconds) => TimeText.Format(seconds);

    public object Convert(object value, Type targetType, object parameter, string language)
    {
        double seconds = value is double d ? d : 0;
        return Label?.Invoke(seconds) is { } label ? $"{Format(seconds)} · {label}" : Format(seconds);
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        throw new NotSupportedException();
}
