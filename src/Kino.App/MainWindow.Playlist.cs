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
        UpdateChatGifs(); // the chat's GIFs play only while it is in view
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
        if (_prefs.DropOwnLinksNotIn(s.ScreenId, s.Playlist.Select(i => i.Id))) _prefs.Save(_prefsFile); // removed items
        s.FileMismatch = s.CurrentItem is { IsLocal: true } cur && _mapping.TryGetValue(cur.Id, out var mine) && MediaMatch.Compare(cur, mine) == MatchKind.Mismatch;
        RenderPlaylist();
        EnsureCurrentLoaded();
        OnTracksForEveryoneUpdate();
    }

    /// <summary>Loads the file (or link) for the screen's current item, if it isn't loaded already.</summary>
    private void EnsureCurrentLoaded()
    {
        if (_session is not { } s) return;
        if (_handover is { Adopted: false } h && h.Session == s) return; // Make it a screen: nothing loads before the hand-over maps its item
        var item = s.CurrentItem;
        if (item is null)
        {
            StopNativeYouTube();
            s.Engine.LoadedItemId = null;
            return;
        }
        if (item.IsYouTube)
        {
            EnsureYouTubeLoaded(s, item);
            return;
        }
        StopNativeYouTube();
        ShowYouTube(false);
        s.Engine.Settings = Kino.Core.Sync.SyncSettings.Default;

        // A link item plays this viewer's own link if they set one (owner request 2026-12-13); sync is the item's either way.
        string? source = item.IsLocal ? (_mapping.TryGetValue(item.Id, out var f) ? f.Path : null) : OwnLinkFor(item)?.Url ?? item.Url;
        // A Drive share link added by another app (or an older Kino) is its web page: play its direct download link (0.6.1).
        if (source is not null && !item.IsLocal && GoogleDrive.DirectLink(source) is { } direct)
        {
            Kino.Core.Log.Info("drive", $"item {item.Id} is a Drive share link: playing {Kino.Core.LogText.Url(direct)}");
            source = direct;
        }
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
                _tracksLoadedFor = null; // loaded (again): tracks for everyone apply once its tracks are known
                ApplyTracksOnLoad();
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
            SetButtonBusy(MatchFilesButton, "Matching…"); // a ring in the button while the files are read (0.6.1)
            try { await OfferFilesAsync(paths, addToPlaylist: false); }
            finally
            {
                SetButtonBusy(MatchFilesButton, null);
                MatchFilesButton.IsEnabled = true;
            }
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

    /// <summary>The item whose own link is being entered in the link row, or null when the row adds a link.</summary>
    private string? _ownLinkItemId;

    private void OnAddLinkClick(object sender, RoutedEventArgs e) => ShowLinkRow(null);

    /// <summary>The link row: "Add a link" (Add link, Open now), or, for <paramref name="ownFor"/>, your own link for that item.</summary>
    private void ShowLinkRow(Item? ownFor)
    {
        _ownLinkItemId = ownFor?.Id;
        LinkRowTitle.Text = ownFor is null ? "Add a link" : $"Your own link for “{ownFor.Name}”";
        LinkConfirmButton.Content = ownFor is null ? "Add link" : "Use this link";
        LinkOpenNowButton.Visibility = ownFor is null ? Visibility.Visible : Visibility.Collapsed;
        ToolTipService.SetToolTip(LinkBox, ownFor is null ? null : "Only you play this link for the item; everyone stays in step on the same item.");
        AddLinkRow.Visibility = Visibility.Visible;
        LinkBox.Text = "";
        LinkBox.Focus(FocusState.Programmatic);
    }

    private void OnAddLinkCancel(object sender, RoutedEventArgs e)
    {
        AddLinkRow.Visibility = Visibility.Collapsed;
        _ownLinkItemId = null;
    }

    private async void OnLinkKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter) await AddLinkAsync();
    }

    private async void OnAddLinkConfirm(object sender, RoutedEventArgs e) => await AddLinkAsync();

    /// <summary>"Open now" (C-13.10, as the web's link dialog): plays the link next, at once. Enter only ever adds.</summary>
    private async void OnOpenLinkNow(object sender, RoutedEventArgs e) => await AddLinkAsync(openNow: true);

    /// <summary>Add link and Open now show a ring and "Checking…" in the button pressed while the link is checked (0.6.1).</summary>
    private async Task AddLinkAsync(bool openNow = false)
    {
        var button = openNow ? LinkOpenNowButton : LinkConfirmButton;
        SetButtonBusy(button, "Checking…");
        LinkOpenNowButton.IsEnabled = LinkConfirmButton.IsEnabled = false;
        try { await AddLinkCoreAsync(openNow); }
        finally
        {
            SetButtonBusy(button, null);
            LinkOpenNowButton.IsEnabled = LinkConfirmButton.IsEnabled = true;
        }
    }

    private async Task AddLinkCoreAsync(bool openNow)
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
        if (_ownLinkItemId is { } ownId)
        {
            await UseOwnLinkAsync(s, ownId, uri);
            return;
        }
        ScreenSession.NewItem item;
        if (YouTube.VideoId(text) is { } videoId)
        {
            AddLinkRow.Visibility = Visibility.Collapsed;
            item = ScreenSession.NewItem.YouTube(videoId, await YouTubeTitleAsync(videoId));
        }
        else
        {
            if (await CheckLinkAsync(uri) is not var (url, name)) return; // why is in the status line; the row stays to fix it
            AddLinkRow.Visibility = Visibility.Collapsed;
            item = ScreenSession.NewItem.Link(url, name);
        }
        if (_session != s) return;
        // "Open now" (load) goes right after the current item and becomes current, paused at 0; Add appends.
        if (openNow) await s.LoadAsync(item);
        else await s.AddToPlaylistAsync([item]);
    }

    /// <summary>
    /// A direct link checked as Add link checks it: a Google Drive share link becomes its direct download link
    /// (<see cref="GoogleDrive"/>) and a Drive page that isn't the file says why; any other link is named by its server
    /// (<c>Content-Disposition</c>) or else its path or host (<see cref="LinkName"/>), and never refused here (libmpv tries
    /// it, and a link that doesn't play says why then). Null (with the reason in the status line) when it can't be used.
    /// </summary>
    private async Task<(string Url, string Name)?> CheckLinkAsync(Uri uri)
    {
        string link = uri.AbsoluteUri; // not ToString(): that unescapes some characters, so the link sent wasn't the one given
        if (GoogleDrive.IsFolder(link))
        {
            ShowPlaylistStatus(GoogleDrive.FolderText);
            return null;
        }
        ShowPlaylistStatus("Checking the link…");
        try
        {
            if (await GoogleDrive.ResolveAsync(Http, link, TimeSpan.FromSeconds(6)) is { } drive)
            {
                Kino.Core.Diag.Add("media", $"Google Drive link: {drive.Outcome}{(drive.Answer.FileName is null ? "" : ", named by the server")}");
                if (drive.Problem is { } problem)
                {
                    ShowPlaylistStatus(problem);
                    return null;
                }
                ShowPlaylistStatus(null);
                return (drive.Url, LinkName.For(drive.Url, drive.Answer.FileName ?? "Google Drive video"));
            }
            var answer = await LinkProbe.ProbeAsync(Http, link, TimeSpan.FromSeconds(4));
            Kino.Core.Diag.Add("media", $"link checked: {answer.Kind}{(answer.FileName is null ? "" : ", named by the server")}");
            ShowPlaylistStatus(null);
            return (link, LinkName.For(uri, answer.FileName));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            ShowPlaylistStatus(null);
            return (GoogleDrive.DirectLink(link) ?? link, LinkName.For(uri));
        }
    }

    /// <summary>
    /// A link opened from outside (the command line, Open with, another launch): checked and named as links added by hand
    /// are, then opened now (0.7.1, docs §13.9: as a file opened is; before, it was added at the end).
    /// </summary>
    private async Task AddOpenedLinkAsync(ScreenSession s, Uri uri)
    {
        if (await CheckLinkAsync(uri) is not var (url, name))
        {
            if (PlaylistStatus.Text is { Length: > 0 } why) Toast(why);
            return;
        }
        if (_session == s) await s.LoadAsync(ScreenSession.NewItem.Link(url, name));
    }

    // ---- Your own link for a link item (owner request 2026-12-13) -------------------------------------
    //
    // A link item plays the shared link for everyone; "Use my own link…" lets this viewer play another link for the same
    // item instead (a mirror, a copy in their own Drive), probed and named as Add link does. Only here: the item, its
    // place in the playlist and the sync are the screen's; only the source differs. Kept per screen and item in this
    // profile's prefs; "Use the shared link" goes back.

    /// <summary>This viewer's own link for an item in this screen, or null.</summary>
    private LocalPrefs.OwnLink? OwnLinkFor(Item item) =>
        _session is { } s && item is { IsLocal: false, IsYouTube: false } ? _prefs.OwnLinkOf(s.ScreenId, item.Id) : null;

    /// <summary>Opens the playlist with the link row for an item's own link.</summary>
    private void AskOwnLink(Item item)
    {
        if (_session is null) return;
        OpenSideTab(PlaylistTab, toggle: false);
        ShowLinkRow(item);
    }

    private async Task UseOwnLinkAsync(ScreenSession s, string itemId, Uri uri)
    {
        if (YouTube.VideoId(uri.AbsoluteUri) is not null)
        {
            ShowPlaylistStatus("A YouTube link can't stand in for a video link. Use a direct link to the video file.");
            return;
        }
        if (await CheckLinkAsync(uri) is not var (url, name) || _session != s) return;
        if (s.Playlist.FirstOrDefault(i => i.Id == itemId) is not { } item)
        {
            ShowPlaylistStatus("That item isn't on the playlist any more.");
            return;
        }
        AddLinkRow.Visibility = Visibility.Collapsed;
        _ownLinkItemId = null;
        SetOwnLink(item, new LocalPrefs.OwnLink(url, name));
        ShowPlaylistStatus($"You play “{name}” for this item. Everyone stays on the same item.");
    }

    /// <summary>Sets or clears (null) the own link, then reloads the item if it's the current one.</summary>
    private void SetOwnLink(Item item, LocalPrefs.OwnLink? link)
    {
        if (_session is not { } s) return;
        _prefs.SetOwnLink(s.ScreenId, item.Id, link);
        _prefs.Save(_prefsFile);
        Kino.Core.Diag.Add("media", link is null ? "own link cleared" : "own link set");
        if (s.CurrentItem?.Id == item.Id) ClearStickyToasts(); // an error about the other link no longer applies
        RenderPlaylist();
        EnsureCurrentLoaded();
    }

    /// <summary>For a link that didn't play: the notice's action, "Use my own link…" (or back to the shared one).</summary>
    private (string Label, Action Run)? OwnLinkAction()
    {
        if (_session is not { CurrentItem: { IsLocal: false, IsYouTube: false } item }) return null;
        return OwnLinkFor(item) is null
            ? ("Use my own link…", () => AskOwnLink(item))
            : ("Use the shared link", () => SetOwnLink(item, null));
    }

    // ---- The list ---------------------------------------------------------------------------------------

    private void RenderPlaylist()
    {
        if (_session is not { } s)
        {
            PlaylistList.ItemsSource = null;
            return;
        }
        bool reorder = s.Can(Permissions.PlaylistReorder), skip = s.Can(Permissions.PlaybackSkip), remove = s.Can(Permissions.PlaylistRemove);
        int count = s.Playlist.Count;
        var rows = new System.Collections.ObjectModel.ObservableCollection<PlaylistRow>(s.Playlist.Select((item, i) =>
        {
            bool current = item.Id == s.CurrentItem?.Id;
            return new PlaylistRow(item, i, current, _mapping.GetValueOrDefault(item.Id), OwnLinkFor(item),
                canPlay: skip && !current, canUp: reorder && i > 0, canDown: reorder && i < count - 1, canRemove: remove);
        }));
        PlaylistList.ItemsSource = rows; // observable, so ListView can reorder it by drag and drop
        UpdateRail(); // the item count on the bottom bar's Playlist tab
        PlaylistList.CanDragItems = PlaylistList.CanReorderItems = PlaylistList.AllowDrop = reorder;
        int warnings = rows.Count(r => r.Warn);
        PlaylistHeader.Text = s.Playlist.Count == 0 ? "Playlist (empty)"
            : warnings > 0 ? $"Playlist ({s.Playlist.Count}) · {warnings} need attention"
            : $"Playlist ({s.Playlist.Count})";
        UpdateSideTitle();

        bool addFiles = s.Can(Permissions.PlaylistAdd), addLink = s.Can(Permissions.PlaylistAddExternal);
        AddFilesButton.Visibility = AddFolderButton.Visibility = addFiles ? Visibility.Visible : Visibility.Collapsed;
        AddLinkButton.Visibility = addLink ? Visibility.Visible : Visibility.Collapsed;
        AddButton.Visibility = addFiles || addLink ? Visibility.Visible : Visibility.Collapsed;
        int index = s.Playlist.ToList().FindIndex(i => i.Id == s.CurrentItem?.Id);
        PreviousButton.IsEnabled = skip && index > 0;
        NextButton.IsEnabled = skip && index >= 0 && index < s.Playlist.Count - 1;
        UpdateMediaControls();
    }

    // ---- A row's quick actions (shown while the pointer is on it) -----------------------------------------

    private static FrameworkElement? RowActions(object sender) =>
        (sender as Panel)?.Children.OfType<FrameworkElement>().FirstOrDefault(c => (c.Tag as string) == "actions");

    private void OnPlaylistRowPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (RowActions(sender) is { } actions) actions.Visibility = Visibility.Visible;
    }

    private void OnPlaylistRowPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (RowActions(sender) is { } actions) actions.Visibility = Visibility.Collapsed;
    }

    private (ScreenSession Session, Item Item, int Index)? RowOf(object sender)
    {
        if (_session is not { } s || (sender as FrameworkElement)?.DataContext is not PlaylistRow row) return null;
        int index = s.Playlist.ToList().FindIndex(i => i.Id == row.Item.Id);
        return index < 0 ? null : (s, row.Item, index);
    }

    private async void OnRowPlayClick(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is var (s, item, _) && s.Can(Permissions.PlaybackSkip)) await s.PlayItemAsync(item.Id);
    }

    private async void OnRowUpClick(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is var (s, item, i) && i > 0 && s.Can(Permissions.PlaylistReorder)) await s.MoveItemAsync(item.Id, i - 1);
    }

    private async void OnRowDownClick(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is var (s, item, i) && i < s.Playlist.Count - 1 && s.Can(Permissions.PlaylistReorder)) await s.MoveItemAsync(item.Id, i + 1);
    }

    private async void OnRowRemoveClick(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is var (s, item, _) && s.Can(Permissions.PlaylistRemove)) await s.RemoveItemAsync(item.Id);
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
        else if (!item.IsYouTube)
        {
            // Your own link for a link item: only you play it (owner request 2026-12-13).
            Add(row.OwnLink is null ? "Use my own link…" : "Use a different link of my own…", () => { AskOwnLink(item); return Task.CompletedTask; });
            if (row.OwnLink is not null) Add("Use the shared link", () => { SetOwnLink(item, null); return Task.CompletedTask; });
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
        ShowMenu(menu, "playlist item", anchor);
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
