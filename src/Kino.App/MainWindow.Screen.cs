using System.Runtime.InteropServices;
using Kino.Core;
using Kino.Core.Net;
using Kino.Core.Protocol;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace Kino;

/// <summary>Invite (code, links, regenerate) and screen settings; invite links and forwarded launches.</summary>
public sealed partial class MainWindow
{
    /// <summary>Invite and screen settings, as a dialog over the video (MainWindow.Dialogs.cs) instead of a page.</summary>
    private void OnScreenClick(object sender, RoutedEventArgs e)
    {
        if (_session is not { } s) return;
        SettingsMessage.Visibility = Visibility.Collapsed;
        RenderScreenPage(resetFields: true);
        OpenDialog(DialogKind.Screen, s.CanInvite ? "Invite and screen settings" : "Screen settings");
    }

    /// <summary>Saves the diagnostics log (C-19.8) where the user chooses: the same format as the web client's.</summary>
    private async void OnSaveDiagnosticsClick(object sender, RoutedEventArgs e)
    {
        var picker = new Windows.Storage.Pickers.FileSavePicker { SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.Desktop };
        picker.FileTypeChoices.Add("Text", [".txt"]);
        // The code only for screen.invite holders (C-6.11), as everywhere else.
        string code = _session is { CanInvite: true } inv ? inv.Code : _session is null ? "none" : "screen";
        picker.SuggestedFileName = $"kino-diagnostics-{code}-{DateTime.Now:yyyyMMdd-HHmmss}";
        WinRT.Interop.InitializeWithWindow.Initialize(picker, _hwnd);
        var file = await picker.PickSaveFileAsync();
        if (file is null) return;
        string role = _session is null ? "not in a screen" : _session.IsHost ? "host" : _session.IsTimelineAuthority ? "acting host" : "viewer";
        string[] header =
        [
            $"Kino for Windows {Kino.Core.Updates.CurrentVersion} ({System.Runtime.InteropServices.RuntimeInformation.OSDescription})",
            $"WebView2 Runtime {YouTubePlayer.RuntimeVersion() ?? "not installed"}",
            $"screen {(_session is null ? "-" : code)} · theatre {_sessionTheatre?.Name ?? "-"} · me {_session?.Self?.Id[..Math.Min(6, _session.Self.Id.Length)] ?? "-"} ({role})",
            $"clock offset {_session?.Clock.Offset:0.0} ms · rtt {_session?.Clock.RttMs:0.0} ms · personal offset {_session?.Engine.PersonalOffsetMs:0} ms",
            $"log file {(Kino.Core.Log.FilePath is { } log ? AppLog.Display(log) : "none")} (this run; the last ten runs are in that folder)",
            "a crash inside WinUI itself (0xc000027b) leaves no Kino dump: Windows' LocalDumps for Kino.exe keeps one (README, \"Crash dumps\")",
        ];
        await Windows.Storage.FileIO.WriteTextAsync(file, Kino.Core.Diag.Text(header));
        Kino.Core.Log.Info("ui", "diagnostics saved");
        Kino.Core.Log.Flush(TimeSpan.FromMilliseconds(500));
        SettingsMessage.Text = Kino.Core.Log.FilePath is { } logFile
            ? $"Saved {Kino.Core.Diag.Count} entries to {file.Name}. Kino's log of this run is {Path.GetFileName(logFile)}, in {AppLog.Display(Path.GetDirectoryName(logFile)!)}."
            : $"Saved {Kino.Core.Diag.Count} entries to {file.Name}.";
        SettingsMessage.Visibility = Visibility.Visible;
    }

    /// <summary>The invite for this screen, only for <c>screen.invite</c> holders (C-6.11): nobody else is shown the code.</summary>
    private InviteLink? CurrentInvite() =>
        _session is { CanInvite: true, Code.Length: > 0 } s && _sessionTheatre is { } t ? new InviteLink(t.Id, s.Code) : null;

    /// <summary>Fills the page. Settings fields are reset only when asked, so a refresh doesn't wipe edits in progress.</summary>
    private void RenderScreenPage(bool resetFields)
    {
        if (_session is not { Screen: { } screen } s) return;

        // The invite part only with screen.invite (C-6.11, protocol §4.5); losing it hides the part (and its New code
        // confirmation) at once. The settings stay for everyone.
        bool invite = s.CanInvite;
        InvitePart.Visibility = invite ? Visibility.Visible : Visibility.Collapsed;
        if (!invite) _regenerateMenu?.Hide();
        bool listed = _sessionTheatre is { Id: not "custom" };
        InviteCodeText.Text = invite ? s.Code : "";
        InviteLinkText.Text = invite && listed ? CurrentInvite()!.WebLink : "";
        CopyInviteButton.IsEnabled = listed;
        InviteHint.Text = !listed ? "This theatre isn't in the directory, so share the code instead of a link."
            : screen.IsPrivate ? "Anyone with the link or code also needs the password."
            : "Anyone with the link or code can join.";

        bool canEdit = s.Can(Permissions.ScreenSettings);
        SettingsHint.Text = canEdit ? "Changes apply to everyone at once. Viewers already here keep their place."
                                    : "You can see the settings, but not change them.";
        SaveSettingsButton.Visibility = canEdit ? Visibility.Visible : Visibility.Collapsed;
        foreach (var c in new Control[] { SettingsNameBox, SettingsPrivateSwitch, SettingsMaxViewersBox, SettingsPasswordBox, SettingsHiddenBox, SettingsDevicesSwitch, SettingsAutoAdvanceSwitch, SettingsNowPlayingBox, SettingsBufferingSwitch, SettingsYouTubeQualityBox })
            c.IsEnabled = canEdit;
        // "Show what's playing in the lobby" only where the theatre has it (C-4.8).
        SettingsNowPlayingBox.Visibility = screen.ShowNowPlaying is null ? Visibility.Collapsed : Visibility.Visible;
        // "YouTube quality" only where the theatre has it (C-16.10, feature youtube.quality).
        SettingsYouTubeQualityBox.Visibility = screen.YoutubeQuality is null ? Visibility.Collapsed : Visibility.Visible;
        if (SettingsYouTubeQualityBox.Items.Count == 0)
            foreach (var (label, _) in Kino.Core.Media.YouTubeQuality.SettingOptions) SettingsYouTubeQualityBox.Items.Add(label);

        if (!resetFields) return;
        _settingsFilledFrom = screen;
        SettingsNameBox.Text = screen.Name;
        SettingsPrivateSwitch.IsOn = screen.IsPrivate;
        SettingsMaxViewersBox.Value = screen.MaxViewers;
        SettingsHiddenBox.IsChecked = screen.Hidden;
        SettingsDevicesSwitch.IsOn = screen.ShowDevices;
        SettingsAutoAdvanceSwitch.IsOn = screen.AutoAdvance;
        SettingsNowPlayingBox.IsChecked = screen.ShowNowPlaying == true;
        SettingsBufferingSwitch.IsOn = screen.BufferingPolicy == "wait";
        SettingsYouTubeQualityBox.SelectedIndex = Kino.Core.Media.YouTubeQuality.SettingIndex(screen.YoutubeQuality);
        SettingsPasswordBox.Password = "";
        OnSettingsPrivateToggled(this, new RoutedEventArgs());
    }

    private ScreenInfo? _settingsFilledFrom;

    /// <summary>
    /// The form still shows <paramref name="screen"/>: refilling it loses nothing. Compared against what the form was
    /// last filled with, and against the new values (after your own save the form already shows them).
    /// </summary>
    private bool SettingsFormShows(ScreenInfo? screen) =>
        screen is not null && SettingsPasswordBox.Password.Length == 0
        && SettingsNameBox.Text.Trim() == screen.Name
        && SettingsPrivateSwitch.IsOn == screen.IsPrivate
        && (double.IsNaN(SettingsMaxViewersBox.Value) || (int)Math.Round(SettingsMaxViewersBox.Value) == screen.MaxViewers)
        && (!screen.IsPrivate || (SettingsHiddenBox.IsChecked == true) == screen.Hidden)
        && SettingsDevicesSwitch.IsOn == screen.ShowDevices
        && SettingsAutoAdvanceSwitch.IsOn == screen.AutoAdvance
        && (screen.ShowNowPlaying is null || (SettingsNowPlayingBox.IsChecked == true) == screen.ShowNowPlaying)
        && SettingsBufferingSwitch.IsOn == (screen.BufferingPolicy == "wait")
        && (screen.YoutubeQuality is null || SettingsYouTubeQualityBox.SelectedIndex == Kino.Core.Media.YouTubeQuality.SettingIndex(screen.YoutubeQuality));

    /// <summary>A change from the theatre: refill the form unless the viewer is part-way through editing it.</summary>
    private void OnScreenSettingsChanged(ScreenInfo? next) =>
        RenderScreenPage(resetFields: SettingsFormShows(_settingsFilledFrom) || SettingsFormShows(next));

    private void OnSettingsPrivateToggled(object sender, RoutedEventArgs e)
    {
        if (SettingsPasswordBox is null) return; // XAML still initialising
        bool priv = SettingsPrivateSwitch.IsOn;
        SettingsPasswordBox.Visibility = SettingsHiddenBox.Visibility = priv ? Visibility.Visible : Visibility.Collapsed;
        SettingsPasswordBox.PlaceholderText = _session?.Screen?.IsPrivate == true ? "Leave empty to keep the current password" : "Required";
    }

    private async void OnSaveSettingsClick(object sender, RoutedEventArgs e)
    {
        if (_session is not { Screen: { } screen } s) return;
        SettingsMessage.Visibility = Visibility.Collapsed;

        string name = SettingsNameBox.Text.Trim();
        bool priv = SettingsPrivateSwitch.IsOn;
        string password = SettingsPasswordBox.Password;
        if (name.Length == 0) { ShowActionError("The screen needs a name."); return; }
        if (priv && !screen.IsPrivate && password.Length == 0) { ShowActionError("Set a password to make the screen private."); return; }
        int max = double.IsNaN(SettingsMaxViewersBox.Value) ? screen.MaxViewers : (int)Math.Clamp(Math.Round(SettingsMaxViewersBox.Value), 2, 25);
        // YouTube quality: sent only when changed, where the theatre has it (C-16.10).
        YouTubeQualityValue? quality = null;
        if (screen.YoutubeQuality is { } q && SettingsYouTubeQualityBox.SelectedIndex is int qi and >= 0 && qi < Kino.Core.Media.YouTubeQuality.SettingOptions.Count
            && qi != Kino.Core.Media.YouTubeQuality.SettingIndex(q))
            quality = Kino.Core.Media.YouTubeQuality.SettingOptions[qi].Value;

        await s.UpdateSettingsAsync(
            name: name == screen.Name ? null : name,
            isPrivate: priv == screen.IsPrivate && password.Length == 0 ? null : priv,
            password: priv ? password : null,
            hidden: priv ? SettingsHiddenBox.IsChecked == true : null,
            maxViewers: max == screen.MaxViewers ? null : max,
            showDevices: SettingsDevicesSwitch.IsOn == screen.ShowDevices ? null : SettingsDevicesSwitch.IsOn,
            showNowPlaying: screen.ShowNowPlaying is bool now && (SettingsNowPlayingBox.IsChecked == true) != now ? SettingsNowPlayingBox.IsChecked == true : null, // C-4.8: only when changed, where the theatre has it
            youtubeQuality: quality);
        if (SettingsAutoAdvanceSwitch.IsOn != screen.AutoAdvance) await s.SetAutoAdvanceAsync(SettingsAutoAdvanceSwitch.IsOn);
        if (SettingsBufferingSwitch.IsOn != (screen.BufferingPolicy == "wait")) await s.SetBufferingPolicyAsync(SettingsBufferingSwitch.IsOn);
        SettingsPasswordBox.Password = "";
    }

    private void OnCopyInviteClick(object sender, RoutedEventArgs e)
    {
        if (CurrentInvite() is not { } link) return;
        string text = _session?.Screen?.IsPrivate == true
            ? $"Join my screen on Kino: {link.WebLink} (code {link.Code}; ask me for the password)"
            : $"Join my screen on Kino: {link.WebLink} (code {link.Code})";
        CopyText(text);
        InviteHint.Text = "Invite copied.";
    }

    private void OnCopyCodeClick(object sender, RoutedEventArgs e)
    {
        if (_session is { CanInvite: true, Code.Length: > 0 } s) CopyText(s.Code);
    }

    private static void CopyText(string text)
    {
        var data = new DataPackage();
        data.SetText(text);
        Clipboard.SetContent(data);
    }

    private MenuFlyout? _regenerateMenu;

    private void OnRegenerateCodeClick(object sender, RoutedEventArgs e)
    {
        if (_session is not { CanInvite: true } s) return;
        var menu = new MenuFlyout();
        var yes = new MenuFlyoutItem { Text = "Make a new code (the old code and links stop working)" };
        yes.Click += async (_, _) => { if (s.CanInvite) await s.RegenerateCodeAsync(); };
        menu.Items.Add(yes);
        _regenerateMenu = menu;
        ShowMenu(menu, "new invite code", RegenerateCodeButton);
    }

    // ---- Invite links and later launches ---------------------------------------------------------

    /// <summary>Joins from an invite: looks on the named theatre first, then everywhere.</summary>
    private async Task JoinInviteAsync(InviteLink link)
    {
        if (_network is null) { ShowJoinMessage("The theatre list is still loading."); return; }
        if (_session is not null && _session.Code == link.Code && _sessionTheatre?.Id == link.TheatreId)
        {
            ShowPage(Page.Video); // already there
            return;
        }

        var theatre = _network.Theatres.FirstOrDefault(t => t.Id == link.TheatreId);
        if (theatre is null)
        {
            await JoinByCodeAsync(link.Code); // a theatre we don't know (e.g. an older list): try them all
            return;
        }
        try
        {
            var api = _network.Api(theatre);
            var screen = await api.ResolveAsync(link.Code);
            if (screen is null)
            {
                ShowJoinMessage($"That invite has expired: there's no screen {link.Code} on {theatre.Name}.");
                return;
            }
            await BeginJoinAsync(new ResolvedScreen(api, theatre, screen));
        }
        catch (Exception ex)
        {
            ShowJoinMessage(FriendlyError(ex));
        }
    }

    /// <summary>A second launch handed its arguments to this window (see <see cref="SingleInstance"/>).</summary>
    internal async void OnForwardedLaunch(LaunchOptions options)
    {
        if (!_startedUp)
        {
            _earlyLaunches.Add(options); // after the window's own file (FinishStartUp), so that one is the first
            return;
        }
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } p) p.Restore();
        Activate();
        SetForegroundWindow(_hwnd);

        if (options.Media is not null) OpenFromOutside(options.Media); // Open with (0.7.1): alone at once; a selection's others as a drop's
        if (options.Invite is not { } link) return;
        // In a screen the only way out is Leave (owner request 2026-12-12): an invite to another screen asks first, then
        // leaves and joins from the lobby (where a password or an error is shown).
        if (_session is { } current && !(current.Code == link.Code && _sessionTheatre?.Id == link.TheatreId))
        {
            string name = current.Screen?.Name is { Length: > 0 } n ? $"“{n}”" : "this screen";
            if (!await ConfirmAsync("Join another screen?", $"You're in {name}. Leave it and join the screen from the invite ({link.Code})?", "Leave and join"))
                return;
            if (_session == current) await LeaveSessionAsync(); // (unless it ended meanwhile)
            ShowLobby(true);
        }
        await JoinInviteAsync(link);
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hwnd);
}
