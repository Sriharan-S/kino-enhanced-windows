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
    /// <summary>Fullscreen controls hide after this long without mouse or keyboard input, while playing (C-23.3.6).</summary>
    private const int HideControlsAfterMs = 3000;

    /// <summary>A click on the video toggles play after this delay, unless it turns out to be a double-click.</summary>
    private const int ClickDelayMs = 300;

    private DispatcherQueueTimer? _chromeTimer;
    private DispatcherQueueTimer? _clickTimer;
    private bool _controlsShown = true;
    private long _lastActivity;
    private POINT _lastCursor;
    private Storyboard? _fade;
    private int _openFlyouts;
    private bool? _shownPlaying;
    private long _lastSeekKeyAt;
    private bool _muted;
    private IReadOnlyList<(double Time, string? Title)> _chapters = [];
    private readonly bool _animations = new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;

    /// <summary>The display stays on while something plays, here or in the screen (C-12.11).</summary>
    private readonly KeepAwake _awake = new(DisplayAwake.Set);

    private void InitChrome()
    {
        _videoHost.Clicked += OnVideoClicked;
        _videoHost.DoubleClicked += OnVideoDoubleClicked;

        _chromeTimer = _ui.CreateTimer();
        _chromeTimer.Interval = TimeSpan.FromMilliseconds(200);
        _chromeTimer.Tick += OnChromeTick;
        _chromeTimer.Start();

        foreach (var f in new FlyoutBase[] { PictureFlyout, SubtitlesFlyout, AudioMenu, BoostFlyout })
        {
            f.Opened += (_, _) => { _openFlyouts++; Activity(); };
            f.Closed += (_, _) => { _openFlyouts = Math.Max(0, _openFlyouts - 1); Activity(); };
        }
        TopBar.SizeChanged += (_, _) => { if (_fullscreen) LayoutOverlays(); };
        TransportBar.SizeChanged += (_, _) => { if (_fullscreen) LayoutOverlays(); };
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
        UpdateVolumeIcon();
        UpdateSessionChrome();
    }

    // ---- Top bar ----------------------------------------------------------------------------------------

    /// <summary>Connecting, reconnecting or disconnected; empty hides it.</summary>
    private void SetStatus(string text)
    {
        SessionText.Text = text;
        SessionText.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateTitle()
    {
        string? name = _session is { } s ? s.CurrentItem?.Name : _loadedFileName;
        TitleText.Text = string.IsNullOrWhiteSpace(name) ? "Kino" : name;
        ToolTipService.SetToolTip(TitleText, string.IsNullOrWhiteSpace(name) ? null : name);
        UpdateMediaControls();
    }

    /// <summary>"3 viewers | Movie night | 42 ms ● Aurora", the title, and which buttons apply.</summary>
    private void UpdateSessionChrome()
    {
        UpdateTitle();
        bool inScreen = _session is not null;
        SessionInfo.Visibility = inScreen ? Visibility.Visible : Visibility.Collapsed;
        LeaveButton.Visibility = inScreen ? Visibility.Visible : Visibility.Collapsed;
        ChatButton.IsEnabled = PlaylistButton.IsEnabled = inScreen;
        UpdateRail();
        if (_session is not { } s)
        {
            ScreenSettingsButton.Visibility = Visibility.Collapsed;
            BackButton.IsEnabled = ForwardButton.IsEnabled = true;
            return;
        }
        int count = s.Viewers.Count;
        ViewersCountButton.Content = $"{count} viewer{(count == 1 ? "" : "s")}";
        ScreenNameText.Text = s.Screen?.Name ?? "";
        string role = s.IsHost ? "the host"
            : s.Self?.ActingHost == true ? "acting host"
            : s.Self?.CoHost is not null ? "a co-host"
            : "a viewer";
        // The code only for screen.invite holders (C-6.11).
        ToolTipService.SetToolTip(ScreenNameText, s.CanInvite ? $"Screen code {s.Code} · you are {role}" : $"You are {role}");
        TheatreText.Text = _sessionTheatre?.Name ?? "";
        UpdatePing();

        // Anything on the settings page you may change: its settings, or a new invite code.
        ScreenSettingsButton.Visibility = s.Can(Permissions.ScreenSettings) || s.Can(Permissions.ScreenInvite)
            ? Visibility.Visible : Visibility.Collapsed;
        BackButton.IsEnabled = ForwardButton.IsEnabled = s.Can(Permissions.PlaybackSeek);
    }

    private SolidColorBrush? _pingGood, _pingFair, _pingPoor, _pingNone;

    private void UpdatePing()
    {
        if (_session is not { } s) return;
        double rtt = s.Clock.RttMs;
        PingText.Text = double.IsNaN(rtt) ? "– ms" : $"{rtt:0} ms";
        // Reconnecting (C-19.3): "Reconnecting…" in the pill and an amber dot, as the web; the pill is in the fullscreen bar too.
        ReconnectingText.Visibility = s.IsReconnecting ? Visibility.Visible : Visibility.Collapsed;
        PingDot.Fill = s.IsReconnecting ? _pingFair ??= new SolidColorBrush(Windows.UI.Color.FromArgb(255, 252, 225, 0))
            : double.IsNaN(rtt) ? _pingNone ??= new SolidColorBrush(Colors.Gray)
            : rtt <= 100 ? _pingGood ??= new SolidColorBrush(Windows.UI.Color.FromArgb(255, 108, 203, 95))
            : rtt <= 250 ? _pingFair ??= new SolidColorBrush(Windows.UI.Color.FromArgb(255, 252, 225, 0))
            : _pingPoor ??= new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 153, 164));
    }

    // The bottom bar's panel tabs and the viewer count open a tab; the open tab stays open (only the panel's close
    // button folds it, as on the web).
    private void OnViewersCountClick(object sender, RoutedEventArgs e) => OpenSideTab(ViewersTab, toggle: false);

    private void OnChatButtonClick(object sender, RoutedEventArgs e) => OpenSideTab(ChatTab, toggle: false);

    private void OnPlaylistButtonClick(object sender, RoutedEventArgs e) => OpenSideTab(PlaylistTab, toggle: false);

    /// <summary>Opens the side panel on a tab; the same button again closes it.</summary>
    private void OpenSideTab(SelectorBarItem tab, bool toggle = true)
    {
        bool open = SideColumn.Width.Value > 0;
        if (open && toggle && SideTabs.SelectedItem == tab)
        {
            SideColumn.Width = new GridLength(0);
            UpdateRail();
            return;
        }
        SideColumn.Width = new GridLength(SidePanelWidth);
        if (SideTabs.SelectedItem != tab) SideTabs.SelectedItem = tab; // the tab change does the rest
        else if (tab == ChatTab) ClearUnread();
        if (tab == ViewersTab) RenderViewers();
        UpdateRail();
    }

    /// <summary>The side panel's close button: folds the panel; the bottom bar's tabs open it again.</summary>
    private void OnSideCloseClick(object sender, RoutedEventArgs e)
    {
        SideColumn.Width = new GridLength(0);
        UpdateRail();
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
        bool open = SideColumn.Width.Value > 0;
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
            ToolTipService.SetToolTip(button, on ? label : $"{label}: open in the side panel");
        }
        if (_session is { } s)
        {
            int here = s.Viewers.Count(v => v.Connected != false);
            ViewersBadge.Value = here;
            ViewersBadge.Visibility = here > 0 ? Visibility.Visible : Visibility.Collapsed;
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

    private void UpdateVolumeIcon()
    {
        double v = VolumeSlider.Value;
        IconPath.SetIcon(VolumeIcon, _muted || v <= 0 ? "VolumeMuted" : v < 50 ? "VolumeLow" : "VolumeHigh");
        string label = _muted ? "Unmute" : "Mute";
        AutomationProperties.SetName(MuteToggle, label);
        ToolTipService.SetToolTip(MuteToggle, $"{label} (M)");
    }

    private void OnBack10Click(object sender, RoutedEventArgs e) => SeekBy(-10);

    private void OnForward10Click(object sender, RoutedEventArgs e) => SeekBy(10);

    private void OnAudioMenuOpening(object sender, object e)
    {
        AudioMenu.Items.Clear();
        var tracks = _ytActive ? [] : _player.Tracks("audio");
        if (_ytActive && _yt is { } yt)
        {
            // Quality: YouTube doesn't let other apps set it, but its own gear can, so offer YouTube's controls.
            var native = new ToggleMenuFlyoutItem { Text = "Show YouTube's controls (quality, captions)", IsChecked = yt.NativeControls };
            native.Click += (_, _) =>
            {
                yt.SetNativeControls(native.IsChecked);
                YouTubeView.IsHitTestVisible = native.IsChecked;
            };
            AudioMenu.Items.Add(native);
            return;
        }
        if (tracks.Count == 0)
            AudioMenu.Items.Add(new MenuFlyoutItem { Text = "No audio track", IsEnabled = false });
        foreach (var t in tracks)
        {
            var item = new RadioMenuFlyoutItem { Text = t.Label, GroupName = "audio", IsChecked = t.Selected, IsEnabled = tracks.Count > 1 };
            int id = t.Id;
            item.Click += (_, _) => _player.SelectAudio(id);
            AudioMenu.Items.Add(item);
        }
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

    private void LoadChapters()
    {
        _chapters = _ytActive ? [] : _player.Chapters();
        DrawChapters();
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

    /// <summary>A click toggles play/pause (after a short wait, so a double-click doesn't); it also leaves a text field.</summary>
    private void OnVideoClicked()
    {
        FocusPlayer(force: true);
        Activity();
        if (_clickTimer is null)
        {
            _clickTimer = _ui.CreateTimer();
            _clickTimer.Interval = TimeSpan.FromMilliseconds(ClickDelayMs);
            _clickTimer.IsRepeating = false;
            _clickTimer.Tick += (_, _) => OnPlayPauseClick(this, new RoutedEventArgs());
        }
        _clickTimer.Stop();
        _clickTimer.Start();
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
    /// side panel and the app buttons. Windowed, the bars are rows above and below the video and always visible.
    /// </summary>
    private void SetFullscreen(bool on)
    {
        if (on == _fullscreen) return;
        _fullscreen = on;
        AppWindow.SetPresenter(on ? AppWindowPresenterKind.FullScreen : AppWindowPresenterKind.Overlapped);
        _fade?.Stop();
        _fade = null;
        if (on)
        {
            _sideWidthBeforeFullscreen = SideColumn.Width;
            SideColumn.Width = new GridLength(0);
            UpdateRail();
            if (_page != Page.Video) ShowPage(Page.Video);
            Root.Children.Remove(TopBar);
            Root.Children.Remove(TransportBar);
            TopBar.Background = TransportBar.Background = Scrim();
            AppButtons.Visibility = Visibility.Collapsed;
            TopBarPopup.Child = TopBar;
            BottomBarPopup.Child = TransportBar;
            _controlsShown = false;
            ShowControls();
        }
        else
        {
            TopBarPopup.IsOpen = BottomBarPopup.IsOpen = false;
            TopBarPopup.Child = BottomBarPopup.Child = null;
            TopBar.Width = TransportBar.Width = double.NaN;
            TopBar.Background = TransportBar.Background = (Brush)Root.Resources["PlayerBarBrush"];
            AppButtons.Visibility = Visibility.Visible;
            Root.Children.Add(TopBar);
            Root.Children.Add(TransportBar);
            if (SideColumn.Width.Value == 0) SideColumn.Width = _sideWidthBeforeFullscreen;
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

    /// <summary>Places the fullscreen bars over the top and bottom of the video. Called from <see cref="LayoutOverlays"/>.</summary>
    private void LayoutBars(Point origin)
    {
        if (!_fullscreen) return;
        double width = VideoArea.ActualWidth;
        TopBar.Width = TransportBar.Width = width;
        TopBarPopup.HorizontalOffset = BottomBarPopup.HorizontalOffset = origin.X;
        TopBarPopup.VerticalOffset = origin.Y;
        TransportBar.Measure(new Size(width, double.PositiveInfinity));
        BottomBarPopup.VerticalOffset = origin.Y + VideoArea.ActualHeight - TransportBar.DesiredSize.Height;
    }

    /// <summary>How much of the video's top and bottom the fullscreen bars cover now (overlays move clear of them).</summary>
    private (double Top, double Bottom) BarInsets() =>
        _fullscreen && _controlsShown ? (TopBar.ActualHeight, TransportBar.DesiredSize.Height) : (0, 0);

    /// <summary>Mouse movement or a key: show the controls and restart the hide countdown.</summary>
    private void Activity()
    {
        _lastActivity = Environment.TickCount64;
        if (_fullscreen && !_controlsShown) ShowControls();
    }

    private void ShowControls()
    {
        _lastActivity = Environment.TickCount64;
        _videoHost.CursorHidden = false;
        if (_controlsShown || !_fullscreen) return;
        _controlsShown = true;
        TopBarPopup.IsOpen = BottomBarPopup.IsOpen = true;
        LayoutOverlays();
        Fade(1, 100, null);
    }

    private void HideControls()
    {
        _controlsShown = false;
        _videoHost.CursorHidden = true;
        SeekPreviewPopup.IsOpen = false;
        LayoutOverlays();
        Fade(0, _animations ? 200 : 100, () =>
        {
            if (!_controlsShown) TopBarPopup.IsOpen = BottomBarPopup.IsOpen = false;
        });
    }

    private void Fade(double to, int ms, Action? done)
    {
        _fade?.Stop();
        var sb = new Storyboard();
        foreach (var el in new UIElement[] { TopBar, TransportBar })
        {
            var a = new DoubleAnimation { To = to, Duration = TimeSpan.FromMilliseconds(ms) };
            Storyboard.SetTarget(a, el);
            Storyboard.SetTargetProperty(a, "Opacity");
            sb.Children.Add(a);
        }
        sb.Completed += (_, _) => { if (_fade == sb) done?.Invoke(); };
        _fade = sb;
        sb.Begin();
    }

    /// <summary>Every 200 ms: keep libmpv's windows from taking the mouse; in fullscreen, watch the pointer and hide when idle.</summary>
    private void OnChromeTick(DispatcherQueueTimer sender, object args)
    {
        if (_closing) return;
        _videoHost.ReleaseChildInput();
        _awake.Update(IsPlaying); // only calls Windows when it changes
        if (!_fullscreen) return;
        // Paused (by anyone, from anywhere): the bars come back and stay, as on the web (§15.4).
        if (!_controlsShown && !IsPlaying && _page == Page.Video)
        {
            ShowControls();
            return;
        }
        bool known = GetCursorPos(out var pt); // fails on a locked or disconnected desktop: then nothing moved
        if (known && (pt.X != _lastCursor.X || pt.Y != _lastCursor.Y))
        {
            _lastCursor = pt;
            Activity();
            return;
        }
        if (_controlsShown && Environment.TickCount64 - _lastActivity > HideControlsAfterMs
            && IsPlaying && _openFlyouts == 0 && _page == Page.Video && !(known && PointerOverBars(pt)))
            HideControls();
    }

    /// <summary>The pointer rests on a bar (in screen pixels): keep them up while it's there.</summary>
    private bool PointerOverBars(POINT screen)
    {
        if (VideoArea.XamlRoot is null) return false;
        var client = new POINT();
        if (!ClientToScreen(_hwnd, ref client)) return false;
        double scale = VideoArea.XamlRoot.RasterizationScale;
        Point o = VideoArea.TransformToVisual(null).TransformPoint(new Point(0, 0));
        double x = (screen.X - client.X) / scale - o.X, y = (screen.Y - client.Y) / scale - o.Y;
        if (x < 0 || x > VideoArea.ActualWidth) return false;
        var (top, bottom) = (TopBar.ActualHeight, TransportBar.ActualHeight);
        return (y >= 0 && y <= top) || (y >= VideoArea.ActualHeight - bottom && y <= VideoArea.ActualHeight);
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
            case ShortcutAction.VolumeUp:
                VolumeSlider.Value = Math.Min(VolumeSlider.Value + Shortcuts.VolumeStep, _prefs.BoostAccepted ? 200 : 100);
                break;
            case ShortcutAction.VolumeDown: VolumeSlider.Value = Math.Max(VolumeSlider.Value - Shortcuts.VolumeStep, 0); break;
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
