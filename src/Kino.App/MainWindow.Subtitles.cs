using Kino.Core;
using Kino.Core.Media;
using Kino.Core.Net;
using Kino.Core.Protocol;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace Kino;

/// <summary>
/// Subtitles (§17): each viewer chooses, per item, off / an embedded track / any shared file / their own file.
/// Sharing uploads the file to the screen (needs <c>subtitles.share</c>). Timing and look are local only.
/// </summary>
public sealed partial class MainWindow
{
    private abstract record SubChoice;
    private sealed record SubOff : SubChoice;
    private sealed record SubEmbedded(int TrackId) : SubChoice;
    private sealed record SubShared(string Id) : SubChoice;
    private sealed record SubOwn(string Path) : SubChoice;

    /// <summary>One of a natively played YouTube video's caption tracks (1-based, in yt-dlp's list: the uploader's, then automatic).</summary>
    private sealed record SubCaption(int Index) : SubChoice;

    /// <summary>Per item (screen item id, or the file's prefs key when playing solo). Local only.</summary>
    private readonly Dictionary<string, SubChoice> _subChoices = [];
    private readonly Dictionary<string, string> _ownSubs = []; // item key → this viewer's own file
    private readonly List<SubChoice> _subOptions = [];
    private bool _fillingSubs;
    private bool _subsReady;

    private string? SubKey => _session?.CurrentItem?.Id ?? _viewKey;

    private void InitSubtitles()
    {
        foreach (var f in SubtitleStyle.Fonts) SubFontBox.Items.Add(f);
        foreach (var (label, _) in SubtitleStyle.Colours) SubColourBox.Items.Add(label);
        foreach (var (label, _) in SubtitleStyle.OutlineColours) SubOutlineColourBox.Items.Add(label);
        _subsReady = true;
    }

    /// <summary>Another track shown (or none): a picture track is sized by scale, text by its font size; the panel's options follow.</summary>
    private void OnSubtitleCodecChanged()
    {
        if (_closing) return;
        ApplySubStyle();
        if (SubtitlesFlyout.IsOpen) UpdateSubOptions();
    }

    /// <summary>The look and timing, with the shown track's kind (a picture track's size is libmpv's sub-scale).</summary>
    private void ApplySubStyle() => _player.ApplySubtitleStyle(_prefs.Subtitles, CurrentSubOffset, _player.PictureSubtitles);

    /// <summary>
    /// Only what applies now is enabled (owner request 2026-12-13, <see cref="SubtitleOptions"/>), with the reason under
    /// "Only on this PC": no subtitles shown, the timing and look are off; a picture track (PGS, VobSub) keeps its size,
    /// position and timing; YouTube has the whole panel off (its button is disabled).
    /// </summary>
    private void UpdateSubOptions()
    {
        bool showing = !_ytActive && _player.SubtitlesShown;
        bool picture = showing && _player.PictureSubtitles;
        var o = SubtitleOptions.For(_ytActive, showing, picture);
        SubPictureHint.Text = o.Reason ?? "";
        SubPictureHint.Visibility = o.Reason is null ? Visibility.Collapsed : Visibility.Visible;
        SubOffsetBox.IsEnabled = o.Timing && _viewKey is not null;
        SubFontBox.IsEnabled = SubColourBox.IsEnabled = SubOutlineSlider.IsEnabled = SubBackgroundSwitch.IsEnabled = o.Text;
        SubOutlineColourBox.IsEnabled = o.Text && !_prefs.Subtitles.Background; // the box replaces the outline
        SubBoxOpacitySlider.IsEnabled = o.Text && _prefs.Subtitles.Background;
        SubSizeSlider.IsEnabled = o.Size;
        SubPositionSlider.IsEnabled = o.Position;
        SubSizeSlider.Header = picture ? "Size (scales the pictures)" : "Size";
    }

    /// <summary>After a file loads: re-apply style, offset and this item's choice (external tracks vanish on reload).</summary>
    private async Task ApplySubtitlesAsync()
    {
        ApplySubStyle();
        if (SubKey is { } key && _subChoices.TryGetValue(key, out var choice)) await ApplyChoiceAsync(choice);
    }

    private double CurrentSubOffset => _viewKey is not null && _prefs.SubtitleOffsets.TryGetValue(_viewKey, out var ms) ? ms : 0;

    private async Task ApplyChoiceAsync(SubChoice choice)
    {
        try
        {
            StopChapterPicturesForLinks();
            _switchingTo = "subtitles";
            if (choice is SubOwn or SubShared) ShowSubStatus(LoadingSubsText); // until the track list has it (OnTracksChanged)
            switch (choice)
            {
                case SubOff: _player.SelectSubtitle(null); break;
                case SubEmbedded e: _player.SelectSubtitle(e.TrackId); break;
                case SubOwn o: _player.AddSubtitle(o.Path); break;
                case SubShared sh when await SharedSubtitleFileAsync(sh.Id) is { } path: _player.AddSubtitle(path); break;
                case SubCaption c: await ShowCaptionAsync(c.Index); break;
            }
            _syncLog?.WriteLine($"# subtitles: {choice} sid={_player.GetString("sid")}");
        }
        catch (Exception ex) when (ex is HttpRequestException or TheatreException or IOException or TaskCanceledException)
        {
            ShowSubStatus($"Couldn't load the subtitles: {FriendlyError(ex)}");
        }
    }

    /// <summary>Downloads a shared file once into a temp cache, keeping its extension for libmpv.</summary>
    private async Task<string?> SharedSubtitleFileAsync(string id)
    {
        if (_session is not { } s || s.Subs.FirstOrDefault(x => x.Id == id) is not { } meta) return null;
        string dir = Path.Combine(Path.GetTempPath(), "Kino", "subs", s.Code);
        string path = Path.Combine(dir, $"{meta.Id}.{meta.Format}");
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(dir);
            await File.WriteAllBytesAsync(path, await s.DownloadSubtitleAsync(meta));
        }
        return path;
    }

    // ---- Flyout ------------------------------------------------------------------------------------

    private void OnSubtitlesFlyoutOpening(object sender, object e)
    {
        FitFlyout(SubtitlesScroll, SubtitlesButton);
        _fillingSubs = true;
        if (!(SubStatus.Text.StartsWith(LoadingSubsText, StringComparison.Ordinal) && _switchingTo == "subtitles"))
            SubStatus.Visibility = Visibility.Collapsed;
        RefreshSubtitleChoices();
        BuildEveryonePart(SubEveryone, Kino.Core.Media.TrackKind.Subtitle);

        bool canShare = _session is { CurrentItem: not null } ss && ss.Can(Permissions.SubtitlesShare);
        ShareSubBox.Visibility = canShare ? Visibility.Visible : Visibility.Collapsed;
        UpdateUnshareButton();

        var st = _prefs.Subtitles.Clamped();
        SubOffsetBox.Value = CurrentSubOffset;
        SubFontBox.SelectedIndex = Math.Max(0, Array.IndexOf(SubtitleStyle.Fonts, st.Font));
        SubColourBox.SelectedIndex = Math.Max(0, Array.FindIndex(SubtitleStyle.Colours, x => x.Hex == st.Colour));
        SubOutlineColourBox.SelectedIndex = Math.Max(0, Array.FindIndex(SubtitleStyle.OutlineColours, x => x.Hex == st.OutlineColour));
        SubSizeSlider.Value = st.Size;
        SubOutlineSlider.Value = st.Outline;
        SubBackgroundSwitch.IsOn = st.Background;
        SubBoxOpacitySlider.Value = st.BackgroundOpacity * 100;
        SubPositionSlider.Value = st.Position;
        UpdateSubOptions();
        _fillingSubs = false;
    }

    private int _subCurrent = -1, _subShownTick = -1;
    private string? _subShown;

    /// <summary>
    /// The "Show" list as radio buttons (0.6.2, <see cref="TrackChoices"/>): Off, the file's own tracks, the files shared
    /// for this item, the file next to the video and your file, the one showing ticked (this PC's choice, else what libmpv
    /// shows by itself, else Off). The tick follows what shows, also while the panel is open; the buttons are built again only
    /// when the options changed. Only a click acts, and a click on the one already showing does nothing.
    /// </summary>
    private void RefreshSubtitleChoices()
    {
        var options = new List<SubChoice>();
        var labels = new List<string>();
        void Option(string label, SubChoice choice)
        {
            options.Add(choice);
            labels.Add(label);
        }
        Option("Off", new SubOff());
        var subTracks = _player.AllTracks.Where(t => t.Type == "sub").ToList();
        if (NativeYouTube && _ytInfo is { } yt)
        {
            // A natively played YouTube video's captions (0.7.0): fetched when chosen; off until then.
            for (int n = 0; n < yt.Captions.Count; n++) Option($"From YouTube: {yt.Captions[n].Title}", new SubCaption(n + 1));
        }
        else
            foreach (var t in subTracks.Where(t => !t.External))
                Option($"In the file: {t.Label}", new SubEmbedded(t.Id));
        if (_session is { CurrentItem: { } item } s)
            foreach (var sub in s.Subs.Where(x => x.ItemId == item.Id))
                Option($"Shared by {sub.FromName}: {sub.Name}", new SubShared(sub.Id));
        string? own = SubKey is { } key && _ownSubs.TryGetValue(key, out var o) ? o : null;
        // A same-named file beside the video (C-17.2): offered, never on by itself; once picked it is "Your file".
        if (NextToVideo() is { } beside && !string.Equals(beside, own, StringComparison.OrdinalIgnoreCase))
            Option($"Next to the video: {Path.GetFileName(beside)}", new SubOwn(beside));
        if (own is not null) Option($"Your file: {Path.GetFileName(own)}", new SubOwn(own));

        var chosen = SubKey is { } k && _subChoices.TryGetValue(k, out var c) ? c : null;
        // No choice yet: what libmpv shows by itself (e.g. a default embedded track), else Off.
        var shown = subTracks.FirstOrDefault(t => t.Selected && !t.External);
        int? caption = ShownCaption();
        int current = TrackChoices.Current(options, chosen, x => (shown is not null && x is SubEmbedded e && e.TrackId == shown.Id) || (caption is int ci && x is SubCaption sc && sc.Index == ci), fallback: 0);
        _subOptions.Clear();
        _subOptions.AddRange(options);
        _subCurrent = current;
        // A lock for everyone (0.7.0): only the allowed tracks (and Off if allowed); your own and shared files are locked too.
        var lockState = TrackPanelState(Kino.Core.Media.TrackKind.Subtitle);
        string? Locked(int i) => lockState.Allowed is { } set && !set.Allows(PickOf(options[i])) ? lockState.LockedTip : null;
        LoadSubButton.IsEnabled = lockState.Allowed is null;
        ToolTipService.SetToolTip(LoadSubButton, lockState.Allowed is null ? null : lockState.LockedTip);
        ShowRadioList(SubSourceChoice, "subtitle-source", labels, TrackChoices.Signature(options.Zip(labels, (x, l) => $"{x} {l}").Select((t, i) => $"{t} {Locked(i)}")),
            current, enabled: true, OnSubSourceClick, ref _subShown, ref _subShownTick, Locked);
    }

    private async void OnSubSourceClick(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: int i }) return;
        if (_fillingSubs || !_subsReady || SubKey is not { } key || !TrackChoices.ShouldApply(i, _subCurrent, _subOptions.Count))
        {
            // Nothing to do (already showing, or nothing to show it for): the tick goes back to what shows.
            _subShownTick = int.MinValue;
            RefreshSubtitleChoices();
            return;
        }
        var choice = _subOptions[i];
        Log.Info("use", $"subtitle choice: {SubChoiceLogName(choice)}");
        _subCurrent = _subShownTick = i; // the button the click ticked
        _subChoices[key] = choice;
        RecordOwnTrackPick(Kino.Core.Media.TrackKind.Subtitle, PickOf(choice));
        if (choice is SubOwn picked) _ownSubs[key] = picked.Path; // "Next to the video" becomes your file
        UpdateUnshareButton();
        await ApplyChoiceAsync(choice);
        UpdateSubOptions();
    }

    /// <summary>A subtitle choice for the log: its kind and track number or language, never a file or person's name.</summary>
    private string SubChoiceLogName(SubChoice choice) => choice switch
    {
        SubOff => "off",
        SubEmbedded e when _player.AllTracks.FirstOrDefault(t => t.Type == "sub" && t.Id == e.TrackId) is { } t => $"in the file, {TrackChoices.LogName(t)}",
        SubEmbedded e => $"in the file, sub track {e.TrackId}",
        SubShared => "a shared file",
        SubOwn => "a file of their own",
        SubCaption c => $"YouTube captions {c.Index}{(_ytInfo is { } yi && c.Index <= yi.Captions.Count ? $" ({yi.Captions[c.Index - 1].Lang})" : "")}",
        _ => "?",
    };

    /// <summary>The subtitle file named after the video in its folder (C-17.2), for a local file only.</summary>
    private string? NextToVideo()
    {
        if (_ytActive || _loadedPath is not { } path || path.Contains("://", StringComparison.Ordinal)) return null;
        if (_session is { } s && (s.CurrentItem is not { IsLocal: true } item || s.Engine.LoadedItemId != item.Id)) return null;
        return SubtitleFiles.FindNextTo(path);
    }

    /// <summary>The shared file chosen now, if this viewer may stop sharing it: their own, or with `subtitles.share` (C-17.7).</summary>
    private SubMeta? UnshareableSub()
    {
        int i = _subCurrent;
        if (_session is not { } s || i < 0 || i >= _subOptions.Count || _subOptions[i] is not SubShared sh) return null;
        var meta = s.Subs.FirstOrDefault(x => x.Id == sh.Id);
        return meta is not null && (meta.From == s.Self?.Id || s.Can(Permissions.SubtitlesShare)) ? meta : null;
    }

    private void UpdateUnshareButton() =>
        UnshareSubButton.Visibility = UnshareableSub() is null ? Visibility.Collapsed : Visibility.Visible;

    private async void OnUnshareSubClick(object sender, RoutedEventArgs e)
    {
        if (_session is not { } s || UnshareableSub() is not { } meta) return;
        await s.UnshareSubtitleAsync(meta.Id); // the theatre checks the rank; a refusal comes back as a notice
        ShowSubStatus($"Stopped sharing {meta.Name}.");
    }

    /// <summary>A shared file was removed: anyone showing it goes back to Off (C-17.7).</summary>
    private void DropRemovedSharedChoices()
    {
        if (_session is not { } s) return;
        foreach (var (key, choice) in _subChoices.ToList())
        {
            if (choice is not SubShared sh || s.Subs.Any(x => x.Id == sh.Id)) continue;
            _subChoices[key] = new SubOff();
            if (key == SubKey) _player.SelectSubtitle(null);
        }
    }

    private async void OnLoadSubtitleClick(object sender, RoutedEventArgs e)
    {
        if (SubKey is not { } key) { ShowSubStatus("Open a video first."); return; }
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.VideosLibrary };
        foreach (var ext in ScreenSession.SubtitleFormats) picker.FileTypeFilter.Add("." + ext);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, _hwnd);
        var file = await picker.PickSingleFileAsync();
        if (file is null) return;

        _ownSubs[key] = file.Path;
        _subChoices[key] = new SubOwn(file.Path);
        RecordOwnTrackPick(Kino.Core.Media.TrackKind.Subtitle, Kino.Core.Media.TrackPick.Other);
        await ApplyChoiceAsync(_subChoices[key]);

        if (ShareSubBox.IsChecked == true && _session is { CurrentItem: { } item } s)
        {
            try
            {
                ShowSubStatus("Sharing…");
                await s.ShareSubtitleAsync(item.Id, file.Path);
                ShowSubStatus($"Shared {file.Name} with everyone.");
            }
            catch (Exception ex) when (ex is HttpRequestException or TheatreException or IOException)
            {
                ShowSubStatus($"Couldn't share: {(ex is TheatreException { Status: 413 } ? "the file is over 1 MB compressed" : FriendlyError(ex))}");
            }
        }
        RefreshSubtitleChoices(); // the list now has "Your file", ticked
        UpdateUnshareButton();
    }

    private void OnSubOffsetChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_fillingSubs || !_subsReady || _viewKey is null || double.IsNaN(args.NewValue)) return;
        _prefs.SubtitleOffsets[_viewKey] = Math.Round(args.NewValue);
        if (args.NewValue == 0) _prefs.SubtitleOffsets.Remove(_viewKey);
        _prefs.Save(_prefsFile);
        ApplySubStyle();
    }

    private void OnSubStyleChanged(object sender, object e)
    {
        if (_fillingSubs || !_subsReady || _player is null) return;
        _prefs.Subtitles = new SubtitleStyle
        {
            Font = SubtitleStyle.Fonts[Math.Max(0, SubFontBox.SelectedIndex)],
            Colour = SubtitleStyle.Colours[Math.Max(0, SubColourBox.SelectedIndex)].Hex,
            OutlineColour = SubtitleStyle.OutlineColours[Math.Max(0, SubOutlineColourBox.SelectedIndex)].Hex, // C-17.11
            Size = SubSizeSlider.Value,
            Outline = SubOutlineSlider.Value,
            Background = SubBackgroundSwitch.IsOn,
            BackgroundOpacity = SubBoxOpacitySlider.Value / 100,
            Position = SubPositionSlider.Value,
        }.Clamped();
        _prefs.Save(_prefsFile);
        UpdateSubOptions();
        ApplySubStyle();
    }

    /// <summary>Test hooks (--sub, --sub-share, --sub-pick shared).</summary>
    private bool _subHookDone;

    private async Task RunSubtitleHooksAsync()
    {
        if (_subHookDone || _session is not { CurrentItem: { } item } s || s.Engine.LoadedItemId != item.Id) return;
        if (_opt.Sub is { } file)
        {
            _subHookDone = true;
            string path = Path.GetFullPath(file);
            _ownSubs[item.Id] = path;
            _subChoices[item.Id] = new SubOwn(path);
            await ApplyChoiceAsync(_subChoices[item.Id]);
            if (_opt.SubShare) await s.ShareSubtitleAsync(item.Id, path);
        }
        else if (_opt.SubPick == "shared" && s.Subs.FirstOrDefault(x => x.ItemId == item.Id) is { } shared)
        {
            _subHookDone = true;
            _subChoices[item.Id] = new SubShared(shared.Id);
            await ApplyChoiceAsync(_subChoices[item.Id]);
        }
    }

    private void ShowSubStatus(string text)
    {
        SubStatus.Text = text;
        SubStatus.Visibility = Visibility.Visible;
    }
}
