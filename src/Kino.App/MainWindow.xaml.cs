using System.Diagnostics;
using System.Globalization;
using Kino.Core;
using Kino.Core.Media;
using Kino.Core.Identity;
using Kino.Core.Net;
using Kino.Core.Protocol;
using Kino.Core.Sync;
using Kino.Player;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;
using Windows.Storage.Pickers;

namespace Kino;

/// <summary>Player, screen session and automation. Lobby, join and create live in MainWindow.Lobby.cs.</summary>
public sealed partial class MainWindow : Window
{
    private readonly LaunchOptions _opt;
    private readonly IntPtr _hwnd;
    private readonly VideoHost _videoHost;
    private readonly MpvPlayer _player;

    /// <summary>What sessions drive: libmpv, or the YouTube player while a YouTube item is current.</summary>
    private readonly Kino.Core.Media.PlaybackSwitch _switch;
    private readonly DispatcherQueue _ui;
    private readonly DeviceIdentity _identity;

    private ScreenSession? _session;
    private TheatreEntry? _sessionTheatre;
    private string? _loadedFileName;
    private bool _paused = true;
    private double _duration;
    private bool _seekDragging;

    private StreamWriter? _syncLog;
    private double? _firstInSyncAt;
    private bool _perturbed;

    public MainWindow(LaunchOptions options)
    {
        _opt = options;
        InitializeComponent();
        _ui = DispatcherQueue.GetForCurrentThread();
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        _identity = DeviceIdentity.LoadOrCreate(options.Profile);

        ApplyMinimumSize(GetDpiForWindow(_hwnd) / 96.0); // before the first size, so a smaller --window is raised to it
        if (options.Window is [int x, int y, int w, int h])
            AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(x, y, w, h));
        else
            AppWindow.Resize(new Windows.Graphics.SizeInt32(1280, 800));
        Title = Kino.Core.Ui.WindowTitle.For(null, options.Profile); // then the item playing (UpdateTitle)
        string icon = Path.Combine(AppContext.BaseDirectory, "Assets", "Kino.ico");
        if (File.Exists(icon)) AppWindow.SetIcon(icon);
        string logo = Path.Combine(AppContext.BaseDirectory, "Assets", "Kino.png");
        if (File.Exists(logo))
        {
            BrandLogo.Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(logo)) { DecodePixelWidth = 64 };
            HomeLogo.Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(logo)) { DecodePixelWidth = 80 };
        }
        else
        {
            BrandLogo.Visibility = HomeLogo.Visibility = Visibility.Collapsed;
        }

        InitPlayerFeatures();
        // The saved name (C-3.1), unless --name was given; the Windows user name the first time.
        NameBox.Text = options.NameGiven ? options.Name : _prefs.DisplayName ?? options.Name;
        NameBox.LostFocus += (_, _) => SaveName();
        InitHome();
        InitCreateForm();
        InitOpenWith();
        // Never boosted at start: boost needs this session's warning (VolumeRules); --volume (tests) as given, up to 100%.
        double volume = VolumeRules.AtStart(options.Volume ?? _prefs.Volume);
        VolumeSlider.Value = volume;

        _videoHost = new VideoHost(_hwnd);
        _player = new MpvPlayer(_videoHost.Hwnd);
        _switch = new Kino.Core.Media.PlaybackSwitch(_player);
        _player.SetVolume(volume); // the slider fired before the player existed

        _player.PositionChanged += pos => _ui.TryEnqueue(() => OnPosition(pos));
        _player.DurationChanged += d => _ui.TryEnqueue(() =>
        {
            _duration = d;
            SeekSlider.Maximum = Math.Max(1, d);
            DrawChapters();
        });
        _player.PausedChanged += p => _ui.TryEnqueue(() =>
        {
            _paused = p;
            UpdatePlayPause();
        });
        _player.FileLoaded += _ => _ui.TryEnqueue(() =>
        {
            OnPlayerFileLoaded();
            ReapplyAudioChoiceSoon();
            LoadChapters();
            UpdateTitle();
            UpdatePlayPause(); // libmpv reports "pause" only when it changes; a solo file starts already unpaused
        });
        _player.Error += msg => _ui.TryEnqueue(() => OnPlayerError(msg));
        _player.TracksChanged += tracks => _ui.TryEnqueue(() => OnTracksChanged(tracks));
        _player.AudioFailed += msg => _ui.TryEnqueue(() =>
        {
            Log.Warn("player", "the sound output couldn't be started: told the viewer");
            Toast(msg, sticky: true);
        });
        _player.BusyChanged += () => _ui.TryEnqueue(UpdateBusy);
        _player.ChaptersChanged += () => _ui.TryEnqueue(() => { if (!_closing) LoadChapters(); });
        LogSystem();
        AppLog.WatchUiThread(_ui, () => _closing);
        _player.SubtitleCodecChanged += _ => _ui.TryEnqueue(OnSubtitleCodecChanged);
        _player.PictureShown += () => _ui.TryEnqueue(OnPictureShown);
        _player.EofChanged += eof => _ui.TryEnqueue(() => OnNativeEof(eof));

        SeekSlider.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => _seekDragging = true), true);
        InitChrome();
        InitVolume();
        InitHdr();
        InitFileDrop();
        InitMediaControls();

        VideoArea.SizeChanged += (_, _) =>
        {
            LayoutOverlays();
            // Fit width/height depend on the window shape; while the side panel slides, once at its end (OnPanelFrame).
            if (_viewKey is not null && !_panelAnimating) ApplyView(onlyIfChanged: true);
        };
        Root.SizeChanged += (_, _) => LayoutDialog();
        Root.Loaded += async (_, _) =>
        {
            Root.XamlRoot.Changed += (_, _) => ApplyMinimumSize(Root.XamlRoot.RasterizationScale); // moved to another display
            LayoutOverlays();
            _volumeReady = true;
            bool direct = _opt.Media is not null || _opt.Create is not null || _opt.Join is not null || _opt.Invite is not null;
            ShowLobby(!direct);
            // A file opened with Kino plays at once (0.7.1): playing alone needs no theatre, so it doesn't wait for the list.
            FinishStartUp();
            _ = CheckForUpdatesAsync();
            ScheduleYtDlpUpdate();
            await LoadTheatresAsync();
            await AutoStartAsync();
        };
        // Everything ends while the window still exists, synchronously (MainWindow.Shutdown.cs). Closing comes from the X,
        // Alt+F4 and the taskbar; Window.Close() (after an update) only raises Closed, so that ends it too.
        AppWindow.Closing += (_, _) => ShutDown();
        Closed += (_, _) => ShutDown();

        if (options.SyncLog is not null)
        {
            _syncLog = new StreamWriter(options.SyncLog, append: false) { AutoFlush = true };
            _syncLog.WriteLine("qpc_ms,position,drift,rate,zone,anchor_seq,unix_ms"); // unix_ms lines up with other apps on this PC
        }
    }

    // ---- Automation (command line) ------------------------------------------------------

    private async Task AutoStartAsync()
    {
        // The media was opened at start-up already (FinishStartUp).
        if (_opt.Create is not null) await CreateScreenAsync(new CreateScreenRequest(_opt.Create, "public"));
        if (_opt.YouTubeLink is { } yt && _session is { } host && Kino.Core.Media.YouTube.VideoId(yt) is { } videoId)
        {
            await host.AddToPlaylistAsync([ScreenSession.NewItem.YouTube(videoId, await YouTubeTitleAsync(videoId))], at: 0);
            for (int i = 0; i < 50 && !host.Playlist.Any(p => p.IsYouTube); i++) await Task.Delay(100);
            await Task.Delay(1500);
            if (host.Playlist.FirstOrDefault(p => p.IsYouTube) is { } item) await host.PlayItemAsync(item.Id);
        }
        else if (_opt.Join is not null) await JoinByCodeAsync(_opt.Join.Trim());
        else if (_opt.Invite is { } link) await JoinInviteAsync(link);
    }

    // ---- Session -------------------------------------------------------------------------

    private string DisplayName()
    {
        SaveName();
        return LocalPrefs.CleanName(NameBox.Text) ?? "Viewer";
    }

    /// <summary>Keeps the name for the next launch (not a --name given for one run).</summary>
    private void SaveName()
    {
        if (_opt.NameGiven || LocalPrefs.CleanName(NameBox.Text) is not { } name || name == _prefs.DisplayName) return;
        _prefs.DisplayName = name;
        _prefs.Save(_prefsFile);
    }

    private void AttachSession(ScreenSession s)
    {
        _session = s;
        _fatalMessage = null;
        RemoveToasts(ResumedPrefix); // the screen keeps its own timeline; a resume from watching alone no longer applies
        _prefs.RememberMember(s.ScreenId); // joined or created: a member from now on (C-6.8)
        _prefs.Save(_prefsFile);
        UpdateSessionText();
        ShowLobby(false);
        OnPermissionsChanged();

        s.StatusChanged += st => _ui.TryEnqueue(() => { if (_session == s) OnSyncStatus(st); });
        s.ViewersChanged += _ => _ui.TryEnqueue(() =>
        {
            if (_session != s) return;
            UpdateSessionText();
            OnPermissionsChanged();
        });
        s.RolesChanged += _ => _ui.TryEnqueue(() => { if (_session == s) OnPermissionsChanged(); });
        s.ScreenChanged += _ => _ui.TryEnqueue(() =>
        {
            if (_session != s) return;
            UpdateSessionText();
            if (_dialog == DialogKind.Screen) OnScreenSettingsChanged(s.Screen);
            ReloadNativeForQuality("the screen's setting"); // only if it changes what plays here
        });
        // Reconnecting (C-19.3): the top bar's status and the room pill say so, and so does the overlay, which is drawn over
        // the video in fullscreen too; each sync tick keeps it (OnSyncStatus) instead of overwriting it.
        s.Reconnecting += () => _ui.TryEnqueue(() => { if (_session == s) UpdateSessionText(); });
        s.Reconnected += () => _ui.TryEnqueue(() => { if (_session == s) UpdateSessionText(); });
        s.CoHostsChanged += _ => _ui.TryEnqueue(() => { if (_session == s) RenderViewers(); });
        s.ItemChanged += item => _ui.TryEnqueue(() => { if (_session == s) OnItemChanged(item); });
        s.Error += err => _ui.TryEnqueue(() =>
        {
            if (_session != s) return;
            if (err.Code is "kicked" or "banned" or "closed") _fatalMessage = err.Message;
            else if (OnTracksError(err)) { } // under the panel's "For everyone" part (0.7.0)
            else ShowActionError(ErrorText.Describe(err.Code, err.Message)); // plain language (C-19.1)
        });
        s.Closed += reason => _ui.TryEnqueue(async () =>
        {
            if (_session != s) return; // we left on purpose
            // Kicked, banned and closed come with the theatre's own words; the rest (replaced, a reconnect that gave up,
            // a screen that's gone) get ours. Either way: back to the lobby, with the reason there (C-19.2).
            string why = _fatalMessage is { Length: > 0 } m ? char.ToUpperInvariant(m[0]) + m[1..] + "." : SessionEnd.Describe(reason);
            await LeaveSessionAsync();
            ShowLobby(true);
            ShowJoinMessage(why);
        });

        AttachPlaylist(s);
        s.Engine.PersonalOffsetMs = CurrentView.SyncOffsetMs;
        AttachChat(s);
        AttachNotices(s);
        s.SubsChanged += subs => _ui.TryEnqueue(() =>
        {
            if (_session != s) return;
            DropRemovedSharedChoices();
            if (SubtitlesFlyout.IsOpen) RefreshSubtitleChoices();
            _ = RunSubtitleHooksAsync();
        });
        OnItemChanged(s.CurrentItem);

        // A file opened before joining: the host of a new, empty screen makes it the first item; anyone else
        // just offers it for matching against the playlist. A screen created from what plays alone takes it over instead
        // (Make it a screen, its engine held meanwhile: MainWindow.MakeScreen.cs).
        if (!s.PlaybackHeld && _loadedPath is { } path && !path.Contains("://"))
            _ = OfferFilesAsync([path], addToPlaylist: s.Playlist.Count == 0, openNow: true);

        if (_opt.Panel is "viewers" or "roles") OpenSideTab(ViewersTab, toggle: false);
        if (_opt.Panel == "roles") OpenRolesPage(null);
        if (_opt.Panel == "playlist") OpenSideTab(PlaylistTab, toggle: false);
        if (_opt.Panel == "chat") OpenSideTab(ChatTab, toggle: false);
        if (_opt.Panel == "screen") OnScreenClick(this, new RoutedEventArgs());
    }

    /// <summary>Message from kick / ban / close, shown in the lobby once the connection drops.</summary>
    private string? _fatalMessage;

    /// <summary>Roles, co-host status or permissions changed: update everything that depends on them.</summary>
    private void OnPermissionsChanged()
    {
        if (_session is not { } s) return;
        PlayPauseButton.IsEnabled = s.Can(Permissions.PlaybackToggle);
        SeekSlider.IsEnabled = s.Can(Permissions.PlaybackSeek);
        UpdateSessionChrome();
        RenderViewers();
        UpdateChatPermissions();
        RefreshTrackPanels(); // tracks.control: the "For everyone" part and whether a lock holds this viewer
        if (_dialog == DialogKind.Roles) RefreshRolesPage();
        if (_dialog == DialogKind.Screen) RenderScreenPage(resetFields: false);
    }

    private async Task LeaveSessionAsync()
    {
        if (_session is not { } s) return;
        _session = null; // first, so its Closed event is ignored
        _sessionTheatre = null;
        await s.DisposeAsync();
        _player.SetSpeed(1.0);
        SetStatus("Not in a screen");
        OpenSidePanel(false, animate: false);
        CloseDialog(immediate: true);
        StopGlow();
        _loadingItemId = null;
        StopNativeYouTube();
        _ytNative.Reset(); // a new session: every YouTube item may play natively again
        _trackPolicy.Reset();
        ShowYouTube(false);
        _subChoices.Clear();
        _ownSubs.Clear();
        DetachChat();
        ClearToasts();
        _resumeOfferKey = _resumeAnswered = null;
        NoticePopup.IsOpen = false;
        PlaylistList.ItemsSource = null;
        PreviousButton.IsEnabled = NextButton.IsEnabled = false;
        UpdateMediaControls();
        PlayPauseButton.IsEnabled = SeekSlider.IsEnabled = true;
        UpdateSessionChrome();
        UpdatePlayPause();
        UpdateChatBadge();
        OverlayTitle.Text = "Kino";
        OverlayText.Text = "Open a file or join a screen";
    }

    /// <summary>
    /// Leave (the top bar, and for the host also beside Close screen). The host is asked first (0.6.1, <see cref="Kino.Core.Ui.HostLeave"/>):
    /// who takes over, or when the screen closes if no co-host is there; the screen stays open either way.
    /// </summary>
    private async void OnLeaveClick(object sender, RoutedEventArgs e)
    {
        if (_session is { } s && !await ConfirmLeaveAsync(s)) return;
        Log.Info("use", "leave the screen");
        await LeaveSessionAsync();
        ShowLobby(true);
    }

    /// <summary>The host is asked before leaving (who takes over, or when the screen closes); anyone else just leaves. False: stay.</summary>
    private async Task<bool> ConfirmLeaveAsync(ScreenSession s)
    {
        if (!s.IsHost) return true;
        var takesOver = Kino.Core.Ui.HostLeave.TakesOver(s.CoHosts, s.Viewers, s.Self?.Id);
        bool others = s.Viewers.Any(v => v.Id != s.Self?.Id);
        Log.Info("use", $"host leave asked ({(takesOver is not null ? "a co-host takes over" : others ? "no co-host here" : "alone")})");
        if (!await ConfirmAsync(Kino.Core.Ui.HostLeave.Title, Kino.Core.Ui.HostLeave.Text(takesOver?.Name, others), Kino.Core.Ui.HostLeave.Yes)) return false;
        return _session == s; // the screen went meanwhile
    }

    private const string ReconnectingStatus = "Reconnecting… (playback continues)";

    private void UpdateSessionText()
    {
        if (_session is not { } s) return;
        SetStatus(s.IsReconnecting ? ReconnectingStatus : "");
        UpdateSessionChrome();
    }

    private void OnItemChanged(Item? item)
    {
        if (_session is null) return;
        if (item is not null) OverlayTitle.Text = $"Now playing: {item.Name}";
        ClearStickyToasts(); // errors (and a resume offer) about the previous item no longer apply
        _resumeOfferKey = null;
        UpdateTitle();
        RenderPlaylist();
        EnsureCurrentLoaded();
        OnTracksForEveryoneUpdate();
    }

    /// <summary>Test hook (--seeks): host seeks on a schedule, for repeatable live tests.</summary>
    private async Task RunScriptedSeeksAsync(ScreenSession session)
    {
        double elapsed = 0;
        foreach (var (after, to) in _opt.Seeks.OrderBy(s => s.After))
        {
            await Task.Delay(TimeSpan.FromSeconds(after - elapsed));
            elapsed = after;
            if (_session != session) return;
            _syncLog?.WriteLine($"# host seek to {to.ToString(CultureInfo.InvariantCulture)}");
            await session.SeekAsync(to);
        }
    }

    // ---- Sync status ---------------------------------------------------------------------

    private void OnSyncStatus(SyncStatus st)
    {
        if (_session is null) return;
        string rtt = double.IsNaN(_session.Clock.RttMs) ? "–" : $"{_session.Clock.RttMs:0} ms";
        // Everyone, the host too, follows the one timeline; a small drift eased back with speed is still "in sync".
        var zone = st.Zone == SyncZone.Correcting && Math.Abs(st.Drift) < StatusReporter.CatchingDrift ? SyncZone.InSync : st.Zone;
        bool reconnecting = _session.IsReconnecting;
        OverlayTitle.Text = reconnecting ? "Reconnecting…" : $"{(_session.IsHost ? "Host" : "Viewer")} · {ZoneText(zone)}";
        string line = $"drift {st.Drift:+0.000;-0.000} s · {st.Rate:0.0000}× · rtt {rtt}";
        // What the viewer must know (pick your file, waiting, a length mismatch, a dropped connection) shows even with the
        // sync details off (C-20.8, C-19.3); the numbers only with them on.
        _overlayHint = PlaylistOverlayHint(st.Zone);
        UpdateResumeOffer();
        if (reconnecting) _overlayHint = _overlayHint is { } other ? $"{ReconnectingStatus}\n{other}" : ReconnectingStatus;
        bool details = OverlayToggle.IsChecked == true;
        OverlayTitle.Visibility = details ? Visibility.Visible : Visibility.Collapsed;
        OverlayText.Text = details ? (_overlayHint is { } hint ? $"{hint}\n{line}" : line) : _overlayHint ?? "";
        UpdateOverlayPopup();
        UpdatePing();
        UpdatePlayPause();

        double qpc = Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;
        // libmpv or YouTube, whichever is active; only for the test hooks (a call into libmpv; the UI never waits for one otherwise)
        double pos = _syncLog is not null || _opt.Perturb != 0 ? _switch.Position ?? double.NaN : double.NaN;
        _syncLog?.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{qpc:0.0},{pos:0.0000},{st.Drift:0.0000},{st.Rate:0.00000},{st.Zone},{_session.Engine.Anchor?.Seq},{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}"));

        // Test hook: after being in sync for a while, knock the local player off by N seconds.
        if (_opt.Perturb != 0 && !_session.IsHost && !_perturbed)
        {
            if (st.Zone == SyncZone.InSync) _firstInSyncAt ??= qpc;
            if (_firstInSyncAt is double t && qpc - t > _opt.PerturbAfter * 1000)
            {
                _perturbed = true;
                _player.SeekAbsolute(pos + _opt.Perturb);
                _syncLog?.WriteLine($"# perturbed by {_opt.Perturb.ToString(CultureInfo.InvariantCulture)} s");
            }
        }
    }

    // ---- Player UI --------------------------------------------------------------------------

    private bool _layingOut;

    /// <summary>
    /// Keeps the native video window and the overlay popups aligned with the XAML layout. Idempotent (0.6.2): a value is
    /// written only when it changes, and a call from inside a call (a size change it caused) does nothing, so it can't feed
    /// a layout cycle.
    /// </summary>
    private void LayoutOverlays()
    {
        if (VideoArea.XamlRoot is null || _closing || _layingOut) return;
        _layingOut = true;
        try { LayoutOverlaysNow(); }
        finally { _layingOut = false; }
    }

    /// <summary>Moves a popup only if it isn't there already (no work, and nothing for a layout to react to).</summary>
    private static void Place(Popup popup, double x, double y)
    {
        if (popup.HorizontalOffset != x) popup.HorizontalOffset = x;
        if (popup.VerticalOffset != y) popup.VerticalOffset = y;
    }

    private void LayoutOverlaysNow()
    {
        double scale = VideoArea.XamlRoot.RasterizationScale;
        Point origin = VideoArea.TransformToVisual(null).TransformPoint(new Point(0, 0));

        // While the side panel slides this runs once per frame (the column width changes once per frame). The video window is
        // moved only when its place or size changed (0.6.2: not on each show or hide of the fullscreen bars), without copying
        // its old pixels, which libmpv redraws anyway (VideoHost.SetBounds).
        _videoHost.SetBounds(
            (int)Math.Round(origin.X * scale), (int)Math.Round(origin.Y * scale),
            (int)Math.Round(VideoArea.ActualWidth * scale), (int)Math.Round(VideoArea.ActualHeight * scale));

        LayoutBars(origin);
        LayoutGlow(origin);
        var (top, bottom) = BarInsets(); // fullscreen bars, while shown
        Place(OverlayPopup, origin.X + 16, origin.Y + 16 + top);
        Place(NoticePopup, origin.X + Math.Max(16, VideoArea.ActualWidth / 2 - 170), origin.Y + 24 + top);
        LayoutReactions(origin, bottom); // the band along the bottom
        var pops = LayoutChatPops(origin, bottom); // bottom right
        LayoutToasts(origin, bottom, pops.Width, pops.Height);
        LayoutVolumePopup(); // top left, below the sync overlay
        LayoutBusy(origin); // the middle
    }

    private void OnPosition(double pos)
    {
        if (!_seekDragging) SeekSlider.Value = Math.Min(pos, SeekSlider.Maximum);
        if (SeekPreviewPopup.IsOpen && _seekHover is null) UpdateSeekPreview(); // the focused value moved
        _position = pos;
        ElapsedText.Text = TimeText.Left(pos, _duration, _prefs.ShowRemaining);
        TotalText.Text = TimeTextConverter.Format(_duration);
        UpdateCurrentChapter();
    }

    private double _position;

    /// <summary>The time left of the seek bar: elapsed, or remaining ("−01:23:45"); a click switches, and it's remembered.</summary>
    private void OnElapsedClick(object sender, RoutedEventArgs e)
    {
        _prefs.ShowRemaining = !_prefs.ShowRemaining;
        _prefs.Save(_prefsFile);
        UpdateElapsedLabel();
    }

    private void UpdateElapsedLabel()
    {
        bool remaining = _prefs.ShowRemaining;
        ElapsedText.Text = TimeText.Left(_position, _duration, remaining);
        string name = TimeText.LeftName(remaining);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ElapsedButton, name);
        Microsoft.UI.Xaml.Controls.ToolTipService.SetToolTip(ElapsedButton,
            remaining ? $"{name}. Click for the time elapsed" : $"{name}. Click for the time remaining");
    }

    private async void OnOpenClick(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.VideosLibrary };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, _hwnd);

        var file = await picker.PickSingleFileAsync();
        if (file is not null) OpenMedia(file.Path);
    }

    /// <summary>
    /// Outside a screen: play it here, at once (a YouTube link natively, MainWindow.OpenWith.cs). In a screen: in-screen
    /// opening (<see cref="OpenInScreenAsync"/>): Open now with permission, else matched or the notice with Play alone instead.
    /// </summary>
    private void OpenMedia(string pathOrUrl)
    {
        if (_session is { } s)
        {
            ShowLobby(false);
            _ = OpenInScreenAsync(s, pathOrUrl);
            return;
        }
        _soloGeneration++; // a YouTube video still being read alone is dropped
        _soloYt = null;
        if (LaunchOptions.IsLink(pathOrUrl) && YouTube.VideoId(pathOrUrl) is { } videoId)
        {
            _ = PlayYouTubeAloneAsync(videoId);
            return;
        }
        if (_ytExtracting && _session is null)
        {
            _ytExtracting = false;
            UpdateBusy();
        }
        if (GoogleDrive.DirectLink(pathOrUrl) is { } direct) pathOrUrl = direct; // a Drive share page: its file
        _loadedPath = pathOrUrl;
        _loadingPath = null;
        _loadedFileName = pathOrUrl.Contains("://") ? LinkName.For(pathOrUrl) : Path.GetFileName(pathOrUrl);
        _duration = 0;
        _player.Load(pathOrUrl);
        ClearStickyToasts();
        UpdateTitle();
        ShowLobby(false);
        _player.SetPaused(false); // solo playback
    }

    private async void OnPlayPauseClick(object sender, RoutedEventArgs e)
    {
        if (_session is not null)
        {
            if (!_session.Can(Permissions.PlaybackToggle)) return;
            if (_session.Engine.Anchor?.IsPlaying == true) await _session.PauseAsync();
            else await _session.PlayAsync();
        }
        else if (_session is null)
        {
            _player.SetPaused(!_paused);
        }
    }

    /// <summary>
    /// The end of a drag on the seek bar: seek there. Only after a real press on the bar: losing pointer capture also
    /// happens without one (the bar moving into the fullscreen popup, focus changes), and seeking then sent everyone to
    /// wherever the bar happened to be, 0:00 right after a file reloaded. Keys are shortcuts (C-12.7), never a seek here.
    /// </summary>
    private void OnSeekCommitted(object sender, PointerRoutedEventArgs e)
    {
        if (!_seekDragging) return;
        _seekDragging = false;
        SeekTo(SeekSlider.Value);
        UpdateSeekPreview();
    }


    private string? _overlayHint;

    /// <summary>The overlay shows with the sync details on, or when there's a hint for the viewer (C-20.8).</summary>
    private void UpdateOverlayPopup()
    {
        bool open = OverlaysAllowed && (OverlayToggle.IsChecked == true || (_session is not null && _overlayHint is not null));
        if (OverlayPopup.IsOpen != open) OverlayPopup.IsOpen = open;
    }

    /// <summary>The zone in words, as the web's readout says it.</summary>
    private static string ZoneText(SyncZone zone) => zone switch
    {
        SyncZone.InSync => "In sync",
        SyncZone.Correcting => "Catching up",
        SyncZone.Seeking => "Jumping",
        SyncZone.Buffering => "Buffering",
        SyncZone.Host => "Leading",
        SyncZone.Paused => "Paused",
        SyncZone.Starting => "Starting",
        SyncZone.Settling => "Settling",
        SyncZone.Waiting => "Waiting for others",
        SyncZone.NoFile => "No file",
        _ => "Idle",
    };

    private void OnOverlayToggle(object sender, RoutedEventArgs e)
    {
        UpdateOverlayPopup();
        _prefs.ShowSyncDetails = OverlayToggle.IsChecked == true;
        _prefs.Save(_prefsFile);
    }
}
