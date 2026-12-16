using Kino.Core;
using Kino.Core.Media;
using Kino.Core.Protocol;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Kino;

/// <summary>
/// Tracks for everyone (0.7.0; feature <c>tracks.control</c>, docs §13.8, Reference-Subtitles-View-and-Storage §3.4,
/// C-12.17 and C-12.19): the host's default track and lock applied when an item loads and again on a higher revision
/// (<see cref="TrackPolicy"/>, matched by <see cref="TrackMatch"/>), the lock disabling other tracks in the Audio and
/// Subtitles panels, what is set shown under the track lists, and for <c>tracks.control</c> holders a "For everyone" part
/// that sends <c>item.tracks</c>. For local files, links and natively played YouTube; YouTube's own player only shows it.
/// The 0.6.2 rule stays: the panels tick what plays and only a click acts.
/// </summary>
public sealed partial class MainWindow
{
    private readonly TrackPolicy _trackPolicy = new();
    private string? _tracksLoadedFor;   // the item whose tracks the policy has seen loaded
    private readonly Dictionary<(string Item, TrackKind Kind), long> _tracksSent = []; // own item.tracks, Environment.TickCount64
    private (TrackKind Kind, long At)? _lastTracksSend;
    private readonly Dictionary<TrackKind, string> _tracksError = [];

    private bool TracksFeature => _session?.Supports(ProtocolInfo.Features.TracksControl) == true;

    /// <summary>Holders of tracks.control aren't held by a lock on their own device (docs §13.8).</summary>
    private bool TracksExempt => _session?.Can(Permissions.TracksControl) == true;

    /// <summary>The screen's current item, once its file (or stream) is the one loaded here.</summary>
    private Item? LoadedScreenItem => _session is { CurrentItem: { } item } s && s.Engine.LoadedItemId == item.Id ? item : null;

    private static TrackPart? PartOf(Item? item, TrackKind kind) => kind == TrackKind.Audio ? item?.Tracks?.Audio : item?.Tracks?.Subtitle;

    /// <summary>libmpv's tracks of a type that come with the video (not a subtitle file someone added), in libmpv's order.</summary>
    private List<MediaTrack> WithVideo(string type) => [.. _player.AllTracks.Where(t => t.Type == type && !t.External).OrderBy(t => t.Id)];

    /// <summary>
    /// This device's tracks of a kind that come with the video, described as they are sent: a file's or link's tracks from
    /// libmpv; for native YouTube, its audio languages (libmpv's tracks of the edl:// address) and its captions (yt-dlp's
    /// list), by YouTube's language code and name only.
    /// </summary>
    private IReadOnlyList<TrackRef> KnownTracks(TrackKind kind)
    {
        bool yt = NativeYouTube;
        if (kind == TrackKind.Subtitle && yt && _ytInfo is { } info)
            return [.. info.Captions.Select((c, i) => TrackMatch.Describe(i + 1, kind, c.Lang, c.Title, null, null, null, codecAndChannels: false))];
        var list = WithVideo(kind == TrackKind.Audio ? "audio" : "sub");
        return [.. list.Select((t, i) => TrackMatch.Describe(i + 1, kind, t.Lang, t.Title, t.Codec, t.Channels, t.Forced, codecAndChannels: !yt))];
    }

    /// <summary>The audio track's label in the Audio panel: libmpv's for files, YouTube's name and language for YouTube.</summary>
    private string AudioLabel(MediaTrack t)
    {
        if (!NativeYouTube || t.External) return t.Label;
        int i = WithVideo("audio").FindIndex(x => x.Id == t.Id);
        return TrackMatch.Label(TrackMatch.Describe(i + 1, TrackKind.Audio, t.Lang, t.Title, null, null, null, codecAndChannels: false));
    }

    /// <summary>What plays now of a kind, as a pick: a track by its index, Off, or (subtitles) a file that doesn't come with the video.</summary>
    private TrackPick CurrentPick(TrackKind kind)
    {
        if (kind == TrackKind.Audio)
        {
            int i = WithVideo("audio").FindIndex(t => t.Selected);
            return i >= 0 ? TrackPick.Track(i + 1) : TrackPick.Other;
        }
        var chosen = SubKey is { } key && _subChoices.TryGetValue(key, out var c) ? c : null;
        return chosen switch
        {
            SubOff => TrackPick.Off,
            SubCaption cap => TrackPick.Track(cap.Index),
            SubEmbedded e => WithVideo("sub").FindIndex(t => t.Id == e.TrackId) is int i and >= 0 ? TrackPick.Track(i + 1) : TrackPick.Other,
            SubShared or SubOwn => TrackPick.Other,
            _ => NativeYouTube ? (ShownCaption() is int sc ? TrackPick.Track(sc) : TrackPick.Off)
                : WithVideo("sub").FindIndex(t => t.Selected) is int j and >= 0 ? TrackPick.Track(j + 1) : TrackPick.Off,
        };
    }

    /// <summary>The pick of a subtitle option in the Subtitles panel (Other for files that don't come with the video).</summary>
    private TrackPick PickOf(SubChoice choice) => choice switch
    {
        SubOff => TrackPick.Off,
        SubCaption c => TrackPick.Track(c.Index),
        SubEmbedded e => WithVideo("sub").FindIndex(t => t.Id == e.TrackId) is int i and >= 0 ? TrackPick.Track(i + 1) : TrackPick.Other,
        _ => TrackPick.Other,
    };

    /// <summary>Selects a pick for tracks for everyone (not the viewer's own pick): the panels follow what plays.</summary>
    private void ApplyTrackPick(TrackKind kind, TrackPick pick, string why)
    {
        Log.Info("tracks", $"{(kind == TrackKind.Audio ? "audio" : "subtitles")}: {pick} ({why})");
        if (kind == TrackKind.Audio)
        {
            var audio = WithVideo("audio");
            if (pick.IsOff || pick.IsOther || pick.Index < 1 || pick.Index > audio.Count) return;
            var t = audio[pick.Index - 1];
            _reapplyAudio = false; // this is the item's track now; the viewer's earlier one isn't put back
            if (t.Selected) return; // already playing: never picked again (0.6.2)
            SelectAudioTrack(t.Id);
            return;
        }
        if (SubKey is not { } key) return;
        SubChoice? choice = pick.IsOff ? new SubOff()
            : pick.IsOther ? null
            : NativeYouTube ? new SubCaption(pick.Index)
            : WithVideo("sub") is var subs && pick.Index <= subs.Count ? new SubEmbedded(subs[pick.Index - 1].Id) : null;
        if (choice is null) return;
        if (_subChoices.TryGetValue(key, out var had) && had == choice && CurrentPick(TrackKind.Subtitle) == pick) return;
        _subChoices[key] = choice;
        _ = ApplyChoiceAsync(choice);
    }

    /// <summary>The viewer picked a track themselves: the policy keeps it under the revision applied now.</summary>
    private void RecordOwnTrackPick(TrackKind kind, TrackPick pick)
    {
        if (LoadedScreenItem is { } item) _trackPolicy.RecordOwnPick(item.Id, kind, pick);
    }

    // ---- Applying -------------------------------------------------------------------------------------------

    /// <summary>The loaded item's tracks are known: its parts apply instead of the automatic choice (once per load).</summary>
    private void ApplyTracksOnLoad()
    {
        if (!TracksFeature || _ytActive || LoadedScreenItem is not { } item || _tracksLoadedFor == item.Id) return;
        if (_player.AllTracks.Count == 0) return; // not known yet: the track list follows the load
        _tracksLoadedFor = item.Id;
        foreach (var kind in new[] { TrackKind.Audio, TrackKind.Subtitle })
        {
            var d = _trackPolicy.OnItemLoaded(item.Id, kind, PartOf(item, kind), KnownTracks(kind), CurrentPick(kind), TracksExempt);
            if (d.Select is { } pick) ApplyTrackPick(kind, pick, $"for everyone, rev {PartOf(item, kind)?.Rev}");
            if (d.Note is { } note) Log.Info("tracks", note);
        }
        RefreshTrackPanels();
    }

    /// <summary>A playlist or item message: a part with a higher revision applies at once, with its notice; a cleared one frees.</summary>
    private void OnTracksForEveryoneUpdate()
    {
        if (_session is not { } s) return;
        if (TracksFeature && !_ytActive && LoadedScreenItem is { } loaded && _tracksLoadedFor == loaded.Id)
        {
            var item = s.Playlist.FirstOrDefault(i => i.Id == loaded.Id) is { } entry && (entry.Tracks?.Audio?.Rev ?? 0) + (entry.Tracks?.Subtitle?.Rev ?? 0) > (loaded.Tracks?.Audio?.Rev ?? 0) + (loaded.Tracks?.Subtitle?.Rev ?? 0)
                ? entry : loaded; // whichever message came last has the newer revision
            foreach (var kind in new[] { TrackKind.Audio, TrackKind.Subtitle })
            {
                var part = PartOf(item, kind);
                bool own = part is not null && part.By == s.DisplayName && _tracksSent.TryGetValue((item.Id, kind), out long at) && Environment.TickCount64 - at < 15_000;
                var d = _trackPolicy.OnUpdate(item.Id, kind, part, KnownTracks(kind), CurrentPick(kind), TracksExempt, own);
                if (d is null) continue;
                if (d.Select is { } pick) ApplyTrackPick(kind, pick, $"for everyone, rev {part?.Rev}");
                if (d.Notice is { } notice) Toast(notice);
                Log.Info("tracks", $"{(kind == TrackKind.Audio ? "audio" : "subtitles")} for everyone: {(part is null ? "cleared" : $"rev {part.Rev}")}{(own ? " (own change)" : "")}");
            }
        }
        RefreshTrackPanels();
    }

    // ---- Showing and setting it in the panels ---------------------------------------------------------------

    /// <summary>The lock that holds this viewer for a kind, or null (none, a holder of tracks.control, or it doesn't apply here).</summary>
    private TrackPolicy.PanelState TrackPanelState(TrackKind kind)
    {
        var item = _session?.CurrentItem;
        if (!TracksFeature || item is null) return new TrackPolicy.PanelState([], null, null);
        return TrackPolicy.Panel(PartOf(item, kind), _ytActive ? [] : KnownTracks(kind), TracksExempt);
    }

    /// <summary>The open panels' "for everyone" parts and locks follow a change.</summary>
    private void RefreshTrackPanels()
    {
        if (AudioFlyout.IsOpen)
        {
            if (!_ytActive) RefreshAudioTracks();
            BuildEveryonePart(AudioEveryone, TrackKind.Audio);
        }
        if (SubtitlesFlyout.IsOpen)
        {
            RefreshSubtitleChoices();
            BuildEveryonePart(SubEveryone, TrackKind.Subtitle);
        }
    }

    private readonly Dictionary<TrackKind, string> _everyoneShown = [];

    /// <summary>
    /// Under a track list: "For everyone: …", "Viewers may choose: …", a note when this copy lacks them, and for holders of
    /// tracks.control (feature listed, the item's tracks known here) the "For everyone" editor. Rebuilt only when what it
    /// shows changed, so an edit in progress isn't lost.
    /// </summary>
    private void BuildEveryonePart(StackPanel host, TrackKind kind)
    {
        var s = _session;
        var item = s?.CurrentItem;
        if (s is null || item is null || !TracksFeature)
        {
            host.Children.Clear();
            host.Visibility = Visibility.Collapsed;
            _everyoneShown.Remove(kind);
            return;
        }
        var part = PartOf(item, kind);
        var tracks = _ytActive ? [] : KnownTracks(kind);
        var state = TrackPolicy.Panel(part, tracks, TracksExempt);
        string? note = LoadedScreenItem is { } li ? _trackPolicy.Note(li.Id, kind) : null;
        bool canSet = TracksExempt && !_ytActive && LoadedScreenItem?.Id == item.Id && (kind == TrackKind.Subtitle || tracks.Count > 0);
        string? error = _tracksError.GetValueOrDefault(kind);
        string sig = $"{item.Id}|{part?.Rev}|{string.Join(";", tracks.Select(TrackMatch.Label))}|{note}|{canSet}|{error}|{_ytActive}|{string.Join("/", state.Lines)}";
        if (_everyoneShown.TryGetValue(kind, out var shown) && shown == sig && host.Children.Count > 0) return;
        _everyoneShown[kind] = sig;
        host.Children.Clear();

        var secondary = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
        foreach (string line in state.Lines)
            host.Children.Add(new TextBlock { Text = line, FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = secondary });
        if (_ytActive && part is not null)
            host.Children.Add(new TextBlock { Text = "YouTube's own player can't switch them for Kino.", FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = secondary });
        if (note is not null)
            host.Children.Add(new TextBlock { Text = note, FontSize = 12, TextWrapping = TextWrapping.Wrap });
        if (canSet) BuildEveryoneEditor(host, kind, item, part, tracks, error);
        host.Visibility = host.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>"For everyone": Default for everyone, Viewers may choose (Any track / Only these), Apply to everyone, Let everyone choose.</summary>
    private void BuildEveryoneEditor(StackPanel host, TrackKind kind, Item item, TrackPart? part, IReadOnlyList<TrackRef> tracks, string? error)
    {
        bool subs = kind == TrackKind.Subtitle;
        host.Children.Add(new TextBlock { Text = "For everyone", Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"], Margin = new Thickness(0, 6, 0, 0) });

        // Options: No default (default box only), each track, Off (subtitles).
        var options = new List<(string Label, TrackOption? Option)>();
        foreach (var t in tracks) options.Add((TrackMatch.Label(t), TrackOption.Of(t)));
        if (subs) options.Add(("Off", TrackOption.Off));
        int IndexOfMatch(TrackOption o) => TrackMatch.Match(o, tracks) is { } p ? (p.IsOff ? options.Count - 1 : p.Index - 1) : -1;

        // Radio buttons, not drop-downs (0.7.2): this panel is a windowed flyout over the video, and a ComboBox's list
        // opens in the main window, under the video's own window, so nothing could be chosen.
        string group = $"everyone-{(subs ? "sub" : "audio")}";
        var label = (Style)Application.Current.Resources["CaptionTextBlockStyle"];
        host.Children.Add(new TextBlock { Text = "Default for everyone", Style = label, Margin = new Thickness(0, 2, 0, 0) });
        int defaultAt = part?.Default is { } d && IndexOfMatch(d) is int di and >= 0 ? di + 1 : 0;
        var defaults = new List<RadioButton>();
        var defaultList = new StackPanel { Spacing = 0 };
        for (int i = 0; i <= options.Count; i++)
        {
            var r = new RadioButton { Content = i == 0 ? "No default" : options[i - 1].Label, GroupName = $"{group}-default", IsChecked = i == defaultAt };
            defaults.Add(r);
            defaultList.Children.Add(r);
        }
        host.Children.Add(defaultList);

        host.Children.Add(new TextBlock { Text = "Viewers may choose", Style = label, Margin = new Thickness(0, 4, 0, 0) });
        var anyTrack = new RadioButton { Content = "Any track", GroupName = $"{group}-lock", IsChecked = part?.Allowed is null };
        var onlyThese = new RadioButton { Content = "Only these", GroupName = $"{group}-lock", IsChecked = part?.Allowed is not null };
        var lockList = new StackPanel { Spacing = 0 };
        lockList.Children.Add(anyTrack);
        lockList.Children.Add(onlyThese);
        host.Children.Add(lockList);

        var checks = new StackPanel { Spacing = 0, Margin = new Thickness(28, 0, 0, 0), Visibility = onlyThese.IsChecked == true ? Visibility.Visible : Visibility.Collapsed };
        var allowedNow = new HashSet<int>((part?.Allowed ?? []).Select(IndexOfMatch).Where(i => i >= 0));
        var boxes = new List<CheckBox>();
        for (int i = 0; i < options.Count; i++)
        {
            var box = new CheckBox { Content = options[i].Label, IsChecked = allowedNow.Contains(i) };
            boxes.Add(box);
            checks.Children.Add(box);
        }
        host.Children.Add(checks);
        void ShowChecks() => checks.Visibility = onlyThese.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        anyTrack.Checked += (_, _) => ShowChecks();
        onlyThese.Checked += (_, _) => ShowChecks();

        var errorText = new TextBlock
        {
            Text = error ?? "",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"],
            Visibility = error is null ? Visibility.Collapsed : Visibility.Visible,
        };
        void ShowError(string? text)
        {
            if (text is null) _tracksError.Remove(kind); else _tracksError[kind] = text;
            errorText.Text = text ?? "";
            errorText.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        }

        var apply = new Button { Content = "Apply to everyone", Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        var free = new Button { Content = "Let everyone choose", IsEnabled = part is not null };
        apply.Click += async (_, _) =>
        {
            if (_session is not { } s || s.CurrentItem?.Id != item.Id) return;
            int def = defaults.FindIndex(r => r.IsChecked == true) - 1; // -1: no default
            bool only = onlyThese.IsChecked == true;
            var checkedIdx = Enumerable.Range(0, boxes.Count).Where(i => boxes[i].IsChecked == true).ToList();
            if (only && checkedIdx.Count == 0) { ShowError("Tick at least one track viewers may choose."); return; }
            if (only && def >= 0 && !checkedIdx.Contains(def)) { ShowError("The default must be one of the tracks viewers may choose."); return; }
            ShowError(null);
            var update = new ScreenSession.TracksPartUpdate(def >= 0 ? options[def].Option : null, only ? [.. checkedIdx.Select(i => options[i].Option!)] : null);
            if (update.IsClear) update = ScreenSession.TracksPartUpdate.Clear;
            Log.Info("use", $"tracks for everyone: {(subs ? "subtitles" : "audio")} default {(def >= 0 ? options[def].Option!.IsOff ? "off" : $"track {def + 1}" : "none")}, {(only ? $"{checkedIdx.Count} allowed" : "any")}");
            await SendTracksAsync(s, item, kind, update);
            if (def >= 0 && TrackMatch.Match(options[def].Option!, tracks) is { } pick) ApplyTrackPick(kind, pick, "set for everyone here"); // here too, at once
        };
        free.Click += async (_, _) =>
        {
            if (_session is not { } s || s.CurrentItem?.Id != item.Id) return;
            ShowError(null);
            Log.Info("use", $"tracks for everyone: {(subs ? "subtitles" : "audio")} cleared");
            await SendTracksAsync(s, item, kind, ScreenSession.TracksPartUpdate.Clear);
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(apply);
        row.Children.Add(free);
        host.Children.Add(row);
        host.Children.Add(errorText);
    }

    private async Task SendTracksAsync(ScreenSession s, Item item, TrackKind kind, ScreenSession.TracksPartUpdate update)
    {
        _tracksSent[(item.Id, kind)] = Environment.TickCount64;
        _lastTracksSend = (kind, Environment.TickCount64);
        await s.SetItemTracksAsync(item.Id, kind == TrackKind.Audio ? update : null, kind == TrackKind.Subtitle ? update : null);
    }

    /// <summary>
    /// A theatre error just after this viewer's item.tracks: shown in plain words under that part (and, if its panel is
    /// closed, as the usual notice). True when it was about tracks.
    /// </summary>
    private bool OnTracksError(ServerError err)
    {
        if (_lastTracksSend is not { } sent || Environment.TickCount64 - sent.At > 5000) return false;
        string m = err.Message ?? "";
        bool ours = err.Code switch
        {
            "bad_request" => m.Contains("audio", StringComparison.Ordinal) || m.Contains("subtitle", StringComparison.Ordinal) || m.Contains("track", StringComparison.Ordinal),
            "forbidden" => m.Contains(Permissions.TracksControl, StringComparison.Ordinal),
            "not_found" => m.Contains("item", StringComparison.Ordinal),
            "rate_limited" => true,
            _ => false,
        };
        if (!ours) return false;
        _lastTracksSend = null;
        string text = ErrorText.Describe(err.Code, err.Message);
        _tracksError[sent.Kind] = text;
        _everyoneShown.Remove(sent.Kind);
        var flyout = sent.Kind == TrackKind.Audio ? AudioFlyout : SubtitlesFlyout;
        if (flyout.IsOpen) RefreshTrackPanels();
        else ShowActionError(text);
        return true;
    }
}
