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
        // GIF search needs Kino's GIPHY key, built in by the release workflow; pasted GIF links work without it.
        GifToggle.Visibility = BuildKeys.Giphy is not null && s.Can(Permissions.ChatGif) && !muted ? Visibility.Visible : Visibility.Collapsed;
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
    /// over the bottom right of the video for 6 s (a GIF 8 s), newest at the bottom, at most 3, unless its sender is muted
    /// or hidden here. The owner's design (2026-12-08, the same on every client): the person's initial in their colour
    /// (<see cref="ChatColors"/>), their name in that colour over the message or GIF, on a flat dark bubble. A click
    /// opens the chat; the mute icon shows only while the pointer is near the bubbles (<see cref="UpdatePopsNear"/>).
    /// In fullscreen (2026-12-12, <see cref="ChatPops"/>) the bubble has a 2 px outline in the sender's colour and a ring
    /// around it that pulses for 1.6 s and fades; solid colours only.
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

        bool glow = _fullscreen; // the attention outline and ring: fullscreen only, for the bubble's whole life
        double ring = glow ? ChatPops.RingWidth : 0;
        var bubble = new Border
        {
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xD9, 0x14, 0x12, 0x18)), // #141218 at 85 %
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(12, 8, 12, 8),
            // Room for the mute icon on the top right (ChatPops.MuteRoom), and in fullscreen for the ring on every side.
            Margin = new Thickness(ring, ChatPops.MuteRoom, ChatPops.MuteRoom + ring, ring),
            BorderBrush = glow ? who : null,
            BorderThickness = new Thickness(glow ? ChatPops.OutlineWidth : 0),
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
        if (glow) box.Children.Add(PopRing(r, g, bl));
        box.Children.Add(bubble);
        box.Children.Add(mute);
        ChatPopStack.Children.Add(box);
        while (ChatPopStack.Children.Count > MaxChatPops) ChatPopStack.Children.RemoveAt(0);
        ChatPopPopup.IsOpen = _page == Page.Video;
        LayoutOverlays();
        WatchPopsNear();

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

    /// <summary>
    /// The fullscreen ring around a new bubble (<see cref="ChatPops.RingFrames"/>): 3 px of the sender's colour at 45 %,
    /// just outside the outline. It pulses twice over 1.6 s and fades out; with Windows' animations off it shows for
    /// 1.6 s and goes. It ignores the mouse, so the bubble and its mute icon keep their clicks.
    /// </summary>
    private UIElement PopRing(byte r, byte g, byte b)
    {
        var ring = new Border
        {
            // The bubble's box (its margin in PopChat), widened by the ring on every side.
            Margin = new Thickness(0, ChatPops.MuteRoom - ChatPops.RingWidth, ChatPops.MuteRoom, 0),
            CornerRadius = new CornerRadius(16 + ChatPops.RingWidth),
            BorderThickness = new Thickness(ChatPops.RingWidth),
            BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(ChatPops.RingAlphaByte, r, g, b)),
            IsHitTestVisible = false,
            Opacity = 0,
        };
        var frames = new DoubleAnimationUsingKeyFrames();
        foreach (var f in ChatPops.RingFrames(_animations))
            frames.KeyFrames.Add(f.Step
                ? new DiscreteDoubleKeyFrame { KeyTime = f.At, Value = f.Opacity }
                : new LinearDoubleKeyFrame { KeyTime = f.At, Value = f.Opacity });
        Storyboard.SetTarget(frames, ring);
        Storyboard.SetTargetProperty(frames, "Opacity");
        var story = new Storyboard();
        story.Children.Add(frames);
        ring.Loaded += (_, _) => story.Begin();
        return ring;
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
        ChatPopPopup.HorizontalOffset = origin.X + ChatPops.StackLeft(VideoArea.ActualWidth, w);
        ChatPopPopup.VerticalOffset = origin.Y + Math.Max(0, VideoArea.ActualHeight - ChatPops.Margin - bottomInset - h);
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
        menu.ShowAt((FrameworkElement)e.OriginalSource, e.GetPosition((FrameworkElement)e.OriginalSource));
        e.Handled = true;
    }

    // ---- GIF picker ------------------------------------------------------------------------------

    private async void OnGifToggle(object sender, RoutedEventArgs e)
    {
        bool open = GifToggle.IsChecked == true;
        GifPicker.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        if (!open) return;
        if (!_gifsLoaded) await LoadGifsAsync(null);
        GifSearchBox.Focus(FocusState.Programmatic);
    }

    private async void OnGifSearchKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter) await LoadGifsAsync(GifSearchBox.Text.Trim());
    }

    /// <summary>Trending when the query is empty. The client talks to GIPHY directly; only the chosen URL is sent.</summary>
    private async Task LoadGifsAsync(string? query)
    {
        if (BuildKeys.Giphy is not { } key) return;
        GifSearchBox.Header = query is { Length: > 0 } ? $"Searching “{query}”…" : "Trending";
        try
        {
            var giphy = new GiphyClient(key, Http);
            var results = query is { Length: > 0 } ? await giphy.SearchAsync(query) : await giphy.TrendingAsync();
            GifResults.ItemsSource = results.Select(r => new GifTile(r)).ToList();
            GifSearchBox.Header = results.Count == 0 ? "No GIFs found" : query is { Length: > 0 } ? null : "Trending";
            _gifsLoaded = true;
        }
        catch (HttpRequestException ex) when (ex.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
        {
            GifSearchBox.Header = "GIF search isn't working right now. You can paste a GIF link into the message box instead.";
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
