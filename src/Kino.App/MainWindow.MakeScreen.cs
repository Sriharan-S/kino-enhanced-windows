using Kino.Core;
using Kino.Core.Media;
using Kino.Core.Protocol;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Kino;

/// <summary>
/// Make it a screen (0.7.1, docs §13.9, C-13.24). While something plays alone, the top bar's <b>Make it a screen</b> opens
/// the Create card's fields as a dialog over the video (the fastest usable theatre unless another is picked; the name,
/// visibility and size of the last screen created). Creating a screen while something plays alone (here, or with the home
/// page's Create) starts it with that file, link or YouTube video as its first item, at the current position and in the
/// current play/pause state, and the player carries on without reloading: the same libmpv instance, subtitles and
/// options. The rules and their order are <see cref="SoloHandover"/>; a refusal or an unavailable theatre keeps it
/// playing alone, with the reason.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>A hand-over in progress: its screen, and whether its item has the player's file yet.</summary>
    private sealed class Handover(ScreenSession session)
    {
        public ScreenSession Session { get; } = session;
        public bool Adopted { get; set; }
    }

    private Handover? _handover;

    /// <summary>What the dialog makes a screen of when nothing plays alone (a YouTube link that can't play alone here).</summary>
    private SoloSource? _makeScreenSource;

    /// <summary>The top bar's button: while something plays alone (not in a screen, nothing in the way).</summary>
    private void UpdateMakeScreenButton()
    {
        var shown = _session is null && _loadedFileName is not null ? Visibility.Visible : Visibility.Collapsed;
        if (MakeScreenButton.Visibility != shown) MakeScreenButton.Visibility = shown;
    }

    /// <summary>The Create card starts with the last screen created (0.7.1): its name, visibility and size; never its password.</summary>
    private void InitCreateForm()
    {
        if (_prefs.LastScreenName is { Length: > 0 } name) ScreenNameBox.Text = name;
        PrivateSwitch.IsOn = _prefs.LastScreenPrivate;
        MaxViewersBox.Value = _prefs.LastMaxViewers ?? 10;
    }

    private void OnMakeScreenClick(object sender, RoutedEventArgs e)
    {
        Log.Info("use", "make it a screen");
        OpenMakeScreenDialog(null);
    }

    /// <summary>Opens the dialog; <paramref name="source"/> is what to start with when it isn't what plays alone.</summary>
    private void OpenMakeScreenDialog(SoloSource? source)
    {
        if (_session is not null || (source is null && _loadedFileName is null)) return;
        _makeScreenSource = source;
        string what = source?.Name ?? _loadedFileName ?? "it";
        MakeScreenIntro.Text = source is null
            ? $"A new screen starts with {what}, where it is now, and it keeps playing. Invite people with a code or a link."
            : $"A new screen starts with {what}. Invite people with a code or a link; it can be just you.";
        // The Create card's fields: the last screen's name and visibility, or what was typed there since.
        MakeNameBox.Text = ScreenNameBox.Text.Trim().Length > 0 ? ScreenNameBox.Text : _prefs.LastScreenName ?? "";
        MakePrivateSwitch.IsOn = PrivateSwitch.IsOn;
        MakeMaxViewersBox.Value = double.IsNaN(MaxViewersBox.Value) ? 10 : MaxViewersBox.Value;
        MakeHiddenBox.IsChecked = HideFromLobbyBox.IsChecked;
        MakePasswordBox.Password = "";
        MakeScreenMessage.Visibility = Visibility.Collapsed;
        if (_network is not null) RefreshTheatrePicker(_lastProbes);
        MakeTheatrePicker.SelectedIndex = MakeTheatrePicker.Items.Count > 0 ? 0 : -1; // the fastest usable theatre
        OnMakeScreenFormChanged(this, EventArgs.Empty);
        OpenDialog(DialogKind.Create, "Make it a screen");
        // Fresh pings, so "Fastest" is the fastest now (and an unavailable theatre says so before Create is pressed).
        if (_network is not null && DateTime.UtcNow - _probedAt > ProbeMaxAge) _ = ProbeTheatresAsync();
    }

    private void OnMakeScreenFormChanged(object sender, object e)
    {
        if (MakeScreenCreateButton is null) return; // XAML still initialising
        var priv = MakePrivateSwitch.IsOn ? Visibility.Visible : Visibility.Collapsed;
        MakePasswordBox.Visibility = MakeHiddenBox.Visibility = priv;
        MakeScreenCreateButton.IsEnabled = !_joinBusy && !_noTheatreUsable && _network is not null && MakeNameBox.Text.Trim().Length > 0
                                           && (!MakePrivateSwitch.IsOn || MakePasswordBox.Password.Length > 0);
        if (_noTheatreUsable)
        {
            MakeScreenMessage.Text = "No theatre is available right now; try again in a moment.";
            MakeScreenMessage.Visibility = Visibility.Visible;
        }
        else if (MakeScreenMessage.Text.StartsWith("No theatre is available", StringComparison.Ordinal)) MakeScreenMessage.Visibility = Visibility.Collapsed;
    }

    /// <summary>In the dialog; once it has closed (a failed hand-over leaves the screen, which closes dialogs), as a notice.</summary>
    private void ShowMakeScreenMessage(string text)
    {
        if (_dialog != DialogKind.Create)
        {
            Toast(text, sticky: true);
            return;
        }
        MakeScreenMessage.Text = text;
        MakeScreenMessage.Visibility = Visibility.Visible;
    }

    private void OnMakeNameKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter || !MakeScreenCreateButton.IsEnabled) return;
        e.Handled = true;
        OnMakeScreenCreateClick(MakeScreenCreateButton, new RoutedEventArgs());
    }

    private async void OnMakeScreenCreateClick(object sender, RoutedEventArgs e)
    {
        if (!MakeScreenCreateButton.IsEnabled) return;
        int max = double.IsNaN(MakeMaxViewersBox.Value) ? 10 : (int)Math.Clamp(Math.Round(MakeMaxViewersBox.Value), 2, 25);
        string name = MakeNameBox.Text.Trim();
        var req = MakePrivateSwitch.IsOn
            ? new CreateScreenRequest(name, "private", MakePasswordBox.Password, MakeHiddenBox.IsChecked == true, max)
            : new CreateScreenRequest(name, "public", MaxViewers: max);
        // The home page's Create card keeps the same choices.
        ScreenNameBox.Text = name;
        PrivateSwitch.IsOn = MakePrivateSwitch.IsOn;
        MaxViewersBox.Value = max;
        HideFromLobbyBox.IsChecked = MakeHiddenBox.IsChecked;

        MakeScreenMessage.Visibility = Visibility.Collapsed;
        Log.Info("lobby", $"make a {req.Visibility} screen of what plays alone");
        SetButtonBusy(MakeScreenCreateButton, "Creating…");
        bool created;
        try { created = await CreateScreenAsync(req, MakeTheatrePicker.SelectedIndex, ShowMakeScreenMessage, _makeScreenSource); }
        finally
        {
            SetButtonBusy(MakeScreenCreateButton, null);
            OnMakeScreenFormChanged(this, EventArgs.Empty);
        }
        if (!created) return;
        MakePasswordBox.Password = "";
        _makeScreenSource = null;
        if (_dialog == DialogKind.Create) CloseDialog();
    }

    /// <summary>What plays alone now, as a screen's first item (a file's length from its probe, as when it is added); null if nothing.</summary>
    private async Task<SoloSource?> SoloSourceAsync()
    {
        if (_session is not null || _loadedFileName is null || _loadedPath is not { } path || _loadingPath is not null) return null;
        double? length = double.IsFinite(_player.Duration) && _player.Duration > 0 ? _player.Duration : null;
        if (_soloYt is { } yt && path == YouTube.WatchUrl(yt.Info.Id)) return SoloSource.YouTube(yt.Info.Id, _loadedFileName, length ?? yt.Info.Duration);
        if (LaunchOptions.IsLink(path) && YouTube.VideoId(path) is { } videoId) return SoloSource.YouTube(videoId, _loadedFileName, length); // still being read
        if (LaunchOptions.IsLink(path)) return SoloSource.Link(path, _loadedFileName, length);
        var file = await ProbeAsync(path);
        return SoloSource.File(Path.GetFileName(path), file.Duration ?? length);
    }

    /// <summary>
    /// Hands what plays alone to the screen just created (its engine held), then lets the engine follow. Null when done; else
    /// why not, after leaving the screen again, with the player still playing alone.
    /// </summary>
    /// <param name="playing">False for a source that isn't in the player (a YouTube link that couldn't play alone): it starts from 0.</param>
    private async Task<string?> HandOverAsync(ScreenSession s, SoloSource source, bool playing)
    {
        var h = new Handover(s);
        _handover = h;
        string? refused = null;
        void OnError(ServerError err) => Volatile.Write(ref refused, ErrorText.Describe(err.Code, err.Message));
        s.Error += OnError;
        HandoverResult result;
        try
        {
            result = await SoloHandover.RunAsync(s, source,
                now: () => playing ? new SoloPosition(ReadPosition(), !_paused) : new SoloPosition(0, true),
                adopt: item => AdoptHandedOver(h, item, source, playing),
                refusal: () => Volatile.Read(ref refused));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Log.Exception("handover", e, "the hand-over failed", LogLevel.Warn);
            result = new HandoverResult(null, null, "the connection to the theatre failed", []);
        }
        finally
        {
            s.Error -= OnError;
            if (_handover == h) _handover = null;
        }
        // Only a hand-over that worked lets the engine follow; a failed one leaves with it still held, so not one tick can
        // pause or move the player before it plays on alone.
        if (result.Ok && _session == s) s.ReleasePlayback();
        Log.Info("handover", $"{source.Kind}: {string.Join(", ", result.Sent)}{(result.Ok ? $"; anchor {result.Anchor?.State} at {result.Anchor?.Position:0.000}" : $"; failed: {result.Problem}")}");
        if (_session != s) return result.Problem ?? "the screen closed";
        if (!result.Ok)
        {
            await LeaveSessionAsync(); // the player plays on alone (the engine never touched it)
            UpdateSessionChrome();
            return result.Problem;
        }
        if (_viewKey is { } key) _resumeAnswered = key; // it is where it was: no "Resume from" offer for it
        Remap();
        if (_opt.AutoPlay) _ = AutoPlayAsync(s);
        return null;
    }

    /// <summary>The player's position now (libmpv's, read once), else the last one it reported.</summary>
    private double ReadPosition()
    {
        double p = _player.GetPosition();
        return double.IsFinite(p) ? p : double.IsFinite(_player.LastPosition) ? _player.LastPosition : 0;
    }

    /// <summary>
    /// The screen's item is current: it is the file (or link, or YouTube video) playing alone. Mapped to it (a file by hand,
    /// so no other copy of the same length is picked), then <see cref="EnsureCurrentLoaded"/> adopts what the player has
    /// instead of loading it again.
    /// </summary>
    private void AdoptHandedOver(Handover h, Item item, SoloSource source, bool playing)
    {
        if (_session != h.Session) return;
        h.Adopted = true;
        if (playing && source.IsLocal && _loadedPath is { } path
            && _candidates.FirstOrDefault(c => string.Equals(c.Path, path, StringComparison.OrdinalIgnoreCase)) is { } file)
            _manual[item.Id] = file;
        if (playing && source.Kind == "youtube" && _soloYt is { } yt)
        {
            _ytInfo = yt.Info;
            _ytChoice = yt.Choice;
            _ytInfoItem = item.Id;
            _ytNative.Loading(item.Id, Environment.TickCount64);
            _ytNative.Picture(item.Id); // its picture is already showing
        }
        Remap();
        bool kept = h.Session.Engine.LoadedItemId == item.Id;
        Log.Info("handover", $"item {item.Id}: {(kept ? "the player's file carries on as it" : playing ? "not the player's file: loading it" : "loading it")}");
    }
}
