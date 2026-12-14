using Kino.Core;
using Kino.Core.Media;
using Kino.Core.Lobby;
using Kino.Core.Net;
using Kino.Core.Protocol;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Kino;

/// <summary>Theatres, the unified lobby, joining and creating screens.</summary>
public sealed partial class MainWindow
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private static readonly TimeSpan ProbeMaxAge = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan LobbyRefreshEvery = TimeSpan.FromSeconds(15);

    private TheatreNetwork? _network;
    private Task<TheatreProbe[]>? _probes;
    private DateTime _probedAt;
    private readonly Dictionary<string, double> _pings = [];

    private TheatreLobby[]? _lobbies;
    private DateTime _lobbyUpdated;
    private bool _refreshing;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _lobbyTimer;
    private bool _lobbyVisible;

    /// <summary>A resolved private screen waiting for its password.</summary>
    private ResolvedScreen? _pendingJoin;

    // ---- Lobby visibility -------------------------------------------------------------------

    private enum Page { Video, Lobby }

    private Page _page = Page.Video;

    private void ShowLobby(bool show) => ShowPage(show ? Page.Lobby : Page.Video);

    /// <summary>
    /// The video, or the home page (the lobby). The home page covers the whole window: the player bars go with it (owner
    /// request 2026-12-12: no player controls in the lobby) and so does the native video window (XAML can't draw over it).
    /// In a screen there is no way to the lobby but Leave; a dialog over either is MainWindow.Dialogs.cs.
    /// </summary>
    private void ShowPage(Page page)
    {
        if (page != _page) Kino.Core.Log.Info("ui", $"page: {(page == Page.Lobby ? "home" : "video")}");
        if (page != Page.Video && _fullscreen) SetFullscreen(false); // the home page needs the window
        if (page != Page.Video) CloseDialog(immediate: true);
        _page = page;
        bool show = page == Page.Lobby;
        bool opening = show && !_lobbyVisible;
        _lobbyVisible = show;
        LobbyPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!_fullscreen) TopBar.Visibility = TransportBar.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        _videoHost.Visible = page == Page.Video && !_ytActive;
        RefreshOverlays();
        if (opening)
        {
            UpdateAloneCard();
            LobbyPanel.Opacity = Anim.Enabled ? 0 : 1; // from black (the hidden video) to the page
            Anim.Fade(LobbyPanel, 1, Kino.Core.Ui.Motion.NormalMs, Kino.Core.Ui.Motion.Decelerate);
        }
        if (page == Page.Video) FocusPlayer(); // out of the lobby's fields, so shortcuts work

        if (_lobbyTimer is null)
        {
            _lobbyTimer = _ui.CreateTimer();
            _lobbyTimer.Interval = LobbyRefreshEvery;
            _lobbyTimer.Tick += async (_, _) => await RefreshLobbyAsync(probe: false);
        }
        if (show)
        {
            _ = RefreshLobbyAsync(probe: opening); // ping each theatre when the lobby opens (C-4.10), as the web
            _lobbyTimer.Start();
            MaybeOfferUpdate();
        }
        else
        {
            _lobbyTimer.Stop();
            WithdrawUpdateOffer();
        }
    }

    /// <summary>The top bar's Lobby button, outside a screen only (playing alone): back to the home page.</summary>
    private void OnLobbyButtonClick(object sender, RoutedEventArgs e)
    {
        if (_session is null) ShowPage(Page.Lobby);
    }

    // ---- Theatres ----------------------------------------------------------------------------

    /// <summary>Loads the theatre list (directory → cache → bundled, or the --theatre override).</summary>
    private async Task LoadTheatresAsync()
    {
        TheatreList list;
        if (_opt.Theatre is { } url)
        {
            var u = new Uri(url);
            list = new([new TheatreEntry("custom", u.Authority, url)], DirectorySource.Override);
        }
        else
        {
            Uri[] dirs = _opt.Directory is { } d ? [new Uri(d)] : [TheatreDirectory.DefaultUrl, TheatreDirectory.FallbackUrl];
            list = await TheatreDirectory.LoadAsync(Http, dirs, TheatreDirectory.DefaultCachePath);
        }

        _network = new TheatreNetwork(list.Theatres, Http);
        ToolTipService.SetToolTip(TheatrePicker, $"Theatre list: {list.Source.ToString().ToLowerInvariant()}");
        RefreshTheatrePicker(null);
        TheatrePicker.IsEnabled = true;

        TheatreFilterBox.Items.Clear();
        TheatreFilterBox.Items.Add("All theatres");
        foreach (var t in list.Theatres) TheatreFilterBox.Items.Add(t.Name);
        TheatreFilterBox.SelectedIndex = 0;

        if (_lobbyVisible) _ = RefreshLobbyAsync(probe: true);
        else _ = ProbeTheatresAsync();
    }

    /// <summary>Pings every theatre (two /info requests each; the second, on a warm connection, is timed).</summary>
    private async Task<TheatreProbe[]> ProbeTheatresAsync()
    {
        _probedAt = DateTime.UtcNow;
        var task = _network!.ProbeAllAsync();
        _probes = task;
        var probes = await task;
        if (_probes == task)
        {
            _lastProbes = probes;
            foreach (var p in probes)
            {
                if (p.Usable && p.RttMs is double rtt) _pings[p.Theatre.Id] = rtt;
                else _pings.Remove(p.Theatre.Id);
            }
            RefreshTheatrePicker(probes);
            RenderLobby(); // the strip follows each theatre's /info health (C-4.4)
        }
        return probes;
    }

    /// <summary>The last finished ping round, for the lobby strip.</summary>
    private TheatreProbe[]? _lastProbes;

    /// <summary>No theatre answered its last ping: Create says so and stays disabled (C-4.4).</summary>
    private bool _noTheatreUsable;

    /// <summary>
    /// Item 0 is "Fastest"; item i is <c>_network.Theatres[i - 1]</c>. Unavailable theatres are shown greyed out with the
    /// reason, and can't be picked (C-4.4). The same list in the home page's Create card and in Make it a screen (0.7.1).
    /// </summary>
    private void RefreshTheatrePicker(TheatreProbe[]? probes)
    {
        var fastest = probes is null ? null : TheatreNetwork.Fastest(probes);
        foreach (var picker in new[] { TheatrePicker, MakeTheatrePicker })
        {
            int selected = Math.Max(0, picker.SelectedIndex);
            picker.Items.Clear();
            picker.Items.Add(new ComboBoxItem { Content = fastest is null ? "Fastest theatre" : $"Fastest ({TheatreName(fastest)})" });
            for (int i = 0; i < _network!.Theatres.Count; i++)
            {
                var p = probes?[i];
                string name = p is null ? _network.Theatres[i].Name : TheatreName(p);
                // Why it can't be used, e.g. "needs a newer version of Kino (check for updates)" (C-4.3, C-4.4).
                string state = p is null ? "" : p.Problem is { } problem ? $" · {problem}" : $" · {p.RttMs:0} ms";
                var item = new ComboBoxItem { Content = name + state, IsEnabled = p is null || p.Usable };
                if (p?.Problem is { } why) ToolTipService.SetToolTip(item, $"{name} can't be used right now: {why}.");
                picker.Items.Add(item);
            }
            // A pick that has just become unavailable falls back to Fastest.
            if (selected >= picker.Items.Count || picker.Items[selected] is ComboBoxItem { IsEnabled: false }) selected = 0;
            picker.SelectedIndex = selected;
            picker.IsEnabled = true;
        }
        _noTheatreUsable = probes is not null && fastest is null;
        OnCreateFormChanged(this, EventArgs.Empty);
    }

    private static string TheatreName(TheatreProbe p) => p.Info?.Name ?? p.Theatre.Name;

    /// <summary>The picked theatre, or the fastest usable one. Re-pings if the last ping is stale.</summary>
    private async Task<TheatreEntry> TheatreForNewScreenAsync(int idx)
    {
        if (_network is null || _probes is null) throw new InvalidOperationException("The theatre list is still loading.");
        var probes = DateTime.UtcNow - _probedAt > ProbeMaxAge ? await ProbeTheatresAsync() : await _probes;

        if (idx > 0 && idx - 1 < probes.Length)
        {
            var p = probes[idx - 1];
            return p.Usable ? p.Theatre
                : throw new InvalidOperationException($"{TheatreName(p)} can't be used right now: {p.Problem}.");
        }
        return TheatreNetwork.Fastest(probes)?.Theatre ?? throw new InvalidOperationException("No theatre is reachable right now.");
    }

    // ---- Lobby list ---------------------------------------------------------------------------

    private async void OnRefreshClick(object sender, RoutedEventArgs e) => await RefreshLobbyAsync(probe: true);

    /// <summary>Fetches every theatre's lobby in parallel. Auto-refresh skips the ping to save requests.</summary>
    private async Task RefreshLobbyAsync(bool probe)
    {
        if (_network is null || _refreshing) return;
        _refreshing = true;
        RefreshButton.IsEnabled = false;
        try
        {
            if (probe || _pings.Count == 0) await ProbeTheatresAsync();
            _lobbies = await _network.LobbyAllAsync();
            _lobbyUpdated = DateTime.Now;
            RenderLobby();
        }
        finally
        {
            _refreshing = false;
            RefreshButton.IsEnabled = true;
        }
    }

    private void OnLobbyQueryChanged(object sender, object e) => RenderLobby();

    private void OnLobbySearchChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args) => RenderLobby();

    private LobbyQuery CurrentQuery() => new(
        Search: SearchBox.Text,
        Visibility: (VisibilityFilter)Math.Max(0, VisibilityFilterBox.SelectedIndex),
        TheatreId: TheatreFilterBox.SelectedIndex > 0 && _network is not null ? _network.Theatres[TheatreFilterBox.SelectedIndex - 1].Id : null,
        Sort: (LobbySort)Math.Max(0, SortBox.SelectedIndex));

    private void RenderLobby()
    {
        if (_lobbies is null || LobbyList is null) return; // also called while XAML is still initialising

        var all = LobbyView.Merge(_lobbies, _pings);
        var shown = LobbyView.Apply(all, CurrentQuery());
        _lobbyRows = shown.Select(e => new LobbyRow(e)
        {
            Joining = _joiningRow == LobbyRow.KeyOf(e),
            OthersJoining = _joinBusy && _joiningRow != LobbyRow.KeyOf(e),
            Error = _rowErrors.TryGetValue(LobbyRow.KeyOf(e), out var err) ? err : "",
        }).ToList();
        LobbyList.ItemsSource = _lobbyRows;

        TheatreStrip.Children.Clear();
        // Each theatre follows its /info health as well as its lobby (C-4.4): down, not "ok", or a protocol this Kino doesn't
        // speak ("needs a newer version of Kino", C-4.3). A dot (green: usable, red: not), the name, then the ping or why.
        foreach (var st in LobbyView.Statuses(_lobbies, _pings, _lastProbes))
        {
            string text = st.Failure is not null ? $"{st.Theatre.Name} · {st.Failure}"
                : st.PingMs is double p ? $"{st.Theatre.Name} · {p:0} ms" : st.Theatre.Name;
            var dot = new Microsoft.UI.Xaml.Shapes.Ellipse
            {
                Width = 8,
                Height = 8,
                VerticalAlignment = VerticalAlignment.Center,
                Fill = (Brush)Application.Current.Resources[st.Failure is null ? "SystemFillColorSuccessBrush" : "SystemFillColorCriticalBrush"],
            };
            var item = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            item.Children.Add(dot);
            item.Children.Add(new TextBlock
            {
                FontSize = 12,
                Text = text,
                Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            });
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, st.Failure is null ? $"{text}, available" : $"{st.Theatre.Name} can't be used right now: {st.Failure}");
            if (st.Failure is not null) ToolTipService.SetToolTip(item, $"{st.Theatre.Name} can't be used right now: {st.Failure}.");
            TheatreStrip.Children.Add(item);
        }

        string updated = $"updated {_lobbyUpdated:HH:mm:ss}";
        LobbyStatusText.Text = all.Count == 0 ? $"No open screens right now. Create one, or join with a code · {updated}"
            : shown.Count == 0 ? $"No screens match · {all.Count} open · {updated}"
            : $"{shown.Count} of {all.Count} screens · {updated}";
    }

    private List<LobbyRow> _lobbyRows = [];
    private string? _joiningRow;               // the row whose Join is in progress
    private bool _joinBusy;                    // a join or create is in progress (from anywhere)
    private readonly Dictionary<string, string> _rowErrors = [];

    /// <summary>Puts the rows' Join buttons in step with what's in progress (they survive the 15-s refresh through these fields).</summary>
    private void UpdateLobbyRows()
    {
        foreach (var row in _lobbyRows)
        {
            row.Joining = _joiningRow == row.Key;
            row.OthersJoining = _joinBusy && _joiningRow != row.Key;
            row.Error = _rowErrors.TryGetValue(row.Key, out var err) ? err : "";
        }
    }

    /// <summary>A row's Join button (0.6.1): the row isn't a click target any more.</summary>
    private async void OnLobbyJoinClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not LobbyRow row || _network is null || _joinBusy) return;
        var entry = row.Entry;
        Kino.Core.Log.Info("use", $"join from the lobby list ({entry.Theatre.Name})");
        _rowErrors.Remove(row.Key);
        _joiningRow = row.Key;
        _joinBusy = true;
        UpdateLobbyRows();
        try { await JoinLobbyEntryAsync(entry, text => _rowErrors[LobbyRow.KeyOf(entry)] = text); }
        finally
        {
            _joiningRow = null;
            _joinBusy = false;
            UpdateLobbyRows();
        }
    }

    private async Task JoinLobbyEntryAsync(LobbyEntry entry, Action<string> rowError)
    {
        if (_network is null) return;

        if (_session is not null && _sessionTheatre?.Id == entry.Theatre.Id && _session.Code == entry.Screen.Code)
        {
            ShowLobby(false); // already in it
            return;
        }
        if (entry.IsFull)
        {
            rowError($"“{entry.Screen.Name}” is full.");
            return;
        }

        CodeBox.Text = entry.Screen.Code;
        var api = _network.Api(entry.Theatre);
        ResolveResponse? screen;
        try { screen = await api.ResolveAsync(entry.Screen.Code); }
        catch (Exception ex)
        {
            Kino.Core.Log.Exception("lobby", ex, "resolving a lobby screen failed", Kino.Core.LogLevel.Warn);
            rowError(FriendlyError(ex));
            return;
        }

        if (screen is null)
        {
            rowError($"“{entry.Screen.Name}” has closed.");
            _ = RefreshLobbyAsync(probe: false);
            return;
        }
        await BeginJoinAsync(new ResolvedScreen(api, entry.Theatre, screen), rowError);
    }

    // ---- Join ----------------------------------------------------------------------------------

    private async void OnJoinClick(object sender, RoutedEventArgs e) => await JoinFromFormAsync();

    /// <summary>The Join card's button while it joins (0.6.1): a ring and "Joining…", then as it was.</summary>
    private async Task WithJoinButtonBusy(Func<Task> work)
    {
        SetButtonBusy(JoinButton, "Joining…");
        try { await work(); }
        finally
        {
            SetButtonBusy(JoinButton, null);
            JoinButton.IsEnabled = !_joinBusy;
        }
    }

    private async void OnCodeKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter) await JoinFromFormAsync();
    }

    private async void OnJoinPasswordKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter) await JoinFromFormAsync();
    }

    private void OnCodeChanged(object sender, TextChangedEventArgs e)
    {
        if (_pendingJoin is not null && !string.Equals(CodeBox.Text.Trim(), _pendingJoin.Screen.Code, StringComparison.OrdinalIgnoreCase))
            ResetJoinForm(keepCode: true);
    }

    private void OnCancelJoinClick(object sender, RoutedEventArgs e) => ResetJoinForm(keepCode: false);

    /// <summary>Join button / Enter: resolve the code on every theatre, or submit the password for a pending screen.</summary>
    private async Task JoinFromFormAsync()
    {
        if (_pendingJoin is { } pending)
        {
            // The theatre trims the password and needs at least one character: say so here, not with its raw text.
            if (JoinPasswordBox.Password.Trim().Length == 0)
            {
                ShowJoinMessage("Enter the password.");
                JoinPasswordBox.Focus(FocusState.Programmatic);
                return;
            }
            await WithJoinButtonBusy(() => JoinAsync(pending, JoinPasswordBox.Password));
            return;
        }

        string text = CodeBox.Text.Trim();
        if (text.Length == 0) { ShowJoinMessage("Enter a screen code."); return; }
        // A pasted invite link (app, invite page or web app) joins that screen on that theatre; a typed code ignores
        // spaces, dashes and case (C-6.2).
        if (InviteLink.TryParse(text) is { } link) await WithJoinButtonBusy(() => JoinInviteAsync(link));
        else await WithJoinButtonBusy(() => JoinByCodeAsync(InviteLink.NormaliseCode(text)));
    }

    /// <summary>Codes are looked up on every theatre in parallel, so the viewer never has to pick one.</summary>
    private async Task JoinByCodeAsync(string code)
    {
        if (_network is null) { ShowJoinMessage("The theatre list is still loading."); return; }
        Kino.Core.Log.Info("lobby", "join with a code");
        JoinButton.IsEnabled = false;
        try
        {
            var (found, unreachable) = await _network.ResolveAsync(code);
            if (found is null)
            {
                ShowJoinMessage(unreachable > 0
                    ? $"No screen with code {code} ({unreachable} theatre{(unreachable == 1 ? " is" : "s are")} unreachable, so it may be there)."
                    : $"No screen with code {code}.");
                return;
            }
            await BeginJoinAsync(found);
        }
        catch (Exception ex) { ShowJoinMessage(FriendlyError(ex)); }
        finally { JoinButton.IsEnabled = true; }
    }

    /// <summary>Public screens join straight away; private ones ask for the password first.</summary>
    private async Task BeginJoinAsync(ResolvedScreen found, Action<string>? showError = null)
    {
        // Already in it: by the screen's id, since the code this session has may be an older one (C-6.11, §4.5).
        if (_session is { } current && current.ScreenId == found.Screen.ScreenId && _sessionTheatre?.Id == found.Theatre.Id)
        {
            ResetJoinForm(keepCode: false);
            ShowLobby(false);
            return;
        }
        if (!found.Screen.RequiresPassword)
        {
            await JoinAsync(found, null, showError: showError);
            return;
        }
        // Joined before (or created here): the theatre lets members back in without the password (C-6.8). If it
        // doesn't any more, ask for it as usual.
        if (_prefs.IsMember(found.Screen.ScreenId) && await JoinAsync(found, null, askOnWrongPassword: true, showError: showError)) return;
        AskForPassword(found);
    }

    private void AskForPassword(ResolvedScreen found)
    {
        _pendingJoin = found;
        if (!_lobbyVisible) ShowLobby(true); // e.g. --join on a private screen: the prompt lives in the lobby
        CodeBox.Text = found.Screen.Code;
        JoinTargetText.Text = $"“{found.Screen.Name}” on {found.Theatre.Name} is private. Enter its password.";
        JoinTargetText.Visibility = JoinPasswordBox.Visibility = CancelJoinButton.Visibility = Visibility.Visible;
        JoinMessage.Visibility = Visibility.Collapsed;
        JoinPasswordBox.Password = "";
        JoinPasswordBox.Focus(FocusState.Programmatic);
    }

    /// <summary><paramref name="askOnWrongPassword"/>: a member's attempt without the password; a refusal isn't shown.</summary>
    private async Task<bool> JoinAsync(ResolvedScreen found, string? password, bool askOnWrongPassword = false, Action<string>? showError = null)
    {
        bool ok = await RunSessionAction(async () =>
        {
            var session = await ScreenSession.JoinResolvedAsync(found.Api, _identity, _switch, found.Screen, DisplayName(), password);
            return (session, found.Theatre);
        }, showError ?? ShowJoinMessage, quiet: ex => askOnWrongPassword && ex is TheatreException { Code: "wrong_password" });

        if (ok) ResetJoinForm(keepCode: false);
        else if (_pendingJoin is not null)
        {
            JoinPasswordBox.Password = "";
            JoinPasswordBox.Focus(FocusState.Programmatic);
        }
        return ok;
    }

    private void ResetJoinForm(bool keepCode)
    {
        _pendingJoin = null;
        if (!keepCode) CodeBox.Text = "";
        JoinPasswordBox.Password = "";
        JoinTargetText.Visibility = JoinPasswordBox.Visibility = CancelJoinButton.Visibility = Visibility.Collapsed;
        JoinMessage.Visibility = Visibility.Collapsed;
    }

    private void ShowJoinMessage(string text)
    {
        if (_session is not null) { Toast(text); return; } // in a screen the lobby isn't shown: say it over the video
        if (!_lobbyVisible) ShowLobby(true); // errors are shown in the lobby, which may be hidden after --join
        JoinMessage.Text = text;
        JoinMessage.Visibility = Visibility.Visible;
    }

    // ---- Create --------------------------------------------------------------------------------

    private bool CreatePrivate => PrivateSwitch.IsOn;

    private void OnCreateFormChanged(object sender, object e)
    {
        if (CreateButton is null) return; // XAML still initialising
        var priv = CreatePrivate ? Visibility.Visible : Visibility.Collapsed;
        CreatePasswordBox.Visibility = HideFromLobbyBox.Visibility = priv;
        CreateButton.IsEnabled = !_joinBusy && !_noTheatreUsable && ScreenNameBox.Text.Trim().Length > 0 && (!CreatePrivate || CreatePasswordBox.Password.Length > 0);
        if (_noTheatreUsable) ShowCreateMessage("No theatre is available right now; try again in a moment.");
        else if (CreateMessage.Text.StartsWith("No theatre is available", StringComparison.Ordinal)) CreateMessage.Visibility = Visibility.Collapsed;
        OnMakeScreenFormChanged(this, EventArgs.Empty);
    }

    private async void OnCreateClick(object sender, RoutedEventArgs e)
    {
        int max = double.IsNaN(MaxViewersBox.Value) ? 10 : (int)Math.Clamp(Math.Round(MaxViewersBox.Value), 2, 25);
        var req = CreatePrivate
            ? new CreateScreenRequest(ScreenNameBox.Text.Trim(), "private", CreatePasswordBox.Password, HideFromLobbyBox.IsChecked == true, max)
            : new CreateScreenRequest(ScreenNameBox.Text.Trim(), "public", MaxViewers: max);

        CreateMessage.Visibility = Visibility.Collapsed;
        Kino.Core.Log.Info("lobby", $"create a {req.Visibility} screen");
        SetButtonBusy(CreateButton, "Creating…"); // 0.6.1: a ring and what it's doing, as Join
        bool created;
        try { created = await CreateScreenAsync(req); }
        finally
        {
            SetButtonBusy(CreateButton, null);
            OnCreateFormChanged(this, EventArgs.Empty);
        }
        if (created) CreatePasswordBox.Password = "";
    }

    /// <summary>
    /// Creates a screen and joins it as host. While something plays alone (0.7.1), the screen starts with it, at its
    /// current position and play state, without reloading it (MainWindow.MakeScreen.cs); <paramref name="source"/> is
    /// what to start with instead (a YouTube link that couldn't play alone).
    /// </summary>
    /// <param name="theatreIndex">The theatre picker's choice (0: the fastest); -1: the home page's picker.</param>
    private async Task<bool> CreateScreenAsync(CreateScreenRequest req, int theatreIndex = -1, Action<string>? showError = null, SoloSource? source = null)
    {
        showError ??= text =>
        {
            if (!_lobbyVisible) ShowLobby(true);
            CreateMessage.Text = text;
            CreateMessage.Visibility = Visibility.Visible;
        };
        bool inPlayer = source is null;
        var solo = source ?? await SoloSourceAsync();
        bool created = await RunSessionAction(async () =>
        {
            var theatre = await TheatreForNewScreenAsync(theatreIndex < 0 ? TheatrePicker.SelectedIndex : theatreIndex);
            var (session, made) = await ScreenSession.CreateAsync(_network!.Api(theatre), _identity, _switch, req, DisplayName(),
                holdPlayback: solo is not null);
            if (_opt.CodeFile is not null) await File.WriteAllTextAsync(_opt.CodeFile, made.Code);
            return (session, theatre);
        }, showError);
        if (!created) return false;
        _prefs.RememberCreated(req.Name, req.Visibility == "private", req.MaxViewers ?? 10);
        _prefs.Save(_prefsFile);
        if (solo is not null && _session is { } s && await HandOverAsync(s, solo, playing: inPlayer) is { } problem)
        {
            showError(inPlayer ? $"It still plays alone: the screen couldn't start with it ({problem})." : $"The screen couldn't start with it ({problem}).");
            return false;
        }
        return true;
    }

    private void ShowCreateMessage(string text)
    {
        CreateMessage.Text = text;
        CreateMessage.Visibility = Visibility.Visible;
    }

    // ---- Shared ----------------------------------------------------------------------------------

    /// <summary>Leaves any current screen, runs <paramref name="action"/>, and attaches the new session.</summary>
    /// <param name="quiet">Errors not to show (the caller handles them).</param>
    private async Task<bool> RunSessionAction(Func<Task<(ScreenSession Session, TheatreEntry Theatre)>> action, Action<string> showError,
        Func<Exception, bool>? quiet = null)
    {
        CreateButton.IsEnabled = JoinButton.IsEnabled = false;
        bool wasBusy = _joinBusy;
        _joinBusy = true;
        UpdateLobbyRows();
        try
        {
            await LeaveSessionAsync();
            SetStatus("Connecting…");
            var (s, theatre) = await action();
            _sessionTheatre = theatre;
            Kino.Core.Log.Info("lobby", $"in a screen on {theatre.Name} ({(s.IsHost ? "host" : "viewer")})");
            AttachSession(s);
            _rowErrors.Clear();
            return true;
        }
        catch (Exception ex)
        {
            SetStatus("Not in a screen");
            Kino.Core.Log.Exception("lobby", ex, "joining or creating failed", Kino.Core.LogLevel.Warn);
            if (quiet?.Invoke(ex) != true) showError(FriendlyError(ex));
            return false;
        }
        finally
        {
            _joinBusy = wasBusy;
            UpdateLobbyRows();
            JoinButton.IsEnabled = true;
            OnCreateFormChanged(this, EventArgs.Empty);
        }
    }

    private static string FriendlyError(Exception ex) => ex switch
    {
        TheatreException { Code: "wrong_password" } => "Wrong password.",
        TheatreException { Code: "full" } => "That screen is full.",
        TheatreException { Code: "banned" } => "You are banned from that screen.",
        TheatreException { Code: "closed" } => "That screen has closed.",
        TheatreException { Code: "update_required" } => "This version of Kino is too old for that theatre. Please update.",
        TheatreException { Status: 429 } => "Too many attempts. Wait a few minutes and try again.",
        HttpRequestException or TaskCanceledException => "Couldn't reach the theatre. Check your connection and try again.",
        TheatreException { Code: not null } t => ErrorText.Describe(t.Code, t.Message), // the theatre's own words, e.g. a limit (C-19.1)
        _ => ex.Message,
    };
}
