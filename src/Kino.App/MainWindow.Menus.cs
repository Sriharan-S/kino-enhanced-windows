using Kino.Core;
using Kino.Core.Chat;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Kino;

/// <summary>
/// Menus, the side panel's pop-ups and animated GIFs (0.6.2, from the owner's two crashes in XAML with the chat open):
/// menus made in code are shown through <see cref="ShowMenu"/>, which logs the item chosen (its words, people's and roles'
/// names left out) and keeps the open ones, so closing the side panel can close them with the GIF and emoji pickers and
/// any tooltip first; the chat's GIFs play only while the chat is in view, and the GIF picker's only while it is open.
/// List rows get their accessible name on the row itself (screen readers and the click log); the log names a row by its
/// list, position and that name, except a chat message (by position only: its name holds what it says).
/// </summary>
public sealed partial class MainWindow
{
    private readonly HashSet<FlyoutBase> _openMenus = [];

    /// <summary>Shows a menu made in code: its choices are logged, and it is closed with the side panel.</summary>
    /// <param name="name">What the menu is, for the log ("viewer", "playlist item").</param>
    /// <param name="redact">Names that may appear in item words (a person, a role): the log has "…" instead.</param>
    private void ShowMenu(MenuFlyout menu, string name, FrameworkElement anchor, Windows.Foundation.Point? at = null, IEnumerable<string?>? redact = null)
    {
        var names = redact?.ToList() ?? [];
        LogMenuChoices(menu.Items, name, names);
        menu.Opened += (_, _) => { _openMenus.Add(menu); Log.Info("ui", $"menu opens: {name}"); };
        menu.Closed += (_, _) => _openMenus.Remove(menu);
        if (at is { } p) menu.ShowAt(anchor, p);
        else menu.ShowAt(anchor);
    }

    /// <summary>Each item's click goes to the log as "menu &lt;name&gt;: &lt;its words&gt;" (sub-menus included).</summary>
    private static void LogMenuChoices(IList<MenuFlyoutItemBase> items, string name, IReadOnlyList<string?> redact)
    {
        foreach (var item in items)
        {
            if (item is MenuFlyoutSubItem sub) LogMenuChoices(sub.Items, name, redact);
            else if (item is MenuFlyoutItem mi)
            {
                string words = LogText.Redact(mi.Text, redact);
                mi.Click += (_, _) => Log.Info("use", $"menu {name}: {words}");
            }
        }
    }

    /// <summary>
    /// The side panel starts to close: its pickers, menus and any tooltip close first, and the chat's GIFs stop. Nothing
    /// that belongs to the panel stays open over a column that collapses.
    /// </summary>
    private void HidePanelPopups()
    {
        try
        {
            if (GifFlyout.IsOpen) GifFlyout.Hide();
            if (EmojiFlyout.IsOpen) EmojiFlyout.Hide();
            foreach (var menu in _openMenus.ToList()) menu.Hide();
            if (Root.XamlRoot is { } root)
                foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(root))
                    if (popup.Child is ToolTip { IsOpen: true } tip) tip.IsOpen = false;
            SetChatGifsPlaying(false);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Log.Exception("ui", e, "closing the side panel's pop-ups failed", LogLevel.Warn);
        }
    }

    /// <summary>The chat's GIFs play while the chat is in view (the panel open on Chat), and stop otherwise.</summary>
    private void UpdateChatGifs() => SetChatGifsPlaying(ChatVisible);

    private bool _chatGifsPlaying; // the panel starts folded: GIFs added meanwhile wait (AppendChat)

    private void SetChatGifsPlaying(bool play)
    {
        if (play == _chatGifsPlaying) return;
        _chatGifsPlaying = play;
        foreach (var row in _chatItems)
            if (row.GifSource is BitmapImage b) SetGifPlaying(b, play);
    }

    /// <summary>Starts or stops an animated GIF (one not loaded yet starts or not when it arrives).</summary>
    private static void SetGifPlaying(BitmapImage b, bool play)
    {
        try
        {
            if (b.AutoPlay != play) b.AutoPlay = play;
            if (!b.IsAnimatedBitmap) return;
            if (play && !b.IsPlaying) b.Play();
            else if (!play && b.IsPlaying) b.Stop();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Log.Exception("chat", e, "starting or stopping a GIF failed", LogLevel.Warn);
        }
    }

    /// <summary>The GIF picker closed: its GIFs stop (they play again when it opens).</summary>
    private void SetPickerGifsPlaying(bool play)
    {
        if (GifResults.ItemsSource is not IEnumerable<GifTile> tiles) return;
        foreach (var t in tiles)
            if (t.Preview is BitmapImage b) SetGifPlaying(b, play);
    }

    // ---- List rows -----------------------------------------------------------------------------------------

    /// <summary>
    /// Each list's rows carry their accessible name on the row (the ListViewItem), not only on the template inside it, so a
    /// screen reader reads it on the row. Called once at start.
    /// </summary>
    private void NameListRows()
    {
        foreach (var list in new ListViewBase[] { ViewersList, ChatList, PlaylistList, LobbyList, ChaptersList, GifResults, EmojiGrid })
            list.ContainerContentChanging += (_, a) =>
            {
                if (a.ItemContainer is not { } row) return;
                string? name = a.Item switch
                {
                    ChatRow c => c.AccessibleName,
                    ViewerRow v => v.AccessibleName,
                    PlaylistRow p => p.AccessibleName,
                    LobbyRow l => l.AccessibleName,
                    ChapterItem c => c.Row.AccessibleName,
                    GifTile g => g.Title,
                    EmojiEntry e => e.Name,
                    _ => null,
                };
                if (name is null) row.ClearValue(AutomationProperties.NameProperty);
                else AutomationProperties.SetName(row, name);
            };
    }

    /// <summary>
    /// For the click log: a row is "&lt;its list&gt; row &lt;n&gt;: &lt;its accessible name&gt;" ("Playlist row 3: film.mkv, 1:42:00…",
    /// cut at 60), and a chat message only "Messages row &lt;n&gt;": its name holds what it says, which never goes to the log.
    /// </summary>
    private string? ListRowName(DependencyObject element)
    {
        if (element is not SelectorItem item || ItemsControl.ItemsControlFromItemContainer(item) is not ListViewBase list) return null;
        int index = list.IndexFromContainer(item);
        string listName = AutomationProperties.GetName(list) is { Length: > 0 } n ? n : list.Name;
        string row = index >= 0 ? $"{listName} row {index + 1}" : $"{listName} row";
        if (list == ChatList) return row;
        string name = ControlName(item);
        return name == "(unnamed)" ? row : $"{row}: {name}";
    }
}
