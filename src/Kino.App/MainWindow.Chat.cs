using System.Collections.ObjectModel;
using Kino.Core;
using Kino.Core.Chat;
using Kino.Core.Protocol;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Kino;

/// <summary>Chat, GIFs and reactions (§18).</summary>
public sealed partial class MainWindow
{
    private readonly ObservableCollection<ChatRow> _chatItems = [];
    private readonly KinoSettings _settings = KinoSettings.Load();
    private int _unread;
    private bool _gifsLoaded;

    private void AttachChat(ScreenSession s)
    {
        ChatList.ItemsSource = _chatItems;
        RebuildChat();
        BuildReactionBar();
        s.ChatReceived += m => _ui.TryEnqueue(() =>
        {
            if (_session != s) return;
            AppendChat(m, countUnread: true);
            PopChat(m);
        });
        s.ChatReset += () => _ui.TryEnqueue(() => { if (_session == s) RebuildChat(); });
        s.ReactionReceived += r => _ui.TryEnqueue(() => { if (_session == s) ShowReaction(r); });
        ReactionPopup.IsOpen = _page == Page.Video;
    }

    private void DetachChat()
    {
        _chatItems.Clear();
        _unread = 0;
        UpdateChatBadge();
        ReactionPopup.IsOpen = false;
        ReactionStack.Children.Clear();
        ChatPopStack.Children.Clear();
        ChatPopPopup.IsOpen = false;
        GifPicker.Visibility = Visibility.Collapsed;
        GifToggle.IsChecked = false;
    }

    private bool ChatVisible => SideColumn.Width.Value > 0 && SideTabs.SelectedItem == ChatTab;

    private void RebuildChat()
    {
        if (_session is not { } s) return;
        _chatItems.Clear();
        foreach (var m in s.Chat) AppendChat(m, countUnread: false);
        UpdateHiddenLine();
    }

    /// <summary>"N messages from people you hid", with Show them (C-18.10).</summary>
    private void UpdateHiddenLine()
    {
        int hidden = _session is { } s ? s.Chat.Count(m => !m.IsSystem && _prefs.Hidden(s.ScreenId, m.From)) : 0;
        ChatHiddenText.Text = hidden == 0 ? "" : $"{hidden} message{(hidden == 1 ? "" : "s")} from people you hid.";
        ChatHiddenRow.Visibility = hidden == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Shows everyone hidden again, including people who have left (their rows aren't listed).</summary>
    private void OnShowHiddenClick(object sender, RoutedEventArgs e)
    {
        if (_session is not { } s) return;
        _prefs.ShowAllHidden(s.ScreenId);
        _prefs.Save(_prefsFile);
        RebuildChat();
        RenderViewers();
    }

    private void AppendChat(ChatMessage m, bool countUnread)
    {
        if (_session is { } cur && !m.IsSystem && _prefs.Hidden(cur.ScreenId, m.From))
        {
            if (countUnread) UpdateHiddenLine(); // not a rebuild: that would lose the reader's scroll position
            return;
        }
        var last = _chatItems.LastOrDefault()?.Message;
        bool continuation = last is { IsSystem: false } && !m.IsSystem && last.From == m.From && m.At - last.At < 120_000;
        _chatItems.Add(new ChatRow(m, NameBrushFor(m.From), continuation));
        ChatList.ScrollIntoView(_chatItems[^1]);
        if (countUnread && !m.IsSystem && m.From != _session?.Self?.Id && !ChatVisible)
        {
            _unread++;
            UpdateChatBadge();
        }
    }

    /// <summary>Names take the colour of the sender's top role, like the viewers panel.</summary>
    private Brush NameBrushFor(string? viewerId)
    {
        var fallback = (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"];
        if (_session is not { } s || viewerId is null || s.Viewers.FirstOrDefault(v => v.Id == viewerId) is not { } v) return fallback;
        var row = new ViewerRow(v, s.Roles, isSelf: false);
        return v.IsHost || v.CoHost is not null || v.Roles.Length > 0 ? row.ColourBrush : fallback;
    }

    /// <summary>Who may chat right now (permissions and mute). The theatre enforces it regardless.</summary>
    private void UpdateChatPermissions()
    {
        if (_session is not { } s) return;
        bool muted = s.Self?.Muted == true;
        ChatInput.IsEnabled = SendChatButton.IsEnabled = s.Can(Permissions.ChatSend) && !muted;
        ChatInput.PlaceholderText = muted ? "You are muted in this screen" : s.Can(Permissions.ChatSend) ? "Message" : "You can't send messages here";
        GifToggle.Visibility = s.Can(Permissions.ChatGif) && !muted ? Visibility.Visible : Visibility.Collapsed;
        ReactionBar.Visibility = s.Can(Permissions.ChatReact) && !muted ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---- Sending -------------------------------------------------------------------------------

    private async void OnSendChatClick(object sender, RoutedEventArgs e) => await SendChatAsync();

    private async void OnChatInputKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter) await SendChatAsync();
    }

    private async Task SendChatAsync()
    {
        if (_session is not { } s) return;
        string text = ChatInput.Text.Trim();
        if (text.Length == 0) return;
        ChatInput.Text = "";
        // A pasted GIF link is sent as a GIF, so it shows inline.
        if (GiphyClient.IsGifLink(text) && s.Can(Permissions.ChatGif)) await s.SendGifAsync(new Gif(text, null, null, null));
        else await s.SendChatAsync(text);
    }

    private void BuildReactionBar()
    {
        if (ReactionBar.Children.Count > 0) return;
        foreach (string emoji in ScreenSession.Reactions)
        {
            var b = new Button { Content = emoji, Padding = new Thickness(6, 2, 6, 2), FontSize = 16, MinWidth = 0 };
            b.Click += async (_, _) => { if (_session is { } s) await s.ReactAsync(emoji); };
            ReactionBar.Children.Add(b);
        }
    }

    /// <summary>Floats "🎉 Alex" over the video for a few seconds.</summary>
    private void ShowReaction(Reaction r)
    {
        if (_session is { } s && _prefs.Hidden(s.ScreenId, r.From)) return;
        var bubble = new Border
        {
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xB0, 0x20, 0x20, 0x20)),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(10, 4, 12, 4),
            Child = new TextBlock { Text = $"{r.Emoji}  {r.Name}", FontSize = 18, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) },
        };
        ReactionStack.Children.Add(bubble);
        while (ReactionStack.Children.Count > 6) ReactionStack.Children.RemoveAt(0);
        ReactionPopup.IsOpen = _page == Page.Video;
        LayoutOverlays();

        var timer = _ui.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(3);
        timer.IsRepeating = false;
        timer.Tick += (_, _) => ReactionStack.Children.Remove(bubble);
        timer.Start();
    }

    // ---- Pop-ups over the video, and muting or hiding someone here (C-18.8 to C-18.10) ----------------------

    private const int MaxChatPops = 3;

    /// <summary>
    /// Someone else's message or GIF while the chat isn't in view (a closed panel, another tab, fullscreen): it shows
    /// over the bottom left of the video for 6 s (a GIF 8 s), at most 3, unless its sender is muted or hidden here.
    /// </summary>
    private void PopChat(ChatMessage m)
    {
        if (_session is not { } s || m.IsSystem || m.From is null || m.From == s.Self?.Id) return;
        if (_prefs.Silenced(s.ScreenId, m.From) || (ChatVisible && !_fullscreen)) return;

        var white = new SolidColorBrush(Microsoft.UI.Colors.White);
        var body = new StackPanel { Spacing = 2 };
        body.Children.Add(new TextBlock { Text = m.Name ?? "", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 12, Foreground = white });
        if (m.Gif is { } gif && Uri.TryCreate(gif.Url, UriKind.Absolute, out var uri))
        {
            // A known size from the start, so the pop-up doesn't grow (and move) when the GIF arrives.
            var (w, h) = PopGifSize(gif.Width, gif.Height);
            body.Children.Add(new Image { Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(uri), Width = w, Height = h, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left });
        }
        else
            body.Children.Add(new TextBlock { Text = m.Text ?? "", TextWrapping = TextWrapping.Wrap, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = white });

        var open = new Button { Content = body, Background = null, BorderThickness = new Thickness(0), Padding = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Left };
        ToolTipService.SetToolTip(open, "Open chat");
        open.Click += (_, _) =>
        {
            ChatPopStack.Children.Clear();
            ChatPopPopup.IsOpen = false;
            OpenSideTab(ChatTab, toggle: false);
            LayoutOverlays();
        };
        var mute = new Button { Content = "Mute", Padding = new Thickness(8, 2, 8, 2), VerticalAlignment = VerticalAlignment.Top, RequestedTheme = ElementTheme.Dark };
        ToolTipService.SetToolTip(mute, $"Mute pop-ups from {m.Name} (their messages stay in the chat)");
        string from = m.From;
        mute.Click += (_, _) => SetQuiet(from, "mute");

        var grid = new Grid { ColumnSpacing = 6, MaxWidth = 340 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(open);
        Grid.SetColumn(mute, 1);
        grid.Children.Add(mute);
        var box = new Border
        {
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xD8, 0x18, 0x1A, 0x26)),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 6, 6, 6),
            Child = grid,
            Tag = from,
        };
        ChatPopStack.Children.Add(box);
        while (ChatPopStack.Children.Count > MaxChatPops) ChatPopStack.Children.RemoveAt(0);
        ChatPopPopup.IsOpen = _page == Page.Video;
        LayoutOverlays();

        var timer = _ui.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(m.Gif is null ? 6 : 8);
        timer.IsRepeating = false;
        timer.Tick += (_, _) =>
        {
            ChatPopStack.Children.Remove(box);
            if (ChatPopStack.Children.Count == 0) ChatPopPopup.IsOpen = false;
            LayoutOverlays(); // notices lifted above the pop-ups come back down
        };
        timer.Start();
    }

    /// <summary>A GIF's size in a pop-up: its own shape within 180 × 130, or that box when the size isn't known.</summary>
    internal static (double Width, double Height) PopGifSize(int? width, int? height)
    {
        const double MaxW = 180, MaxH = 130;
        if (width is not > 0 || height is not > 0) return (MaxW, MaxH);
        double scale = Math.Min(MaxW / width.Value, MaxH / height.Value);
        return (Math.Round(width.Value * scale), Math.Round(height.Value * scale));
    }

    /// <summary>A GIF arrives after the pop-up was placed, so it grows: place it again, bottom-aligned.</summary>
    private void OnChatPopsSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (ChatPopPopup.IsOpen) LayoutOverlays();
    }

    /// <summary>Bottom left of the video, clear of the fullscreen bars; returns the height taken.</summary>
    private double LayoutChatPops(Windows.Foundation.Point origin, double bottomInset)
    {
        if (ChatPopStack.Children.Count == 0) return 0;
        ChatPopStack.Measure(new Windows.Foundation.Size(360, double.PositiveInfinity));
        double h = Math.Max(ChatPopStack.DesiredSize.Height, ChatPopStack.ActualHeight);
        ChatPopPopup.HorizontalOffset = origin.X + 16;
        ChatPopPopup.VerticalOffset = origin.Y + Math.Max(0, VideoArea.ActualHeight - 16 - bottomInset - h);
        return h + 8;
    }

    /// <summary>Mute (no pop-ups) or hide (not shown) someone's chat on this device, or undo it (null).</summary>
    private void SetQuiet(string viewerId, string? quiet)
    {
        if (_session is not { } s) return;
        _prefs.SetQuiet(s.ScreenId, viewerId, quiet);
        _prefs.Save(_prefsFile);
        foreach (var b in ChatPopStack.Children.OfType<Border>().Where(b => quiet is not null && (b.Tag as string) == viewerId).ToList())
            ChatPopStack.Children.Remove(b);
        if (ChatPopStack.Children.Count == 0) ChatPopPopup.IsOpen = false;
        LayoutOverlays();
        RebuildChat();
        RenderViewers();
    }

    /// <summary>"Mute chat pop-ups" and "Hide their chat", as toggles (viewer menu and a message's menu).</summary>
    private void AddQuietItems(MenuFlyout menu, string viewerId)
    {
        if (_session is not { } s) return;
        string? q = _prefs.QuietOf(s.ScreenId, viewerId);
        var mute = new ToggleMenuFlyoutItem { Text = "Mute chat pop-ups (only for you)", IsChecked = q == "mute" };
        mute.Click += (_, _) => SetQuiet(viewerId, q == "mute" ? null : "mute");
        var hide = new ToggleMenuFlyoutItem { Text = "Hide their chat (only for you)", IsChecked = q == "hide" };
        hide.Click += (_, _) => SetQuiet(viewerId, q == "hide" ? null : "hide");
        menu.Items.Add(mute);
        menu.Items.Add(hide);
    }

    /// <summary>Right-click a message: mute or hide its sender here.</summary>
    private void OnChatRightTapped(object sender, Microsoft.UI.Xaml.Input.RightTappedRoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is not ChatRow { Message: { IsSystem: false, From: { } from } } row) return;
        if (_session is not { } s || from == s.Self?.Id) return;
        var menu = new MenuFlyout { ShouldConstrainToRootBounds = false };
        menu.Items.Add(new MenuFlyoutItem { Text = row.Name, IsEnabled = false });
        AddQuietItems(menu, from);
        menu.ShowAt((FrameworkElement)e.OriginalSource, e.GetPosition((FrameworkElement)e.OriginalSource));
        e.Handled = true;
    }

    // ---- GIF picker ------------------------------------------------------------------------------

    private async void OnGifToggle(object sender, RoutedEventArgs e)
    {
        bool open = GifToggle.IsChecked == true;
        GifPicker.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        if (!open) return;
        GifKeyRow.Visibility = string.IsNullOrWhiteSpace(_settings.GiphyApiKey) ? Visibility.Visible : Visibility.Collapsed;
        if (GifKeyRow.Visibility == Visibility.Collapsed && !_gifsLoaded) await LoadGifsAsync(null);
        GifSearchBox.Focus(FocusState.Programmatic);
    }

    private async void OnGifSearchKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter) await LoadGifsAsync(GifSearchBox.Text.Trim());
    }

    private async void OnSaveGifKeyClick(object sender, RoutedEventArgs e)
    {
        string key = GifKeyBox.Text.Trim();
        if (key.Length == 0) return;
        _settings.GiphyApiKey = key;
        try { _settings.Save(); } catch (IOException) { /* still usable for this run */ }
        GifKeyRow.Visibility = Visibility.Collapsed;
        await LoadGifsAsync(null);
    }

    /// <summary>Trending when the query is empty. The client talks to GIPHY directly; only the chosen URL is sent.</summary>
    private async Task LoadGifsAsync(string? query)
    {
        if (string.IsNullOrWhiteSpace(_settings.GiphyApiKey)) { GifKeyRow.Visibility = Visibility.Visible; return; }
        GifSearchBox.Header = query is { Length: > 0 } ? $"Searching “{query}”…" : "Trending";
        try
        {
            var giphy = new GiphyClient(_settings.GiphyApiKey!, Http);
            var results = query is { Length: > 0 } ? await giphy.SearchAsync(query) : await giphy.TrendingAsync();
            GifResults.ItemsSource = results.Select(r => new GifTile(r)).ToList();
            GifSearchBox.Header = results.Count == 0 ? "No GIFs found" : query is { Length: > 0 } ? null : "Trending";
            _gifsLoaded = true;
        }
        catch (HttpRequestException ex) when (ex.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
        {
            GifSearchBox.Header = "GIPHY rejected the API key. Check it and save it again.";
            GifKeyRow.Visibility = Visibility.Visible;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            GifSearchBox.Header = "Couldn't reach GIPHY. You can paste a GIF link into the message box instead.";
        }
    }

    private async void OnGifClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not GifTile tile || _session is not { } s) return;
        GifToggle.IsChecked = false;
        GifPicker.Visibility = Visibility.Collapsed;
        await s.SendGifAsync(tile.Gif);
    }
}
