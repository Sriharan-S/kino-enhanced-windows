using Kino.Core.Chat;
using Kino.Core.Protocol;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Kino;

/// <summary>
/// Sending reactions (§18.3, owner request 2026-12-12): the quick bar is the eight this profile uses most
/// (<see cref="Reactions.Quick"/>, counted on this PC), and where the theatre lists <c>react.emoji</c> a More… button opens
/// a searchable picker of every emoji, by category, from Kino's own list (<see cref="EmojiCatalog"/>). Windows' emoji panel
/// (Win + .) can fill the small box under it too, but the picker works without it. Reactions received are shown as sent,
/// whatever the emoji (MainWindow.Chat.cs, ShowReaction).
/// </summary>
public sealed partial class MainWindow
{
    private string? _emojiGroup;
    private readonly List<Button> _emojiGroupButtons = [];

    private bool AnyEmoji => _session?.Supports(ProtocolInfo.Features.ReactEmoji) == true;

    /// <summary>The quick bar for the current screen: rebuilt on joining and after each reaction sent.</summary>
    private void BuildReactionBar()
    {
        ReactionBar.Children.Clear();
        foreach (string emoji in Reactions.Quick(_prefs.ReactionUses, AnyEmoji))
        {
            string name = EmojiCatalog.BuiltIn.All.FirstOrDefault(x => x.Emoji == emoji)?.Name ?? emoji;
            var b = new Button
            {
                Content = new TextBlock { Text = emoji, FontSize = 16, FontFamily = new FontFamily("Segoe UI Emoji") },
                Width = 28,
                Height = 32,
                Padding = new Thickness(0),
                MinWidth = 0,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), // flat; Fluent's hover fill still shows
                BorderThickness = new Thickness(0),
            };
            AutomationProperties.SetName(b, $"React with {name}");
            ToolTipService.SetToolTip(b, name);
            b.Click += async (_, _) => await SendReactionAsync(emoji);
            ReactionBar.Children.Add(b);
        }
        MoreReactionsButton.Visibility = AnyEmoji ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// Sends a reaction and counts it for the quick bar (this profile). The bar is worked out again only after a pick from
    /// the picker (<paramref name="fromPicker"/>), never after a quick-bar click, so a button never moves under the pointer
    /// (the shared rule, [[Reference-Chat-and-Notices]] §6).
    /// </summary>
    private async Task SendReactionAsync(string emoji, bool fromPicker = false)
    {
        if (_session is not { } s || !s.Can(Permissions.ChatReact)) return;
        if (!AnyEmoji && !Reactions.Legacy.Contains(emoji)) return; // an older theatre takes only the eight
        Reactions.Record(_prefs.ReactionUses, emoji, DateTimeOffset.UtcNow);
        _prefs.Save(_prefsFile);
        await s.ReactAsync(emoji);
        if (fromPicker) BuildReactionBar();
    }

    // ---- The emoji picker ----------------------------------------------------------------------------

    private void OnEmojiFlyoutOpening(object sender, object e)
    {
        var catalog = EmojiCatalog.BuiltIn;
        if (_emojiGroupButtons.Count == 0)
        {
            foreach (string group in catalog.Groups)
            {
                string first = catalog.InGroup(group).First().Emoji;
                var b = new Button
                {
                    Content = new TextBlock { Text = first, FontSize = 16, FontFamily = new FontFamily("Segoe UI Emoji") },
                    Width = 34,
                    Height = 32,
                    Padding = new Thickness(0),
                    MinWidth = 0,
                    Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                    BorderThickness = new Thickness(0),
                    Tag = group,
                };
                AutomationProperties.SetName(b, group);
                ToolTipService.SetToolTip(b, group);
                b.Click += (_, _) => ShowEmojiGroup(group);
                _emojiGroupButtons.Add(b);
                EmojiGroupBar.Children.Add(b);
            }
        }
        EmojiSearchBox.Text = "";
        EmojiTypeBox.Text = "";
        ShowEmojiGroup(_emojiGroup ?? catalog.Groups[0]);
    }

    private void ShowEmojiGroup(string group)
    {
        _emojiGroup = group;
        if (EmojiSearchBox.Text.Length > 0) EmojiSearchBox.Text = ""; // a category clears the search
        EmojiGrid.ItemsSource = EmojiCatalog.BuiltIn.InGroup(group).ToList();
        foreach (var b in _emojiGroupButtons)
        {
            bool on = (string)b.Tag == group;
            if (on) b.Background = (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"];
            else b.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            AutomationProperties.SetName(b, on ? $"{group}, shown" : group);
        }
    }

    private void OnEmojiSearchChanged(object sender, TextChangedEventArgs e)
    {
        string q = EmojiSearchBox.Text;
        if (q.Trim().Length == 0)
        {
            EmojiGrid.ItemsSource = EmojiCatalog.BuiltIn.InGroup(_emojiGroup ?? EmojiCatalog.BuiltIn.Groups[0]).ToList();
            return;
        }
        EmojiGrid.ItemsSource = EmojiCatalog.BuiltIn.Search(q).ToList();
    }

    private async void OnEmojiClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not EmojiEntry entry) return;
        EmojiFlyout.Hide();
        await SendReactionAsync(entry.Emoji, fromPicker: true);
    }

    private async void OnEmojiTypeKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter) return;
        e.Handled = true;
        await SendTypedEmojiAsync();
    }

    private async void OnEmojiTypeSend(object sender, RoutedEventArgs e) => await SendTypedEmojiAsync();

    /// <summary>The box under the picker (e.g. filled from Win + .): one emoji is sent; anything else is explained.</summary>
    private async Task SendTypedEmojiAsync()
    {
        string text = EmojiTypeBox.Text.Trim();
        if (!Reactions.IsOneEmoji(text))
        {
            EmojiTypeBox.PlaceholderText = "Just one emoji (Win + . opens Windows' emoji panel)";
            EmojiTypeBox.Text = "";
            return;
        }
        EmojiFlyout.Hide();
        await SendReactionAsync(text, fromPicker: true);
    }
}
