using Kino.Core;
using Kino.Core.Media;
using Kino.Core.Protocol;
using Kino.Core.Shell;
using Microsoft.UI.Xaml;

namespace Kino;

/// <summary>
/// Open with Kino (0.7.1, docs §13.9, C-13.23): files and links from outside (Explorer's Open with, the command line,
/// another launch handed over by <see cref="SingleInstance"/>), YouTube alone, and the portable copy's registration in
/// the home page's About. A file opened with Kino plays alone at once, with its resume position, a subtitle file of the
/// same name offered and every local option; in a screen it is opened as in-screen opening works
/// (<see cref="InScreenOpening"/>). Several files from one Explorer selection follow <see cref="OpenRequests"/>.
/// </summary>
public sealed partial class MainWindow
{
    private readonly OpenRequests _openRequests = new();

    /// <summary>The start-up file has been opened; launches handed over before that wait (so the window's own file is first).</summary>
    private bool _startedUp;
    private readonly List<LaunchOptions> _earlyLaunches = [];

    /// <summary>YouTube playing alone natively (0.7.1): yt-dlp's answer and the streams playing.</summary>
    private (YtInfo Info, YtChoice Choice)? _soloYt;
    private int _soloGeneration;

    /// <summary>The window is up and its own file (if any) is open: launches handed over meanwhile are handled now.</summary>
    private void FinishStartUp()
    {
        if (_opt.Media is { } media) OpenFromOutside(media);
        _startedUp = true;
        foreach (var early in _earlyLaunches) OnForwardedLaunch(early);
        _earlyLaunches.Clear();
    }

    /// <summary>A file or link from outside: alone it plays at once; in a screen, in-screen opening; a selection's others as a drop's.</summary>
    private void OpenFromOutside(string media)
    {
        var action = _openRequests.Next(DateTimeOffset.Now, _session is not null);
        Log.Info("open", $"{(LaunchOptions.IsLink(media) ? "a link" : "a file")} from outside: {action}");
        switch (action)
        {
            case OpenAction.PlayAlone:
            case OpenAction.OpenInScreen:
                OpenMedia(media);
                break;
            case OpenAction.Ignore:
                RemoveToasts(OpenRequests.IgnoredPrefix);
                Toast(OpenRequests.IgnoredText(_openRequests.Ignored, _loadedFileName ?? "the first file"));
                break;
            case OpenAction.AddToScreen when _session is { } s && !LaunchOptions.IsLink(media):
                _ = OfferFilesAsync([media], addToPlaylist: s.Can(Permissions.PlaylistAdd));
                break;
            default:
                OpenMedia(media);
                break;
        }
    }

    // ---- In a screen -----------------------------------------------------------------------------------------

    /// <summary>
    /// A file or link opened while in a screen: Open now with permission (a file already on the playlist is only matched);
    /// a file that is a copy of an item is matched; otherwise a notice says it can't play for everyone, with
    /// <b>Play alone instead</b>.
    /// </summary>
    private async Task OpenInScreenAsync(ScreenSession s, string media)
    {
        bool local = !LaunchOptions.IsLink(media);
        if (local)
        {
            bool canAdd = s.Can(Permissions.PlaylistAdd);
            await OfferFilesAsync([media], addToPlaylist: canAdd, openNow: canAdd);
            if (canAdd || _session != s) return;
            var matched = s.Playlist.FirstOrDefault(i => _mapping.TryGetValue(i.Id, out var f) && string.Equals(f.Path, media, StringComparison.OrdinalIgnoreCase));
            if (InScreenOpening.Decide(true, false, s.Can(Permissions.PlaylistAddExternal), matched is not null) == InScreenOpen.Matched)
                Toast($"Using {Path.GetFileName(media)} as your copy of {matched!.Name}.");
            else CantPlayForEveryone(Path.GetFileName(media), media, local);
            return;
        }
        if (InScreenOpening.Decide(false, s.Can(Permissions.PlaylistAdd), s.Can(Permissions.PlaylistAddExternal), false) != InScreenOpen.OpenNow)
        {
            CantPlayForEveryone(LinkName.For(media), media, local);
            return;
        }
        if (!Uri.TryCreate(media, UriKind.Absolute, out var uri)) return;
        if (YouTube.VideoId(media) is { } videoId)
        {
            var item = ScreenSession.NewItem.YouTube(videoId, await YouTubeTitleAsync(videoId));
            if (_session == s) await s.LoadAsync(item);
            return;
        }
        await AddOpenedLinkAsync(s, uri);
    }

    /// <summary>The notice: it can't be played for everyone here; <b>Play alone instead</b> leaves the screen and plays it.</summary>
    private void CantPlayForEveryone(string name, string media, bool local)
    {
        Log.Info("open", $"can't add the {(local ? "file" : "link")} opened: offered to play it alone");
        Toast(InScreenOpening.CantAddText(name, local), sticky: true,
              action: (InScreenOpening.PlayAloneInstead, () => _ = PlayAloneInsteadAsync(media)));
    }

    /// <summary>Leaves the screen (the host is asked first, as Leave asks) and plays it alone. Nothing is added anywhere.</summary>
    private async Task PlayAloneInsteadAsync(string media)
    {
        if (_session is { } s)
        {
            if (!await ConfirmLeaveAsync(s)) return;
            Log.Info("use", "play alone instead: leaving the screen");
            await LeaveSessionAsync();
        }
        OpenMedia(media);
    }

    // ---- YouTube alone (0.7.1) ------------------------------------------------------------------------------

    /// <summary>
    /// A YouTube link alone plays natively as a screen's YouTube item does (docs §15.6): yt-dlp reads it, the streams for
    /// this viewer's quality (no screen: their own choice, else 1080p) go to libmpv as one address. If it can't (yt-dlp
    /// missing, or the video can't be opened directly), the notice offers <b>Make it a screen</b> straight away, where
    /// YouTube's own player can play it (docs §13.9).
    /// </summary>
    private async Task PlayYouTubeAloneAsync(string videoId)
    {
        int generation = ++_soloGeneration;
        string key = YouTube.WatchUrl(videoId);
        _soloYt = null;
        _player.Unload();
        _loadedPath = key;
        _loadingPath = null;
        _loadedFileName = "YouTube video";
        _duration = 0;
        ClearStickyToasts();
        UpdateTitle();
        ShowLobby(false);
        if (_ytDlp.Unavailable() is { } missing)
        {
            CantPlayYouTubeAlone(videoId, missing);
            return;
        }
        YtInfo info;
        _ytExtracting = true;
        UpdateBusy();
        try
        {
            if (_ytInfos.TryGetValue(videoId, out var known) && DateTimeOffset.Now - known.At < YtInfoLife) info = known.Info;
            else
            {
                info = await Task.Run(() => _ytDlp.ExtractAsync(videoId));
                _ytInfos[videoId] = (info, DateTimeOffset.Now);
            }
        }
        catch (YtException e)
        {
            if (generation == _soloGeneration && _session is null) CantPlayYouTubeAlone(videoId, e.Reason);
            return;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Log.Exception("youtube", e, "yt-dlp couldn't be run (alone)", LogLevel.Warn);
            if (generation == _soloGeneration && _session is null) CantPlayYouTubeAlone(videoId, "yt-dlp didn't start");
            return;
        }
        finally
        {
            if (generation == _soloGeneration)
            {
                _ytExtracting = false;
                UpdateBusy();
            }
        }
        if (generation != _soloGeneration || _session is not null || _loadedPath != key) return; // something else opened since
        var (cap, source) = YouTubeCap();
        YtChoice choice;
        try { choice = YtStreams.Choose(info, cap); }
        catch (YtException e)
        {
            CantPlayYouTubeAlone(videoId, e.Reason);
            return;
        }
        var (address, aid) = YtStreams.Edl(info, choice);
        _soloYt = (info, choice);
        _loadedFileName = info.Title is { Length: > 0 } title ? title : $"YouTube video {videoId}";
        string shown = $"YouTube {choice.Video.Height}p {choice.Video.VCodec} alone, {YtStreams.LogText(address)}";
        Log.Info("youtube", $"alone: native, cap {cap} ({source}), {shown}");
        _player.Load(address, YtStreams.LoadOptions(info, aid, null, ChaptersFileFor(info)), shown);
        _player.SetPaused(false);
        UpdateTitle();
    }

    /// <summary>It can't play alone here: nothing stays loaded, and the notice offers a screen (YouTube's own player plays it there).</summary>
    private void CantPlayYouTubeAlone(string videoId, string reason)
    {
        Log.Warn("youtube", $"alone: can't play natively ({reason}): offered to make it a screen");
        _soloYt = null;
        _loadedPath = null;
        _loadedFileName = null;
        _ytExtracting = false;
        UpdateBusy();
        UpdateTitle();
        Toast($"This YouTube video can't play alone here ({reason}). Make it a screen to watch it in YouTube's own player; it can be just you.",
              sticky: true, action: ("Make it a screen", () => _ = OfferYouTubeScreenAsync(videoId)));
    }

    private async Task OfferYouTubeScreenAsync(string videoId)
    {
        string title = await YouTubeTitleAsync(videoId);
        if (_session is null) OpenMakeScreenDialog(SoloSource.YouTube(videoId, title, null));
    }

    // ---- The portable copy's registration (About) -------------------------------------------------------------

    private readonly WindowsUserRegistry _registry = new();

    /// <summary>What Undo does after Register or Remove: put back what was there before.</summary>
    private Action? _openWithUndo;

    /// <summary>The portable copy shows Open with in About; an installed Kino is registered by its installer.</summary>
    private void InitOpenWith()
    {
        if (!KinoPaths.IsPortable || Environment.ProcessPath is null) return;
        OpenWithPanel.Visibility = Visibility.Visible;
        RenderOpenWith(null);
    }

    private void RenderOpenWith(string? done)
    {
        if (Environment.ProcessPath is not { } exe) return;
        var state = OpenWithRegistration.StateFor(_registry, exe, File.Exists);
        var (text, button) = OpenWithRegistration.Describe(state, OpenWithRegistration.RegisteredExe(_registry));
        OpenWithText.Text = done is null ? text : $"{done} {text}";
        OpenWithButton.Content = button;
        OpenWithButton.Visibility = button is null ? Visibility.Collapsed : Visibility.Visible;
        OpenWithUndoButton.Visibility = _openWithUndo is null ? Visibility.Collapsed : Visibility.Visible;
        DefaultAppsLink.Visibility = state == OpenWithState.ThisCopy ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnOpenWithClick(object sender, RoutedEventArgs e)
    {
        if (Environment.ProcessPath is not { } exe) return;
        string? before = OpenWithRegistration.RegisteredExe(_registry);
        bool remove = OpenWithRegistration.StateFor(_registry, exe, File.Exists) == OpenWithState.ThisCopy;
        Log.Info("use", remove ? "open with: remove the registration" : $"open with: register this copy{(before is null ? "" : " (instead of another)")}");
        ChangeOpenWith(
            remove ? () => OpenWithRegistration.Unregister(_registry) : () => OpenWithRegistration.Register(_registry, exe),
            undo: before is null ? () => OpenWithRegistration.Unregister(_registry) : () => OpenWithRegistration.Register(_registry, before),
            done: remove ? "Removed." : "Registered.");
    }

    private void OnOpenWithUndoClick(object sender, RoutedEventArgs e)
    {
        if (_openWithUndo is not { } undo) return;
        Log.Info("use", "open with: undo");
        _openWithUndo = null;
        ChangeOpenWith(undo, undo: null, done: "Undone.");
    }

    /// <summary>Changes the registration, tells Explorer, and says what changed; Windows refusing it is said in plain words.</summary>
    private void ChangeOpenWith(Action change, Action? undo, string done)
    {
        try
        {
            change();
            _openWithUndo = undo;
            WindowsUserRegistry.NotifyShell();
            RenderOpenWith(done);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            Log.Exception("openwith", ex, "the registration couldn't be changed", LogLevel.Warn);
            _openWithUndo = null;
            RenderOpenWith($"Windows didn't let Kino change it ({ex.Message}).");
        }
    }

    /// <summary>Settings → Default apps, on Kino's own page where Windows has one.</summary>
    private async void OnDefaultAppsClick(object sender, RoutedEventArgs e)
    {
        try { await Windows.System.Launcher.LaunchUriAsync(new Uri($"ms-settings:defaultapps?registeredAppUser={OpenWithRegistration.ApplicationName}")); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Log.Warn("openwith", $"Default apps didn't open ({ex.GetType().Name})"); }
    }
}
