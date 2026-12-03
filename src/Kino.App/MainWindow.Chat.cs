using System.Collections.ObjectModel;
using Kino.Core;
using Kino.Core.Chat;
using Kino.Core.Protocol;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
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
    }

    private void DetachChat()
    {
        _chatItems.Clear();
        _unread = 0;
        UpdateChatBadge();
        ClearReactions();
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

    private const int MaxReactions = 6;
    private const double ReactionRise = 40, ReactionBoxWidth = 120, ReactionBoxHeight = 120;
    private readonly List<Popup> _reactions = [];
    private readonly Random _reactionSpot = new();

    /// <summary>
    /// Like the web (C-18.3.2): a big emoji with the sender's name under it appears at a random place along the bottom of
    /// the video, rises a little and fades out over 3 s; at most 6 at once. Each is its own small popup that ignores the
    /// mouse, so it never covers the video's clicks. Without animations (Windows setting), it only fades.
    /// </summary>
    private void ShowReaction(Reaction r)
    {
        if (_session is { } s && _prefs.Hidden(s.ScreenId, r.From)) return;
        if (_page != Page.Video || VideoArea.XamlRoot is null || VideoArea.ActualWidth < 1) return;

        var white = new SolidColorBrush(Microsoft.UI.Colors.White);
        var rising = new StackPanel { Spacing = 2, Opacity = 0, VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center };
        var move = new TranslateTransform();
        rising.RenderTransform = move;
        rising.Children.Add(new TextBlock { Text = r.Emoji, FontSize = 38, HorizontalAlignment = HorizontalAlignment.Center });
        rising.Children.Add(new Border
        {
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x8C, 0, 0, 0)),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(6, 1, 6, 1),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = new TextBlock { Text = r.Name, FontSize = 12, Foreground = white, MaxWidth = ReactionBoxWidth - 12, TextTrimming = TextTrimming.CharacterEllipsis },
        });
        // Room above the reaction to rise into, so the popup's window never clips it.
        var room = new Grid { Width = ReactionBoxWidth, Height = ReactionBoxHeight, IsHitTestVisible = false };
        room.Children.Add(rising);

        Windows.Foundation.Point origin = VideoArea.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(0, 0));
        var (_, bottom) = BarInsets();
        // Along the bottom like the web (8–78% across), but left of any chat pop-ups, so they never sit on their buttons.
        double span = VideoArea.ActualWidth * 0.78;
        if (ChatPopStack.Children.Count > 0) span = Math.Min(span, VideoArea.ActualWidth - 16 - ChatPopStack.ActualWidth - 8 - ReactionBoxWidth / 2);
        double start = VideoArea.ActualWidth * 0.08;
        double x = start + _reactionSpot.NextDouble() * Math.Max(0, span - start) - ReactionBoxWidth / 2;
        var popup = new Popup
        {
            XamlRoot = VideoArea.XamlRoot,
            ShouldConstrainToRootBounds = false,
            IsHitTestVisible = false,
            Child = room,
            HorizontalOffset = origin.X + Math.Clamp(x, 0, Math.Max(0, VideoArea.ActualWidth - ReactionBoxWidth)),
            VerticalOffset = origin.Y + Math.Max(0, VideoArea.ActualHeight - 12 - bottom - ReactionBoxHeight),
        };
        _reactions.Add(popup);
        while (_reactions.Count > MaxReactions) CloseReaction(_reactions[0]);
        popup.IsOpen = true;

        var fade = new DoubleAnimationUsingKeyFrames();
        fade.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = 0 });
        fade.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = TimeSpan.FromSeconds(0.3), Value = 1 });
        fade.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = TimeSpan.FromSeconds(2.4), Value = 1 });
        fade.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = TimeSpan.FromSeconds(3), Value = 0 });
        Storyboard.SetTarget(fade, rising);
        Storyboard.SetTargetProperty(fade, "Opacity");
        var story = new Storyboard();
        story.Children.Add(fade);
        if (new Windows.UI.ViewManagement.UISettings().AnimationsEnabled)
        {
            var rise = new DoubleAnimation { From = 0, To = -ReactionRise, Duration = TimeSpan.FromSeconds(3), EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
            Storyboard.SetTarget(rise, move);
            Storyboard.SetTargetProperty(rise, "Y");
            story.Children.Add(rise);
        }
        story.Completed += (_, _) => CloseReaction(popup);
        story.Begin();
    }

    private void CloseReaction(Popup p)
    {
        p.IsOpen = false;
        _reactions.Remove(p);
    }

    /// <summary>Leaving the video page or the screen: reactions in flight go.</summary>
    private void ClearReactions()
    {
        foreach (var p in _reactions.ToList()) CloseReaction(p);
    }

    // ---- Pop-ups over the video, and muting or hiding someone here (C-18.8 to C-18.10) ----------------------

    private const int MaxChatPops = 3;

    /// <summary>
    /// Someone else's message or GIF while the chat isn't in view (a closed panel, another tab, fullscreen): it shows
    /// over the bottom right of the video for 6 s (a GIF 8 s), at most 3, unless its sender is muted or hidden here.
    /// </summary>
    private void PopChat(ChatMessage m)
    {
        if (_session is not { } s || m.IsSystem || m.From is null || m.From == s.Self?.Id) return;
        if (_prefs.Silenced(s.ScreenId, m.From) || ChatVisible) return; // the chat in view (in fullscreen too, panel open)

        var white = new SolidColorBrush(Microsoft.UI.Colors.White);
        var shade = new SolidColorBrush(Windows.UI.Color.FromArgb(0x8C, 0, 0, 0));
        string from = m.From;
        var open = new Button { Background = null, BorderThickness = new Thickness(0), Padding = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Left };
        ToolTipService.SetToolTip(open, "Open chat");
        open.Click += (_, _) =>
        {
            ChatPopStack.Children.Clear();
            ChatPopPopup.IsOpen = false;
            OpenSideTab(ChatTab, toggle: false);
            LayoutOverlays();
        };
        Button MuteButton(string content, Thickness padding)
        {
            var b = new Button { Content = content, Padding = padding, RequestedTheme = ElementTheme.Dark };
            ToolTipService.SetToolTip(b, $"Mute pop-ups from {m.Name} (their messages stay in the chat)");
            b.Click += (_, _) => SetQuiet(from, "mute");
            return b;
        }

        Border box;
        if (m.Gif is { } gif && Uri.TryCreate(gif.Url, UriKind.Absolute, out var uri))
        {
            // A GIF on its own, as on the web: no card, the sender's name on it, and a small mute button.
            // A known size from the start, so the pop-up doesn't grow (and move) when the GIF arrives.
            var (w, h) = PopGifSize(gif.Width, gif.Height);
            var picture = new Grid { Width = w, Height = h };
            picture.Children.Add(new Image { Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(uri), Stretch = Stretch.UniformToFill });
            picture.Children.Add(new Border
            {
                Background = shade,
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(6, 1, 6, 1),
                Margin = new Thickness(6),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Bottom,
                Child = new TextBlock { Text = m.Name ?? "", FontSize = 12, Foreground = white },
            });
            open.Content = picture;
            var mute = MuteButton("🔕", new Thickness(4, 0, 4, 0));
            mute.HorizontalAlignment = HorizontalAlignment.Right;
            mute.VerticalAlignment = VerticalAlignment.Top;
            mute.Margin = new Thickness(4);
            mute.Background = shade;
            var layers = new Grid();
            layers.Children.Add(open);
            layers.Children.Add(mute);
            box = new Border { CornerRadius = new CornerRadius(10), Child = layers, Tag = from };
        }
        else
        {
            var body = new StackPanel { Spacing = 2 };
            body.Children.Add(new TextBlock { Text = m.Name ?? "", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 12, Foreground = white });
            body.Children.Add(new TextBlock { Text = m.Text ?? "", TextWrapping = TextWrapping.Wrap, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = white });
            open.Content = body;
            var mute = MuteButton("Mute", new Thickness(8, 2, 8, 2));
            mute.VerticalAlignment = VerticalAlignment.Top;
            var grid = new Grid { ColumnSpacing = 6, MaxWidth = 340 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(open);
            Grid.SetColumn(mute, 1);
            grid.Children.Add(mute);
            box = new Border
            {
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xD8, 0x18, 0x1A, 0x26)),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 6, 6, 6),
                Child = grid,
                Tag = from,
            };
        }
        box.HorizontalAlignment = HorizontalAlignment.Right; // the stack is right-aligned, like the web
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

    /// <summary>Bottom right of the video, clear of the fullscreen bars; returns the height taken.</summary>
    private double LayoutChatPops(Windows.Foundation.Point origin, double bottomInset)
    {
        if (ChatPopStack.Children.Count == 0) return 0;
        ChatPopStack.Measure(new Windows.Foundation.Size(360, double.PositiveInfinity));
        double h = Math.Max(ChatPopStack.DesiredSize.Height, ChatPopStack.ActualHeight);
        double w = Math.Max(ChatPopStack.DesiredSize.Width, ChatPopStack.ActualWidth);
        ChatPopPopup.HorizontalOffset = origin.X + Math.Max(16, VideoArea.ActualWidth - 16 - w);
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
