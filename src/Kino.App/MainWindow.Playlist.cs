using Kino.Core;
using Kino.Core.Media;
using Kino.Core.Protocol;
using Kino.Core.Sync;
using Kino.Player;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Storage.Pickers;
using Windows.System;

namespace Kino;

/// <summary>
/// The playlist (§13): adding items, mapping each local item to this viewer's own file (duration first, then name),
/// the mismatch indicator, and loading whichever file the screen's current item needs.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>Files this viewer has offered (added, opened or "match my files"). Paths never leave the device.</summary>
    private readonly List<LocalFile> _candidates = [];

    /// <summary>Item id → file. Manual picks win over automatic matches.</summary>
    private Dictionary<string, LocalFile> _mapping = [];
    private readonly Dictionary<string, LocalFile> _manual = [];

    private MediaProbe? _probe;
    private string? _loadedPath;   // file or URL currently in the player
    private string? _loadingPath;
    private string? _loadingItemId;

    // ---- Tabs ----------------------------------------------------------------------------------

    private void OnSideTabChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        var tab = sender.SelectedItem;
        ViewersSection.Visibility = tab == ViewersTab ? Visibility.Visible : Visibility.Collapsed;
        PlaylistSection.Visibility = tab == PlaylistTab ? Visibility.Visible : Visibility.Collapsed;
        ChatSection.Visibility = tab == ChatTab ? Visibility.Visible : Visibility.Collapsed;
        UpdateSideTitle();
        UpdateRail();
        if (tab == PlaylistTab) RenderPlaylist();
        if (tab == ChatTab) ClearUnread();
    }

    /// <summary>The panel title: the open tab, with its count ("Viewers (2)", "Playlist (3) · 1 need attention").</summary>
    private void UpdateSideTitle()
    {
        var tab = SideTabs.SelectedItem;
        SideTitle.Text = tab == PlaylistTab ? PlaylistHeader.Text : tab == ChatTab ? "Chat" : ViewersHeader.Text;
    }

    // ---- Session hooks ---------------------------------------------------------------------------

    private void AttachPlaylist(ScreenSession s)
    {
        s.Engine.RequireLoadedItem = true; // never drive the wrong file while the right one loads
        _manual.Clear();                   // item ids are per screen
        s.PlaylistChanged += _ => _ui.TryEnqueue(() => { if (_session == s) Remap(); });
        Remap();
    }

    /// <summary>Re-matches local items to candidate files, refreshes the list and loads the current item.</summary>
    private void Remap()
    {
        if (_session is not { } s) return;
        foreach (var id in _manual.Keys.Where(id => s.Playlist.All(i => i.Id != id)).ToList()) _manual.Remove(id);
        _mapping = MediaMatch.AutoMap(s.Playlist, _candidates, _manual);
        s.FileMismatch = s.CurrentItem is { IsLocal: true } cur && _mapping.TryGetValue(cur.Id, out var mine) && MediaMatch.Compare(cur, mine) == MatchKind.Mismatch;
        RenderPlaylist();
        EnsureCurrentLoaded();
    }

    /// <summary>Loads the file (or link) for the screen's current item, if it isn't loaded already.</summary>
    private void EnsureCurrentLoaded()
    {
        if (_session is not { } s) return;
        var item = s.CurrentItem;
        if (item is null)
        {
            s.Engine.LoadedItemId = null;
            return;
        }
        if (item.IsYouTube)
        {
            EnsureYouTubeLoaded(s, item);
            return;
        }
        ShowYouTube(false);
        s.Engine.Settings = Kino.Core.Sync.SyncSettings.Default;

        string? source = item.IsLocal ? (_mapping.TryGetValue(item.Id, out var f) ? f.Path : null) : item.Url;
        if (source is null)
        {
            s.Engine.LoadedItemId = null;
            _loadingItemId = null;
            return; // the overlay asks them to pick their file (NoFile zone)
        }
        if (_loadingItemId == item.Id && _loadingPath == source) return; // already on its way
        if (_loadingPath is null && _loadedPath == source && !double.IsNaN(_player.Duration))
        {
            s.Engine.LoadedItemId = item.Id; // already playing this file (e.g. opened before joining)
            _ = RunSubtitleHooksAsync();
            return;
        }

        Kino.Core.Diag.Add("media", $"load {item.Id} ({item.Kind}) — was loaded={(_loadedPath == source ? "same" : _loadedPath is null ? "none" : "other")} loading={(_loadingPath is null ? "no" : "yes")} duration={_player.Duration}");
        _loadingItemId = item.Id;
        _loadingPath = source;
        s.Engine.LoadedItemId = null;
        _loadedFileName = item.Name;
        _player.SetPaused(true);
        _player.Load(source);
    }

    /// <summary>The player finished opening a file: if it's the current item's, the engine may drive it now.</summary>
    private void OnPlayerFileLoaded()
    {
        if (_loadingPath is not null)
        {
            _loadedPath = _loadingPath;
            _loadingPath = null;
        }
        if (_loadedPath is { } path) OnFileReady(path);
        if (_session is { } s && _loadingItemId is { } id)
        {
            _loadingItemId = null;
            if (s.CurrentItem is { } cur && cur.Id == id)
            {
                s.Engine.LoadedItemId = id;
                _ = RunSubtitleHooksAsync();
                // A link added without a length: the host's player knows it now, so the screen can end it (C-14.3).
                if (cur.Kind == "url" && cur.Duration is null && s.IsTimelineAuthority && _player.Duration is > 0 and var d && double.IsFinite(d))
                    _ = s.SetItemDurationAsync(cur.Id, Math.Round(d, 3));
            }
            else EnsureCurrentLoaded(); // the current item changed while loading
        }
    }

    // ---- Adding and matching files -----------------------------------------------------------------

    private async Task<LocalFile> ProbeAsync(string path)
    {
        var known = _candidates.FirstOrDefault(c => string.Equals(c.Path, path, StringComparison.OrdinalIgnoreCase));
        if (known is not null) return known;
        _probe ??= new MediaProbe();
        var file = new LocalFile(path, await _probe.DurationAsync(path));
        _candidates.Add(file);
        return file;
    }

    /// <summary>
    /// Reads the files' durations, offers them for matching, and (if allowed and asked) adds them to the playlist.
    /// <paramref name="openNow"/>: a single file becomes the current item ("Open…").
    /// </summary>
    /// <returns>How many were added to the playlist (the rest were only matched, or nothing could be added).</returns>
    private async Task<int> OfferFilesAsync(IReadOnlyList<string> paths, bool addToPlaylist, bool openNow = false)
    {
        int added = 0;
        var s = _session;
        var ordered = paths.OrderBy(Path.GetFileName, MediaMatch.NaturalComparer).ToList();
        var files = new List<LocalFile>();
        for (int i = 0; i < ordered.Count; i++)
        {
            ShowPlaylistStatus(ordered.Count > 1 ? $"Reading {i + 1} of {ordered.Count}: {Path.GetFileName(ordered[i])}" : $"Reading {Path.GetFileName(ordered[i])}…");
            files.Add(await ProbeAsync(ordered[i]));
        }
        ShowPlaylistStatus(null);
        if (s is null || _session != s) return 0;

        if (addToPlaylist && s.Can(Permissions.PlaylistAdd))
        {
            // Don't add the same file twice: skip files that match an item already on the playlist.
            _mapping = MediaMatch.AutoMap(s.Playlist, _candidates, _manual);
            var mapped = MediaMatch.AlreadyOnPlaylist(s.Playlist, _mapping); // same name: matching by length alone isn't enough
            var fresh = files.Where(f => !mapped.Contains(f.Path)).ToList();
            if (openNow && fresh.Count == 1)
            {
                await s.LoadLocalAsync(fresh[0].Name, fresh[0].Duration);
                added = 1;
                if (_opt.AutoPlay) _ = AutoPlayAsync(s);
            }
            else if (fresh.Count > 0)
            {
                foreach (var chunk in fresh.Chunk(100))
                    await s.AddToPlaylistAsync(chunk.Select(f => ScreenSession.NewItem.Local(f.Name, f.Duration)));
                added = fresh.Count;
            }
        }
        Remap();
        return added;
    }

    /// <summary>Test hook (--autoplay): host starts playback once the item is in, then runs --seeks.</summary>
    private async Task AutoPlayAsync(ScreenSession s)
    {
        await Task.Delay(1500);
        if (_session != s) return;
        await s.PlayAsync();
        _ = RunScriptedSeeksAsync(s);
    }

    private async void OnAddFilesClick(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.VideosLibrary };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, _hwnd);
        var files = await picker.PickMultipleFilesAsync();
        if (files.Count > 0) await OfferFilesAsync(files.Select(f => f.Path).ToList(), addToPlaylist: true);
    }

    private async void OnAddFolderClick(object sender, RoutedEventArgs e)
    {
        if (await PickFolderMediaAsync() is { Count: > 0 } paths) await OfferFilesAsync(paths, addToPlaylist: true);
    }

    /// <summary>"Match my files": offer a folder of my copies for matching, without adding anything.</summary>
    private async void OnMatchFilesClick(object sender, RoutedEventArgs e)
    {
        if (await PickFolderMediaAsync() is { Count: > 0 } paths)
        {
            await OfferFilesAsync(paths, addToPlaylist: false);
            int matched = _session?.Playlist.Count(i => i.IsLocal && _mapping.ContainsKey(i.Id)) ?? 0;
            int local = _session?.Playlist.Count(i => i.IsLocal) ?? 0;
            ShowPlaylistStatus($"Matched {matched} of {local} items.");
        }
    }

    /// <summary>A folder's media files (top level only).</summary>
    private async Task<List<string>?> PickFolderMediaAsync()
    {
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.VideosLibrary };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, _hwnd);
        var folder = await picker.PickSingleFolderAsync();
        if (folder is null) return null;
        var paths = Directory.EnumerateFiles(folder.Path)
            .Where(p => MediaMatch.MediaExtensions.Contains(Path.GetExtension(p)))
            .ToList();
        if (paths.Count == 0) ShowPlaylistStatus("No media files in that folder.");
        return paths;
    }

    // ---- Links ---------------------------------------------------------------------------------------

    private void OnAddLinkClick(object sender, RoutedEventArgs e)
    {
        AddLinkRow.Visibility = Visibility.Visible;
        LinkBox.Text = "";
        LinkBox.Focus(FocusState.Programmatic);
    }

    private void OnAddLinkCancel(object sender, RoutedEventArgs e) => AddLinkRow.Visibility = Visibility.Collapsed;

    private async void OnLinkKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter) await AddLinkAsync();
    }

    private async void OnAddLinkConfirm(object sender, RoutedEventArgs e) => await AddLinkAsync();

    /// <summary>"Open now" (C-13.10, as the web's link dialog): plays the link next, at once. Enter only ever adds.</summary>
    private async void OnOpenLinkNow(object sender, RoutedEventArgs e) => await AddLinkAsync(openNow: true);

    private async Task AddLinkAsync(bool openNow = false)
    {
        if (_session is not { } s) return;
        string text = LinkBox.Text.Trim();
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            ShowPlaylistStatus("Enter a full https link: a YouTube video or a video file.");
            return;
        }
        if (uri.AbsoluteUri.Length > LinkName.TheatreMaxUrl)
        {
            ShowPlaylistStatus($"That link is too long (over {LinkName.TheatreMaxUrl} characters). Use a shorter link to the video.");
            return;
        }
        AddLinkRow.Visibility = Visibility.Collapsed;
        ScreenSession.NewItem item;
        if (YouTube.VideoId(text) is { } videoId)
        {
            item = ScreenSession.NewItem.YouTube(videoId, await YouTubeTitleAsync(videoId));
        }
        else
        {
            item = await LinkItemAsync(uri);
        }
        if (_session != s) return;
        // "Open now" (load) goes right after the current item and becomes current, paused at 0; Add appends.
        if (openNow) await s.LoadAsync(item);
        else await s.AddToPlaylistAsync([item]);
    }

    /// <summary>
    /// A direct link as a playlist item, named by its server (<c>Content-Disposition</c>, as Google Drive gives it) or else
    /// its path or host (<see cref="LinkName"/>). One request (<see cref="LinkProbe.ProbeAsync"/>, at most 4 s); offline,
    /// the path or host. Never refused here: libmpv tries it, and a link that doesn't play says why then.
    /// </summary>
    private async Task<ScreenSession.NewItem> LinkItemAsync(Uri uri)
    {
        ShowPlaylistStatus("Checking the link…");
        LinkAnswer answer;
        try { answer = await LinkProbe.ProbeAsync(Http, uri.AbsoluteUri, TimeSpan.FromSeconds(4)); }
        catch (Exception e) when (e is not OutOfMemoryException) { answer = new LinkAnswer(LinkKind.Unknown); }
        finally { ShowPlaylistStatus(null); }
        Kino.Core.Diag.Add("media", $"link added: {answer.Kind}{(answer.FileName is null ? "" : ", named by the server")}");
        // AbsoluteUri, not ToString(): that unescapes some characters (%20 becomes a space), so the link sent wasn't the one given.
        return ScreenSession.NewItem.Link(uri.AbsoluteUri, LinkName.For(uri, answer.FileName));
    }

    // ---- The list ---------------------------------------------------------------------------------------

    private void RenderPlaylist()
    {
        if (_session is not { } s)
        {
            PlaylistList.ItemsSource = null;
            return;
        }
        var rows = new System.Collections.ObjectModel.ObservableCollection<PlaylistRow>(s.Playlist.Select((item, i) =>
            new PlaylistRow(item, i, item.Id == s.CurrentItem?.Id, _mapping.GetValueOrDefault(item.Id))));
        PlaylistList.ItemsSource = rows; // observable, so ListView can reorder it by drag and drop
        UpdateRail(); // the item count on the bottom bar's Playlist tab
        bool reorder = s.Can(Permissions.PlaylistReorder);
        PlaylistList.CanDragItems = PlaylistList.CanReorderItems = PlaylistList.AllowDrop = reorder;
        int warnings = rows.Count(r => r.Warn);
        PlaylistHeader.Text = s.Playlist.Count == 0 ? "Playlist (empty)"
            : warnings > 0 ? $"Playlist ({s.Playlist.Count}) · {warnings} need attention"
            : $"Playlist ({s.Playlist.Count})";
        UpdateSideTitle();

        AddFilesButton.Visibility = AddFolderButton.Visibility = s.Can(Permissions.PlaylistAdd) ? Visibility.Visible : Visibility.Collapsed;
        AddLinkButton.Visibility = s.Can(Permissions.PlaylistAddExternal) ? Visibility.Visible : Visibility.Collapsed;
        bool skip = s.Can(Permissions.PlaybackSkip);
        int index = s.Playlist.ToList().FindIndex(i => i.Id == s.CurrentItem?.Id);
        PreviousButton.IsEnabled = skip && index > 0;
        NextButton.IsEnabled = skip && index >= 0 && index < s.Playlist.Count - 1;
        UpdateMediaControls();
    }

    // ---- Drag-and-drop reorder (§13.3, playlist.reorder) ---------------------------------------------

    private string? _draggedItemId;

    private void OnPlaylistDragStarting(object sender, DragItemsStartingEventArgs e) =>
        _draggedItemId = (e.Items.FirstOrDefault() as PlaylistRow)?.Item.Id;

    /// <summary>ListView has already moved the row locally; tell the theatre, whose playlist message then re-renders.</summary>
    private async void OnPlaylistDragCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        if (_session is not { } s || _draggedItemId is not { } id || PlaylistList.ItemsSource is not IList<PlaylistRow> rows) return;
        _draggedItemId = null;
        int to = rows.ToList().FindIndex(r => r.Item.Id == id);
        int from = s.Playlist.ToList().FindIndex(i => i.Id == id);
        if (to >= 0 && to != from) await s.MoveItemAsync(id, to);
        else RenderPlaylist();
    }

    private void ShowPlaylistStatus(string? text)
    {
        PlaylistStatus.Text = text ?? "";
        PlaylistStatus.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnPlaylistItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not PlaylistRow row || _session is not { } s) return;
        if (PlaylistList.ContainerFromItem(e.ClickedItem) is not FrameworkElement anchor) return;

        var item = row.Item;
        int index = s.Playlist.ToList().FindIndex(i => i.Id == item.Id);
        var menu = new MenuFlyout { ShouldConstrainToRootBounds = false };
        void Add(string text, Func<Task> action)
        {
            var mi = new MenuFlyoutItem { Text = text };
            mi.Click += async (_, _) => await action();
            menu.Items.Add(mi);
        }

        if (s.Can(Permissions.PlaybackSkip) && item.Id != s.CurrentItem?.Id) Add("Play now", () => s.PlayItemAsync(item.Id));
        if (item.IsLocal)
        {
            Add(row.MyFile is null ? "Choose my file…" : "Choose a different file…", () => ChooseFileForAsync(item));
            if (_manual.ContainsKey(item.Id)) Add("Use the automatic match", () => { _manual.Remove(item.Id); Remap(); return Task.CompletedTask; });
        }
        if (s.Can(Permissions.PlaylistReorder))
        {
            if (index > 0) Add("Move up", () => s.MoveItemAsync(item.Id, index - 1));
            if (index < s.Playlist.Count - 1) Add("Move down", () => s.MoveItemAsync(item.Id, index + 1));
        }
        if (s.Can(Permissions.PlaylistRemove))
        {
            if (menu.Items.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
            Add("Remove from playlist", () => s.RemoveItemAsync(item.Id));
        }
        if (menu.Items.Count == 0) menu.Items.Add(new MenuFlyoutItem { Text = "No actions available", IsEnabled = false });
        menu.ShowAt(anchor);
    }

    /// <summary>Manually map an item to a file (§13.4 step 3). A mismatch only warns; it never blocks.</summary>
    private async Task ChooseFileForAsync(Item item)
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.VideosLibrary };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, _hwnd);
        var picked = await picker.PickSingleFileAsync();
        if (picked is not null) await UseFileForAsync(item, picked.Path);
    }

    /// <summary>Makes a file your copy of an item (picked, or dropped on the window).</summary>
    private async Task UseFileForAsync(Item item, string path)
    {
        var file = await ProbeAsync(path);
        _manual[item.Id] = file;
        Remap();
        if (MediaMatch.Compare(item, file) == MatchKind.Mismatch)
            ShowPlaylistStatus($"⚠ {file.Name} isn't the same length as the host's file. It will play anyway, but may drift out of step.");
    }

    private async void OnPreviousClick(object sender, RoutedEventArgs e)
    {
        if (_session is { } s) await s.SkipAsync(next: false);
    }

    private async void OnNextClick(object sender, RoutedEventArgs e)
    {
        if (_session is { } s) await s.SkipAsync(next: true);
    }

    /// <summary>Overlay line for the current item (mismatch warning, missing file, waiting).</summary>
    private string? PlaylistOverlayHint(SyncZone zone)
    {
        if (_session is not { CurrentItem: { } item }) return null;
        if (zone == SyncZone.NoFile)
            return item.IsLocal && !_mapping.ContainsKey(item.Id) ? $"Pick your file for “{item.Name}” (Playlist tab), or drop it here" : $"Loading “{item.Name}”…";
        if (zone == SyncZone.Waiting) return "Your copy has ended. Waiting for the others…";
        if (item.IsLocal && _mapping.TryGetValue(item.Id, out var f) && MediaMatch.Compare(item, f) == MatchKind.Mismatch)
            return "⚠ Your file's length differs from the host's";
        return null;
    }
}
