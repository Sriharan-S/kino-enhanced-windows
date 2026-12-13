using System.Collections.ObjectModel;
using Kino.Core;
using Kino.Core.Chat;
using Kino.Core.Protocol;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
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
            Log.Info("chat", $"message received: {(m.IsSystem ? "notice" : m.Gif is not null ? "GIF" : "text")}"); // its kind only, never what it says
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
        GifFlyout.Hide();
    }

    private bool ChatVisible => SidePanelOpen && SideTabs.SelectedItem == ChatTab;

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
        bool continuation = ChatGroups.Continues(_chatItems.LastOrDefault()?.Message, m); // one header per group (ChatGroups)
        var row = new ChatRow(m, NameBrushFor(m.From), continuation);
        if (!_chatGifsPlaying && row.GifSource is Microsoft.UI.Xaml.Media.Imaging.BitmapImage gif) gif.AutoPlay = false; // plays when the chat is in view
        _chatItems.Add(row);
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
        // GIF search needs Kino's GIPHY key, built in by the release workflow; pasted GIF links work without it.
        GifToggle.Visibility = BuildKeys.Giphy is not null && s.Can(Permissions.ChatGif) && !muted ? Visibility.Visible : Visibility.Collapsed;
        ReactionRow.Visibility = s.Can(Permissions.ChatReact) && !muted ? Visibility.Visible : Visibility.Collapsed;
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

    private readonly List<(FrameworkElement Box, Storyboard Story)> _reactions = [];
    private readonly Random _reactionSpot = new();
    private SolidColorBrush? _reactionWhite, _reactionNameFill;
    private int _reactionsReceived, _reactionsShown;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _reactionTally;

    /// <summary>
    /// Like the web (C-18.3.2): a big emoji with the sender's name under it appears at a random place along the bottom of
    /// the video, rises a little and fades out over 3 s; at most 6 at once. Since 0.6.2 they share one layer
    /// (<see cref="ReactionLayer"/>, the windowed <c>ReactionPopup</c>), opened once and left open while overlays can show:
    /// no window is opened or closed per reaction, the oldest element is removed when a seventh comes, and an element is
    /// removed when its animation ends. The layer takes no clicks. Without animations (Windows setting), it only fades.
    /// </summary>
    private void ShowReaction(Reaction r)
    {
        CountReaction();
        if (_session is { } s && _prefs.Hidden(s.ScreenId, r.From)) return;
        if (!OverlaysAllowed || VideoArea.XamlRoot is null || VideoArea.ActualWidth < 1) return;
        _reactionsShown++;

        _reactionWhite ??= new SolidColorBrush(Microsoft.UI.Colors.White);
        _reactionNameFill ??= new SolidColorBrush(Windows.UI.Color.FromArgb(0x8C, 0, 0, 0));
        var rising = new StackPanel { Spacing = 2, Opacity = 0, VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center };
        var move = new TranslateTransform();
        rising.RenderTransform = move;
        rising.Children.Add(new TextBlock { Text = r.Emoji, FontSize = 38, HorizontalAlignment = HorizontalAlignment.Center });
        rising.Children.Add(new Border
        {
            Background = _reactionNameFill,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(6, 1, 6, 1),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = new TextBlock { Text = r.Name, FontSize = 12, Foreground = _reactionWhite, MaxWidth = ReactionLayer.BoxWidth - 12, TextTrimming = TextTrimming.CharacterEllipsis },
        });
        // Room above the reaction to rise into, inside the band.
        var room = new Grid { Width = ReactionLayer.BoxWidth, Height = ReactionLayer.BoxHeight, IsHitTestVisible = false };
        room.Children.Add(rising);

        // The oldest go first (elements only: the layer's window stays as it is).
        for (int n = ReactionLayer.ToRemove(_reactions.Count); n > 0 && _reactions.Count > 0; n--) RemoveReaction(_reactions[0].Box);

        double popsWidth = ChatPopStack.Children.Count > 0 ? ChatPopStack.ActualWidth : 0;
        Canvas.SetLeft(room, ReactionLayer.Left(VideoArea.ActualWidth, popsWidth, _reactionSpot.NextDouble()));
        Canvas.SetTop(room, 0);
        ReactionBand.Children.Add(room);
        OpenReactionLayer();

        var fade = new DoubleAnimationUsingKeyFrames();
        fade.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = 0 });
        fade.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = TimeSpan.FromSeconds(0.3), Value = 1 });
        fade.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = TimeSpan.FromSeconds(2.4), Value = 1 });
        fade.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = TimeSpan.FromSeconds(3), Value = 0 });
        Storyboard.SetTarget(fade, rising);
        Storyboard.SetTargetProperty(fade, "Opacity");
        var story = new Storyboard();
        story.Children.Add(fade);
        if (Anim.Enabled) // read once for the app (it was a new UISettings per reaction)
        {
            var rise = new DoubleAnimation { From = 0, To = -ReactionLayer.Rise, Duration = TimeSpan.FromSeconds(3), EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
            Storyboard.SetTarget(rise, move);
            Storyboard.SetTargetProperty(rise, "Y");
            story.Children.Add(rise);
        }
        _reactions.Add((room, story));
        story.Completed += (_, _) => RemoveReaction(room);
        story.Begin();
    }

    /// <summary>Opens the layer once (it stays open) and gives the band its room while reactions are in flight.</summary>
    private void OpenReactionLayer()
    {
        if (!ReactionPopup.IsOpen)
        {
            ReactionPopup.XamlRoot ??= VideoArea.XamlRoot;
            Log.Info("ui", "reaction layer opens");
            ReactionPopup.IsOpen = true;
        }
        LayoutReactions(VideoArea.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(0, 0)), BarInsets().Bottom);
    }

    /// <summary>The band along the bottom of the video, as far across as the reactions reach; 0 × 0 while none is in flight. From <see cref="LayoutOverlays"/>.</summary>
    private void LayoutReactions(Windows.Foundation.Point origin, double bottomInset)
    {
        if (!ReactionPopup.IsOpen) return;
        // As wide as the reactions in flight reach (they are placed left of the chat pop-ups), so the band never lies over them.
        double reach = 0;
        foreach (var child in ReactionBand.Children) reach = Math.Max(reach, Canvas.GetLeft(child) + ReactionLayer.BoxWidth);
        double width = Math.Min(VideoArea.ActualWidth, reach), height = reach > 0 ? ReactionLayer.BoxHeight : 0;
        if (ReactionBand.Width != width) ReactionBand.Width = width; // only when it changes: no layout for nothing
        if (ReactionBand.Height != height) ReactionBand.Height = height;
        double x = origin.X, y = origin.Y + ReactionLayer.Top(VideoArea.ActualHeight, bottomInset);
        if (ReactionPopup.HorizontalOffset != x) ReactionPopup.HorizontalOffset = x;
        if (ReactionPopup.VerticalOffset != y) ReactionPopup.VerticalOffset = y;
    }

    /// <summary>One reaction's element goes (its animation ended, or a newer one needs the room); the layer stays open.</summary>
    private void RemoveReaction(FrameworkElement box)
    {
        int i = _reactions.FindIndex(x => x.Box == box);
        if (i >= 0)
        {
            var story = _reactions[i].Story;
            _reactions.RemoveAt(i);
            story.Stop();
        }
        ReactionBand.Children.Remove(box);
        if (ReactionPopup.IsOpen && VideoArea.XamlRoot is not null) // the band shrinks to what is still in flight
            LayoutReactions(VideoArea.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(0, 0)), BarInsets().Bottom);
    }

    /// <summary>Leaving the video page or the screen, or a dialog over it: reactions in flight go and the layer closes.</summary>
    private void ClearReactions()
    {
        foreach (var (box, _) in _reactions.ToList()) RemoveReaction(box);
        ReactionBand.Children.Clear();
        if (ReactionPopup.IsOpen)
        {
            ReactionPopup.IsOpen = false;
            Log.Info("ui", "reaction layer closes");
        }
    }

    /// <summary>Reactions received go to the log as a count each second (a burst is one line), never who sent what.</summary>
    private void CountReaction()
    {
        _reactionsReceived++;
        if (_reactionTally is null)
        {
            _reactionTally = _ui.CreateTimer();
            _reactionTally.Interval = TimeSpan.FromSeconds(1);
            _reactionTally.IsRepeating = false;
            _reactionTally.Tick += (_, _) =>
            {
                if (_reactionsReceived == 0) return;
                Log.Info("chat", $"reactions received: {_reactionsReceived} in the last second, {_reactionsShown} shown, {_reactions.Count} in flight");
                _reactionsReceived = _reactionsShown = 0;
            };
        }
        if (!_reactionTally.IsRunning) _reactionTally.Start();
    }

    // ---- Pop-ups over the video, and muting or hiding someone here (C-18.8 to C-18.10) ----------------------

    private const int MaxChatPops = 3;

    /// <summary>
    /// Someone else's message or GIF while the chat isn't in view (a closed panel, another tab, fullscreen): it shows
    /// over the bottom right of the video for 6 s (a GIF 8 s), newest at the bottom, at most 3, unless its sender is muted
    /// or hidden here. The owner's design (2026-12-08, the same on every client): the person's initial in their colour
    /// (<see cref="ChatColors"/>), their name in that colour over the message or GIF, on a flat dark bubble. A click
    /// opens the chat; the mute icon shows only while the pointer is near the bubbles (<see cref="UpdatePopsNear"/>).
    /// In fullscreen (owner correction 2026-12-12, <see cref="ChatPops"/>) the edge of the whole video glows in the sender's
    /// colour (MainWindow.Glow.cs); the bubble itself has no outline.
    /// </summary>
    private void PopChat(ChatMessage m)
    {
        if (_session is not { } s || m.IsSystem || m.From is null || m.From == s.Self?.Id) return;
        if (_prefs.Silenced(s.ScreenId, m.From) || ChatVisible) return; // the chat in view (in fullscreen too, panel open)

        string from = m.From;
        var (r, g, bl) = ChatColors.Of(from);
        var who = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, r, g, bl));
        var ink = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xE6, 0xE1, 0xE9));
        var gif = m.Gif is { } gg && Uri.TryCreate(gg.Url, UriKind.Absolute, out var gifUri) ? (gg, gifUri) : default;

        var main = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        main.Children.Add(new TextBlock
        {
            Text = m.Name ?? "",
            FontSize = 12,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = who,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
        });
        if (gif.gifUri is { } uri)
        {
            // A known size from the start, so the pop-up doesn't grow (and move) when the GIF arrives.
            var (w, h) = PopGifSize(gif.gg.Width, gif.gg.Height);
            main.Children.Add(new Border
            {
                Width = w,
                Height = h,
                CornerRadius = new CornerRadius(12),
                Margin = new Thickness(0, 4, 0, 0),
                Child = new Image { Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(uri), Stretch = Stretch.UniformToFill },
            });
        }
        else
        {
            main.Children.Add(new TextBlock
            {
                Text = m.Gif is null ? m.Text ?? "" : "sent a GIF",
                FontSize = 14,
                Foreground = ink,
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 3,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
        }

        var avatar = new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(14),
            Background = who,
            VerticalAlignment = VerticalAlignment.Top,
            Child = new TextBlock
            {
                Text = ChatColors.Initial(m.Name),
                FontSize = 13,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x14, 0x12, 0x18)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(avatar);
        Grid.SetColumn(main, 1);
        row.Children.Add(main);

        var open = new Button
        {
            Content = row,
            Background = null,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Left,
            RequestedTheme = ElementTheme.Dark,
        };
        string said = gif.gifUri is not null || m.Gif is not null ? $"{m.Name} sent a GIF" : $"{m.Name}: {m.Text}";
        AutomationProperties.SetName(open, $"{said}. Open the chat");
        ToolTipService.SetToolTip(open, "Open the chat");
        open.Click += (_, _) =>
        {
            ChatPopStack.Children.Clear();
            ChatPopPopup.IsOpen = false;
            OpenSideTab(ChatTab, toggle: false);
            LayoutOverlays();
        };

        var bubble = new Border
        {
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xD9, 0x14, 0x12, 0x18)), // #141218 at 85 %
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(0, ChatPops.MuteRoom, ChatPops.MuteRoom, 0), // room for the mute icon on the top right
            MaxWidth = 320,
            Child = open,
        };

        // Mute: a round icon on the bubble's top right, shown only while the pointer is near the bubbles (or focused).
        var mute = new Button
        {
            Tag = MuteTag,
            Width = 28,
            Height = 28,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(14),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x2B, 0x29, 0x2F)),
            Foreground = ink,
            BorderThickness = new Thickness(0),
            RequestedTheme = ElementTheme.Dark,
            Content = new FontIcon { Glyph = "\uE7ED", FontSize = 14 }, // RingerSilent (Segoe Fluent Icons)
            Opacity = _popsNear ? 1 : 0,
            IsHitTestVisible = _popsNear,
            OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(120) },
        };
        AutomationProperties.SetName(mute, $"Mute pop-ups from {m.Name}");
        ToolTipService.SetToolTip(mute, $"Mute pop-ups from {m.Name} (their messages stay in the chat)");
        mute.Click += (_, _) => SetQuiet(from, "mute");
        mute.GotFocus += (_, _) => { mute.Opacity = 1; mute.IsHitTestVisible = true; };
        mute.LostFocus += (_, _) => { mute.Opacity = _popsNear ? 1 : 0; mute.IsHitTestVisible = _popsNear; };

        var box = new Grid { Tag = from, HorizontalAlignment = HorizontalAlignment.Right }; // the stack is right-aligned, like the web
        box.Children.Add(bubble);
        box.Children.Add(mute);
        ChatPopStack.Children.Add(box);
        while (ChatPopStack.Children.Count > MaxChatPops) ChatPopStack.Children.RemoveAt(0);
        ChatPopPopup.IsOpen = OverlaysAllowed;
        Anim.RiseIn(box);
        LayoutOverlays();
        WatchPopsNear();
        if (ChatPopPopup.IsOpen) StartGlow(Windows.UI.Color.FromArgb(0xFF, r, g, bl)); // fullscreen only (StartGlow checks)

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

    private const string MuteTag = "mute";

    /// <summary>How far from the bubbles (DIPs) the pointer counts as near them: their mute icons show.</summary>
    private const double PopsNearDip = 48;

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _popsNearTimer;
    private bool _popsNear;

    /// <summary>
    /// The video is its own window, so pointer moves over it never reach XAML: while pop-ups show, the cursor is read
    /// every 100 ms instead (the same as the fullscreen bars' idle check).
    /// </summary>
    private void WatchPopsNear()
    {
        if (_popsNearTimer is null)
        {
            _popsNearTimer = _ui.CreateTimer();
            _popsNearTimer.Interval = TimeSpan.FromMilliseconds(100);
            _popsNearTimer.Tick += (_, _) => UpdatePopsNear();
        }
        _popsNearTimer.Start();
    }

    private void UpdatePopsNear()
    {
        if (!ChatPopPopup.IsOpen || ChatPopStack.Children.Count == 0 || VideoArea.XamlRoot is null)
        {
            _popsNearTimer?.Stop();
            SetPopsNear(false);
            return;
        }
        bool near = false;
        if (GetCursorPos(out var pt))
        {
            var o = new POINT();
            ClientToScreen(_hwnd, ref o);
            double scale = VideoArea.XamlRoot.RasterizationScale;
            double x = (pt.X - o.X) / scale, y = (pt.Y - o.Y) / scale;
            double l = ChatPopPopup.HorizontalOffset, t = ChatPopPopup.VerticalOffset;
            near = x >= l - PopsNearDip && x <= l + ChatPopStack.ActualWidth + PopsNearDip
                && y >= t - PopsNearDip && y <= t + ChatPopStack.ActualHeight + PopsNearDip;
        }
        SetPopsNear(near);
    }

    private void SetPopsNear(bool near)
    {
        if (near == _popsNear) return;
        _popsNear = near;
        foreach (var box in ChatPopStack.Children.OfType<Grid>())
            foreach (var mute in box.Children.OfType<Button>().Where(b => (b.Tag as string) == MuteTag))
            {
                if (mute.FocusState != FocusState.Unfocused) continue; // a focused icon stays
                mute.Opacity = near ? 1 : 0;
                mute.IsHitTestVisible = near;
            }
    }

    /// <summary>A GIF's size in a pop-up: its own shape within 160 × 120, or that box when the size isn't known.</summary>
    internal static (double Width, double Height) PopGifSize(int? width, int? height)
    {
        const double MaxW = 160, MaxH = 120;
        if (width is not > 0 || height is not > 0) return (MaxW, MaxH);
        double scale = Math.Min(MaxW / width.Value, MaxH / height.Value);
        return (Math.Round(width.Value * scale), Math.Round(height.Value * scale));
    }

    /// <summary>A GIF arrives after the pop-up was placed, so it grows: place it again, bottom-aligned.</summary>
    private void OnChatPopsSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (ChatPopPopup.IsOpen) LayoutOverlays();
    }

    /// <summary>Bottom right of the video, clear of the fullscreen bars; returns the size taken (0, 0 when none show).</summary>
    private (double Width, double Height) LayoutChatPops(Windows.Foundation.Point origin, double bottomInset)
    {
        if (ChatPopStack.Children.Count == 0) return (0, 0);
        ChatPopStack.Measure(new Windows.Foundation.Size(360, double.PositiveInfinity));
        double h = Math.Max(ChatPopStack.DesiredSize.Height, ChatPopStack.ActualHeight);
        double w = Math.Max(ChatPopStack.DesiredSize.Width, ChatPopStack.ActualWidth);
        Place(ChatPopPopup, origin.X + ChatPops.StackLeft(VideoArea.ActualWidth, w), origin.Y + Math.Max(0, VideoArea.ActualHeight - ChatPops.Margin - bottomInset - h));
        return (w, h);
    }

    /// <summary>Mute (no pop-ups) or hide (not shown) someone's chat on this device, or undo it (null).</summary>
    private void SetQuiet(string viewerId, string? quiet)
    {
        if (_session is not { } s) return;
        _prefs.SetQuiet(s.ScreenId, viewerId, quiet);
        _prefs.Save(_prefsFile);
        foreach (var b in ChatPopStack.Children.OfType<FrameworkElement>().Where(b => quiet is not null && (b.Tag as string) == viewerId).ToList())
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
        ShowMenu(menu, "chat message", (FrameworkElement)e.OriginalSource, e.GetPosition((FrameworkElement)e.OriginalSource), [row.Name]);
        e.Handled = true;
    }

    // ---- GIF picker (owner request 2026-12-13: big enough to see) ---------------------------------------------

    /// <summary>GIF tiles are this wide; three columns on a wide window, two otherwise.</summary>
    private const double GifTileWidth = 160;

    private int _gifColumns = 2;

    /// <summary>
    /// The picker is a windowed flyout over the chat and the video: search on top, the results as tiles of ~160 px (the
    /// GIF's shape kept inside), two columns, three when the window is wide, "Powered by GIPHY" under them.
    /// </summary>
    private void OnGifFlyoutOpening(object sender, object e)
    {
        double windowWidth = Root.ActualWidth;
        int columns = windowWidth >= 1500 ? 3 : 2;
        double tile = windowWidth >= 1900 ? 180 : GifTileWidth;
        double top = GifToggle.TransformToVisual(Root).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
        GifPicker.Width = columns * (tile + 6) + 24; // the tiles' right margins and the scroll bar
        GifPicker.Height = Math.Clamp(top - 72, 260, 560);
        if (columns != _gifColumns || _gifTileWidth != tile)
        {
            _gifColumns = columns;
            _gifTileWidth = tile;
            _gifsLoaded = false; // the tiles are made for a width
        }
    }

    private double _gifTileWidth = GifTileWidth;

    private async void OnGifFlyoutOpened(object sender, object e)
    {
        SetPickerGifsPlaying(true);
        GifSearchBox.Focus(FocusState.Programmatic);
        if (!_gifsLoaded) await LoadGifsAsync(GifSearchBox.Text.Trim() is { Length: > 0 } q ? q : null);
    }

    /// <summary>The picker closed: its GIFs stop until it opens again (0.6.2).</summary>
    private void OnGifFlyoutClosed(object sender, object e) => SetPickerGifsPlaying(false);

    private async void OnGifSearchKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter) await LoadGifsAsync(GifSearchBox.Text.Trim());
    }

    /// <summary>Trending when the query is empty. The client talks to GIPHY directly; only the chosen URL is sent.</summary>
    private async Task LoadGifsAsync(string? query)
    {
        if (BuildKeys.Giphy is not { } key) return;
        GifStatus.Text = query is { Length: > 0 } ? $"Searching “{query}”…" : "Trending";
        try
        {
            var giphy = new GiphyClient(key, Http);
            var results = query is { Length: > 0 } ? await giphy.SearchAsync(query) : await giphy.TrendingAsync();
            GifResults.ItemsSource = results.Where(r => Uri.TryCreate(r.PreviewUrl, UriKind.Absolute, out _)).Select(r => new GifTile(r, _gifTileWidth)).ToList(); // a result without a usable picture is left out (it threw before)
            GifStatus.Text = results.Count == 0 ? "No GIFs found." : query is { Length: > 0 } ? $"GIFs for “{query}”" : "Trending";
            _gifsLoaded = true;
        }
        catch (HttpRequestException ex) when (ex.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
        {
            GifStatus.Text = "GIF search isn't working right now. You can paste a GIF link into the message box instead.";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            GifStatus.Text = "Couldn't reach GIPHY. You can paste a GIF link into the message box instead.";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Exception("chat", ex, "GIF search failed");
            GifStatus.Text = "GIF search isn't working right now. You can paste a GIF link into the message box instead.";
        }
    }

    private async void OnGifClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not GifTile tile || _session is not { } s) return;
        GifFlyout.Hide();
        await s.SendGifAsync(tile.Gif);
    }
}
