using Kino.Core;
using Kino.Core.Protocol;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Kino;

/// <summary>The viewers side panel: who's here, their roles, and moderation / co-host / role actions.</summary>
public sealed partial class MainWindow
{
    private const double SidePanelWidth = 290;

    private void RenderViewers()
    {
        if (_session is not { } s)
        {
            ViewersList.ItemsSource = null;
            return;
        }
        UpdateRail(); // the viewer count on the rail
        var roles = s.Roles;
        var ordered = s.Viewers
            .OrderByDescending(v => Permissions.RankOf(v, roles))
            .ThenBy(v => v.CoHost ?? int.MaxValue)
            .ThenBy(v => v.Name, StringComparer.CurrentCultureIgnoreCase);
        bool rename = s.Supports(ProtocolInfo.Features.NameSet);
        // Rebuilt in place of the old cards; an open "Change name" flyout is anchored to the list, not a card.
        ViewersList.ItemsSource = ordered.Select(v => new ViewerRow(v, roles, v.Id == s.Self?.Id, _prefs.QuietOf(s.ScreenId, v.Id), rename)).ToList();
        ViewersHeader.Text = $"Viewers ({s.Viewers.Count})";
        UpdateSideTitle();

        var present = s.Viewers.Select(v => v.Id).ToHashSet();
        var away = s.CoHosts.Select((c, i) => (c, i)).Where(x => !present.Contains(x.c.Id)).ToList();
        AwayCoHostsText.Text = "Away: " + string.Join(", ", away.Select(x => $"{x.c.Name} (co-host #{x.i + 1})"));
        AwayCoHostsText.Visibility = away.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        // The page always has the settings (read-only without screen.settings); the invite part only for screen.invite (C-6.11).
        ScreenButton.Content = s.CanInvite ? "Invite & settings…" : "Screen settings…";
        RolesButton.Visibility = s.Can(Permissions.RolesManage) ? Visibility.Visible : Visibility.Collapsed;
        CloseScreenButton.Visibility = LeaveScreenButton.Visibility = s.IsHost ? Visibility.Visible : Visibility.Collapsed;
        ReadyCheckButton.Visibility = s.Can(Permissions.ReadyCheck) ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Shows a rejected action's reason where the user is looking.</summary>
    private void ShowActionError(string message)
    {
        if (_dialog == DialogKind.Roles)
        {
            RolesMessage.Text = message;
            RolesMessage.Visibility = Visibility.Visible;
        }
        else if (_dialog == DialogKind.Screen)
        {
            SettingsMessage.Text = message; // next to the form (C-19.6)
            SettingsMessage.Visibility = Visibility.Visible;
        }
        else
        {
            Toast(message);
        }
    }

    private void OnViewerClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not ViewerRow row || _session is not { Self: { } me } s) return;
        if (ViewersList.ContainerFromItem(e.ClickedItem) is not FrameworkElement anchor) return;
        ShowMenu(BuildViewerMenu(row.Viewer, me), "viewer", anchor, redact: [row.Viewer.Name, .. s.Roles.Select(r => r.Name)]);
    }

    /// <summary>
    /// Offers only what the theatre would allow: permission plus the strictly-below rule; host-only actions for the host.
    /// The theatre enforces it all anyway.
    /// </summary>
    private MenuFlyout BuildViewerMenu(ViewerInfo target, ViewerInfo me)
    {
        var s = _session!;
        var menu = new MenuFlyout { ShouldConstrainToRootBounds = false }; // windowed, so it can overlap the video
        bool self = target.Id == me.Id;
        int myRank = Permissions.RankOf(me, s.Roles);
        bool below = !self && myRank > Permissions.RankOf(target, s.Roles);

        void Add(string text, Func<Task> action, bool enabled = true)
        {
            var item = new MenuFlyoutItem { Text = text, IsEnabled = enabled };
            item.Click += async (_, _) => await action();
            menu.Items.Add(item);
        }

        void Confirm(string text, string confirm, Func<Task> action)
        {
            var sub = new MenuFlyoutSubItem { Text = text };
            var yes = new MenuFlyoutItem { Text = confirm };
            yes.Click += async (_, _) => await action();
            sub.Items.Add(yes);
            menu.Items.Add(sub);
        }

        // Your own card (owner request 2026-12-13): its menu changes your name, where the theatre allows it (C-3.2).
        if (self && s.Supports(ProtocolInfo.Features.NameSet))
            Add("Change your name…", () =>
            {
                ShowRenameFlyout();
                return Task.CompletedTask;
            });

        // Host-only: co-hosts and ownership (§7).
        if (me.IsHost && !self)
        {
            int index = s.CoHosts.ToList().FindIndex(c => c.Id == target.Id);
            if (index < 0)
            {
                Add("Make co-host", () => s.SetCoHostAsync(target.Id, true));
            }
            else
            {
                Add("Remove co-host", () => s.SetCoHostAsync(target.Id, false));
                if (index > 0) Add("Move up (takes over sooner)", () => s.MoveCoHostAsync(target.Id, -1));
                if (index < s.CoHosts.Count - 1) Add("Move down", () => s.MoveCoHostAsync(target.Id, +1));
            }
            Confirm("Make host", $"Yes, make {target.Name} the host (you become co-host #1)", () => s.TransferHostAsync(target.Id));
        }

        // Roles (§8).
        var assignable = s.Roles.Where(r => !r.Builtin && r.Position < myRank).OrderByDescending(r => r.Position).ToList();
        if (below && me.Can(Permissions.RolesAssign) && assignable.Count > 0)
        {
            var sub = new MenuFlyoutSubItem { Text = "Roles" };
            foreach (var role in assignable)
            {
                bool has = target.Roles.Contains(role.Id);
                var item = new ToggleMenuFlyoutItem { Text = role.Name, IsChecked = has };
                item.Click += async (_, _) => await s.AssignRoleAsync(target.Id, role.Id, !has);
                sub.Items.Add(item);
            }
            menu.Items.Add(sub);
        }
        if (below && me.Can(Permissions.RolesManage))
        {
            Add("Permissions…", () =>
            {
                OpenRolesPage(target);
                return Task.CompletedTask;
            });
        }

        // Moderation (§9).
        var moderation = new List<Action>();
        if (below && me.Can(Permissions.ViewersMute))
            moderation.Add(() => Add(target.Muted ? "Unmute chat" : "Mute chat", () => s.MuteAsync(target.Id, !target.Muted)));
        if (below && me.Can(Permissions.ViewersKick))
            moderation.Add(() => Add("Kick (can rejoin)", () => s.KickAsync(target.Id)));
        if (below && me.Can(Permissions.ViewersBan))
            moderation.Add(() => Confirm("Ban", $"Yes, ban {target.Name} from this screen", () => s.BanAsync(target.Id)));
        if (moderation.Count > 0)
        {
            if (menu.Items.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
            foreach (var add in moderation) add();
        }

        // Only for you (C-18.9, C-18.10): nothing is sent.
        if (!self)
        {
            if (menu.Items.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
            AddQuietItems(menu, target.Id);
        }

        if (menu.Items.Count == 0)
        {
            string why = self ? "That's you" : below ? "You don't have permission to manage viewers" : $"{target.Name} ranks the same as or above you";
            Add(why, () => Task.CompletedTask, enabled: false);
        }
        return menu;
    }

    /// <summary>
    /// "Change your name…" in your own card's menu (C-3.2): the web's name dialog as a windowed flyout (a dialog would sit
    /// under the video window). Save keeps the name for this profile (as the lobby's name box does) and sends
    /// <c>name.set</c>; reconnects use it too.
    /// </summary>
    private void ShowRenameFlyout()
    {
        if (_session is not { } s) return;
        var flyout = new Flyout { ShouldConstrainToRootBounds = false, Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.LeftEdgeAlignedTop };
        var box = new TextBox { PlaceholderText = "Name", MaxLength = 32, Text = s.DisplayName, Width = 260 };
        var save = new Button { Content = "Save", Style = (Style)Application.Current.Resources["AccentButtonStyle"], IsEnabled = box.Text.Trim().Length > 0 };
        var cancel = new Button { Content = "Cancel" };
        box.TextChanged += (_, _) => save.IsEnabled = box.Text.Trim().Length > 0;

        async Task SaveAsync()
        {
            if (ScreenSession.CleanName(box.Text) is not { } name) return;
            flyout.Hide();
            NameBox.Text = name;
            SaveName(); // this profile's name from now on (not when --name was given for this run)
            if (_session == s && name != s.DisplayName) await s.SetNameAsync(name);
        }
        save.Click += async (_, _) => await SaveAsync();
        cancel.Click += (_, _) => flyout.Hide();
        box.KeyDown += async (_, k) =>
        {
            if (k.Key != Windows.System.VirtualKey.Enter) return;
            k.Handled = true;
            await SaveAsync();
        };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(new TextBlock { Text = "Your name", Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] });
        panel.Children.Add(new TextBlock { Text = "Shown to others in the screen. Up to 32 characters.", Opacity = 0.75, TextWrapping = TextWrapping.Wrap, MaxWidth = 260 });
        panel.Children.Add(box);
        panel.Children.Add(buttons);
        flyout.Content = panel;
        flyout.Opened += (_, _) =>
        {
            box.Focus(FocusState.Programmatic);
            box.SelectAll();
        };
        flyout.ShowAt(ViewersList); // the list, not the row: rows are rebuilt whenever the viewers change
    }

    private void OnCloseScreenClick(object sender, RoutedEventArgs e)
    {
        if (_session is not { IsHost: true } s) return;
        var menu = new MenuFlyout { ShouldConstrainToRootBounds = false };
        var yes = new MenuFlyoutItem { Text = "Close the screen for everyone" };
        yes.Click += async (_, _) => await s.CloseScreenAsync();
        menu.Items.Add(yes);
        ShowMenu(menu, "close screen", CloseScreenButton);
    }
}
