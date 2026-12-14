using Kino.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;

namespace Kino;

/// <summary>
/// About Kino (C-20.7, the web's and Android's dialog): version, licence, source, what stays on this PC and what is
/// shared, and credits. Opened from the lobby, where the video window is hidden, so the dialog is never under it.
/// </summary>
public sealed partial class MainWindow
{
    private const string SourceUrl = "https://github.com/" + Updates.Repository;
    private const string MainRepoUrl = "https://github.com/Sriharan-S/kino-enhanced";

    private static readonly string[] Credits =
    [
        "mpv and FFmpeg, through libmpv (under their own free-software licences; libmpv: GPL v2 or later)",
        ".NET and the Windows App SDK (WinUI 3) by Microsoft (MIT licence) · Fluent System Icons by Microsoft (MIT licence)",
        "YouTube videos play through yt-dlp (Unlicense, public domain) with the QuickJS-ng JavaScript engine (MIT licence), or in YouTube's own player (in Microsoft Edge WebView2) when Kino can't open them directly, under YouTube's terms · GIF search by GIPHY",
        "Theatres run on Cloudflare Workers",
    ];

    private bool _aboutOpen;

    private async void OnAboutClick(object sender, RoutedEventArgs e)
    {
        if (_aboutOpen || _updateDialogOpen) return; // one ContentDialog at a time
        if (_page != Page.Lobby) ShowLobby(true); // the dialog would sit under the video window
        _aboutOpen = true;
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = Root.XamlRoot,
                Title = "About Kino",
                Content = new ScrollViewer { MaxHeight = 440, Content = AboutContent(), VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
                CloseButtonText = "Close",
                DefaultButton = ContentDialogButton.Close,
            };
            await dialog.ShowAsync();
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // Another dialog was already open: nothing to do.
        }
        finally
        {
            _aboutOpen = false;
        }
    }

    private static StackPanel AboutContent()
    {
        var panel = new StackPanel { Spacing = 8, MaxWidth = 460 };

        var version = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        version.Inlines.Add(new Run { Text = "Kino", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        version.Inlines.Add(new Run { Text = $" for Windows, version {Updates.CurrentVersion}." });
        panel.Children.Add(version);

        var licence = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13 };
        licence.Inlines.Add(new Run { Text = "Free software under the " });
        licence.Inlines.Add(Link("GNU GPL, version 3 or later", $"{SourceUrl}/blob/main/LICENSE"));
        licence.Inlines.Add(new Run { Text = ". Source: " });
        licence.Inlines.Add(Link("kino-enhanced-windows", SourceUrl));
        licence.Inlines.Add(new Run { Text = "; theatres and docs: " });
        licence.Inlines.Add(Link("kino-enhanced", MainRepoUrl));
        licence.Inlines.Add(new Run { Text = ". " });
        licence.Inlines.Add(Link("What's new", $"{SourceUrl}/blob/main/CHANGELOG.md"));
        panel.Children.Add(licence);

        Section(panel, "Stays on this PC",
            "The files you play (Kino never sends video), a random device key (screens get a different token made from it, so " +
            "they can't link you), your name, the screens you've joined, where you left each video, and your settings: sync " +
            "offset, picture, volume and subtitles.");
        Section(panel, "Shared with the theatre and your screen",
            "Your name, the kind of device, your sync status and ping, chat and reactions, the names and lengths of files you " +
            "add to the playlist, links you add, and subtitle files you choose to share.");
        Section(panel, "Credits", string.Join("\n", Credits.Select(c => "· " + c)));
        return panel;
    }

    private static void Section(StackPanel panel, string heading, string text)
    {
        panel.Children.Add(new TextBlock { Text = heading, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"], Margin = new Thickness(0, 8, 0, 0) });
        panel.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 13, Opacity = 0.8, IsTextSelectionEnabled = true });
    }

    private static Hyperlink Link(string text, string url)
    {
        var link = new Hyperlink { NavigateUri = new Uri(url) };
        link.Inlines.Add(new Run { Text = text });
        return link;
    }
}
