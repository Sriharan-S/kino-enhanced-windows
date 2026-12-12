using Kino.Core.Media;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Kino;

/// <summary>
/// The home page (the lobby outside a screen; owner relayout 2026-12-12, after the web's lobby): a header with the logo and
/// your name, three action cards (create, join, watch alone), the screens from every theatre with search, filters and the
/// theatres' state, and About with a check for updates, the licence, the source and credits. Lists and joining:
/// MainWindow.Lobby.cs; updates: MainWindow.Updates.cs.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>Below this content width the three cards stack, and About's two columns too.</summary>
    private const double HomeWideWidth = 900;

    private bool? _homeWide;

    private void InitHome()
    {
        HomeCredits.Text = string.Join("\n", Credits.Select(c => "· " + c));
        LobbyPanel.SizeChanged += (_, e) => ApplyHomeLayout(e.NewSize.Width);
        NameBox.TextChanged += (_, _) => UpdateNameChip();
        if (_opt.Profile != "default")
        {
            ProfileText.Text = $"Profile: {_opt.Profile}";
            ProfileText.Visibility = Visibility.Visible;
        }
        UpdateNameChip();
        UpdateAloneCard();
    }

    /// <summary>Three cards side by side on a wide window, stacked on a narrow one (the window is at least 720 wide).</summary>
    private void ApplyHomeLayout(double width)
    {
        bool wide = width >= HomeWideWidth;
        if (_homeWide == wide) return;
        _homeWide = wide;
        var cards = new FrameworkElement[] { CreateCard, JoinCard, AloneCard };
        ActionsGrid.ColumnDefinitions.Clear();
        int columns = wide ? 3 : 1;
        for (int i = 0; i < columns; i++) ActionsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int i = 0; i < cards.Length; i++)
        {
            Grid.SetColumn(cards[i], wide ? i : 0);
            Grid.SetRow(cards[i], wide ? 0 : i);
        }
        AboutGrid.ColumnDefinitions.Clear();
        AboutGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (wide) AboutGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(AboutLinks, wide ? 1 : 0);
        Grid.SetRow(AboutLinks, wide ? 0 : 1);
    }

    // ---- Your name -----------------------------------------------------------------------------------

    private void UpdateNameChip()
    {
        string? name = LocalPrefs.CleanName(NameBox.Text);
        NameChipText.Text = name ?? "Set your name";
        AutomationProperties.SetName(NameChip, name is null ? "Set your name" : $"Your name: {name}. Change it");
    }

    private void OnNameFlyoutOpened(object sender, object e)
    {
        NameBox.Focus(FocusState.Programmatic);
        NameBox.SelectAll();
    }

    private void OnNameSaveClick(object sender, RoutedEventArgs e) => SaveNameFromFlyout();

    private void OnNameBoxKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter) return;
        e.Handled = true;
        SaveNameFromFlyout();
    }

    private void SaveNameFromFlyout()
    {
        if (LocalPrefs.CleanName(NameBox.Text) is { } name) NameBox.Text = name;
        SaveName();
        UpdateNameChip();
        NameFlyout.Hide();
    }

    // ---- Watch alone ---------------------------------------------------------------------------------

    /// <summary>"Back to video" while something plays alone (C-13.22); a screen created next starts with that file.</summary>
    private void UpdateAloneCard()
    {
        bool alone = _session is null && _loadedFileName is not null;
        AloneNow.Visibility = alone ? Visibility.Visible : Visibility.Collapsed;
        AloneNowText.Text = alone ? $"Playing: {_loadedFileName}" : "";
        ToolTipService.SetToolTip(AloneNowText, alone ? _loadedFileName : null);
    }

    private void OnBackToVideoClick(object sender, RoutedEventArgs e) => ShowPage(Page.Video);

    /// <summary>Enter in the screen name box creates the screen, as the button does.</summary>
    private void OnScreenNameKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter || !CreateButton.IsEnabled) return;
        e.Handled = true;
        OnCreateClick(CreateButton, new RoutedEventArgs());
    }
}
