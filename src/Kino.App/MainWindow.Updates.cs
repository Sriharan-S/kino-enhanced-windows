using Kino.Core;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Kino;

/// <summary>
/// The in-app updater's window side. Checks GitHub 5 s after start and every 6 hours; a newer release shows a notice on
/// the home page and, once per version and launch, a pop-up — only on the home page, outside a screen and with nothing
/// playing alone (owner request 2026-12-13, <see cref="UpdatePrompt"/>), so it never interrupts a film: found while
/// watching, it waits until the home page shows. Check for updates (and the notice's Update) always show it.
/// "Update now" downloads, checks and installs it, then Kino starts again.
/// </summary>
public sealed partial class MainWindow
{
    private static readonly TimeSpan UpdateCheckEvery = TimeSpan.FromHours(6);
    private static readonly HttpClient UpdateHttp = new() { Timeout = Timeout.InfiniteTimeSpan }; // downloads stop on a stall instead

    /// <summary>Tests only: check as if this were an older version (KINO_UPDATE_AS=0.0.1), to update to the current release.</summary>
    private static readonly string CompareVersion = Environment.GetEnvironmentVariable("KINO_UPDATE_AS") is { } v && SemVer.TryParse(v, out _) ? v : Updates.CurrentVersion;

    private Updates.Release? _update;
    private string? _promptedVersion; // the pop-up shows once per version per launch
    private bool _updateDialogOpen;
    private ContentDialog? _offerDialog; // the automatic offer, while it shows (withdrawn if the home page goes)
    private bool _offerManual;
    private bool _updating;
    private DispatcherQueueTimer? _updateTimer;
    private Action? _updateBarAction;

    private async Task CheckForUpdatesAsync()
    {
        VersionText.Text = $"Kino for Windows, version {Updates.CurrentVersion}";
        Updater.CleanUp();
        ShowUpdateOutcome();
        if (!_settings.CheckForUpdates) return;
        await Task.Delay(TimeSpan.FromSeconds(5)); // don't compete with joining at startup
        await CheckNowAsync(manual: false);
        _updateTimer = _ui.CreateTimer();
        _updateTimer.Interval = UpdateCheckEvery;
        _updateTimer.Tick += async (_, _) => await CheckNowAsync(manual: false);
        _updateTimer.Start();
    }

    /// <summary>After an update: "Kino updated to X" once, or why the portable update couldn't finish.</summary>
    private void ShowUpdateOutcome()
    {
        string current = Updates.CurrentVersion;
        if (File.Exists(Updater.FailedMarker))
        {
            try { File.Delete(Updater.FailedMarker); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            ShowUpdateBar(InfoBarSeverity.Warning, "The update couldn't be finished",
                "Kino's files couldn't be replaced. Download the new version from the release page.", "Open release page",
                () => _ = Windows.System.Launcher.LaunchUriAsync(Updates.LatestReleasePage));
        }
        else if (_settings.LastVersion is { } last && SemVer.Compare(current, last) > 0)
        {
            ShowUpdateBar(InfoBarSeverity.Success, $"Kino updated to {current}", $"You had {last}.", "What's new",
                () => _ = Windows.System.Launcher.LaunchUriAsync(new Uri($"https://github.com/{Updates.Repository}/releases/tag/v{current}")));
        }
        if (_settings.LastVersion != current)
        {
            _settings.LastVersion = current;
            SaveSettings();
        }
    }

    private bool _checkRunning, _checkAsked;

    /// <summary>
    /// One check at a time (0.6.2: the automatic check and a click could run two at once). Every check shows in Check for
    /// updates (a ring and "Checking…", the automatic one too, so it can't be clicked meanwhile); a click while one runs is
    /// answered by that one, as if it had been asked for.
    /// </summary>
    private async Task CheckNowAsync(bool manual)
    {
        if (_updating) return;
        if (manual)
        {
            _checkAsked = true;
            UpdateStatusText.Visibility = Visibility.Collapsed;
        }
        if (_checkRunning) return;
        _checkRunning = true;
        SetButtonBusy(CheckUpdatesButton, "Checking…"); // a ring in the button, as Join and Create (0.6.1)
        Updates.Check check;
        try
        {
            check = await Updates.CheckAsync(Http, CompareVersion);
        }
        finally
        {
            _checkRunning = false;
            SetButtonBusy(CheckUpdatesButton, null);
            CheckUpdatesButton.IsEnabled = true;
        }
        manual = _checkAsked;
        _checkAsked = false;
        Diag.Add("update", check.Failed ? "check failed" : $"latest newer: {check.Newer?.Version ?? "none"}");
        if (check.Newer is { } release)
        {
            _update = release;
            ShowUpdateBar(InfoBarSeverity.Informational, $"Kino {release.Version} is available", $"You have {CompareVersion}.",
                "Update", () => _ = OfferUpdateAsync(manual: true));
            VersionText.Text = $"Kino for Windows, version {CompareVersion} · {release.Version} available";
            if (manual) ShowUpdateStatus($"Kino {release.Version} is available.");
            if (manual) await OfferUpdateAsync(manual: true);
            else MaybeOfferUpdate();
        }
        else if (manual)
        {
            // Plain words either way (C-19.1): the result next to the button, where the check was asked for.
            ShowUpdateStatus(check.Failed
                ? "Couldn't check for updates: Kino couldn't reach GitHub. Check your connection and try again."
                : $"You're up to date ({Updates.CurrentVersion}).");
        }
    }

    /// <summary>
    /// The automatic pop-up: only on the home page, outside a screen, with nothing playing alone and nothing else open; not
    /// for a skipped version; once per launch. Called when the home page shows and on each chrome tick there.
    /// </summary>
    private void MaybeOfferUpdate()
    {
        if (_update is not { } u || _promptedVersion == u.Version || _settings.SkippedVersion == u.Version) return;
        if (!UpdatePrompt.CanPopUp(_page == Page.Lobby, _session is not null, IsPlaying, _updateDialogOpen || _aboutOpen || _updating || _dialog != DialogKind.None))
            return;
        _ = OfferUpdateAsync(manual: false);
    }

    /// <summary>The home page went away (a file opened, a screen joined) while the automatic offer showed: it goes, and comes back later.</summary>
    private void WithdrawUpdateOffer()
    {
        if (_offerDialog is not { } d || !UpdatePrompt.Withdraw(true, _offerManual, _page == Page.Lobby, _session is not null)) return;
        _promptedVersion = null; // offered again on the home page
        d.Hide();
    }

    private async Task OfferUpdateAsync(bool manual)
    {
        if (_update is not { } release || _updateDialogOpen || _aboutOpen || _updating) return;
        _promptedVersion = release.Version; // first: showing the lobby below offers it again otherwise
        if (_page != Page.Lobby) ShowPage(Page.Lobby); // asked for (manual): dialogs can't draw over the video window

        string? asset = Updater.AssetForThisCopy();
        string? cantUpdate = asset is null || release.Find(asset) is null || release.Find(Updater.SumsName) is null
            ? "This release has no file for this copy of Kino; download it from the release page."
            : KinoPaths.IsPortable && !Updater.CanWrite(AppContext.BaseDirectory)
                ? "Kino's folder can't be written to, so this copy can't update itself; download it from the release page."
                : null;

        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(new TextBlock { Text = $"You have {CompareVersion}.", TextWrapping = TextWrapping.Wrap });
        string notes = Updater.PlainNotes(release.Notes);
        if (notes.Length > 0)
        {
            panel.Children.Add(new TextBlock { Text = "What's new", Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] });
            panel.Children.Add(new ScrollViewer
            {
                MaxHeight = 260,
                Content = new TextBlock { Text = notes, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true },
            });
        }
        if (cantUpdate is not null) panel.Children.Add(new TextBlock { Text = cantUpdate, TextWrapping = TextWrapping.Wrap, Opacity = 0.8 });
        if (_session is not null) panel.Children.Add(new TextBlock { Text = "Updating leaves the screen you're in.", TextWrapping = TextWrapping.Wrap, Opacity = 0.8 });

        // One dialog for the whole flow (WinUI allows one ContentDialog at a time, and a second one shown right after the
        // first closes can be refused): offer → downloading → starting the update, or → failed.
        var stage = UpdateStage.Offer;
        var cts = new CancellationTokenSource(); // not disposed: the download may still be finishing after the dialog closes
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = $"Kino {release.Version} is available",
            Content = panel,
            PrimaryButtonText = cantUpdate is null ? "Update now" : "Open release page",
            SecondaryButtonText = manual ? "" : "Skip this version",
            CloseButtonText = "Later",
            DefaultButton = ContentDialogButton.Primary,
        };
        dialog.PrimaryButtonClick += (sender, args) =>
        {
            if (stage != UpdateStage.Offer || cantUpdate is not null) return; // "Open release page": close, opened below
            args.Cancel = true; // stay open and show the download
            stage = UpdateStage.Downloading;
            _ = DownloadAndApplyAsync();
        };
        dialog.Closing += (_, args) =>
        {
            if (stage == UpdateStage.Applying) args.Cancel = true; // Esc while the update starts
            else if (stage == UpdateStage.Downloading) cts.Cancel(); // Cancel or Esc while downloading
        };

        async Task DownloadAndApplyAsync()
        {
            _updating = true;
            var status = new TextBlock { Text = "Downloading…", TextWrapping = TextWrapping.Wrap };
            var bar = new ProgressBar { Minimum = 0, Maximum = 100, IsIndeterminate = true };
            var progressPanel = new StackPanel { Spacing = 12, MinWidth = 320 };
            progressPanel.Children.Add(status);
            progressPanel.Children.Add(bar);
            dialog.Title = $"Updating to Kino {release.Version}";
            dialog.Content = progressPanel;
            dialog.PrimaryButtonText = dialog.SecondaryButtonText = "";
            dialog.CloseButtonText = "Cancel";
            string? error = null;
            try
            {
                var progress = new Progress<double>(f =>
                {
                    bar.IsIndeterminate = false;
                    bar.Value = f * 100;
                    status.Text = $"Downloading… {f:P0}";
                });
                string path = await Updater.DownloadAsync(UpdateHttp, release, asset!, progress, cts.Token);
                stage = UpdateStage.Applying;
                dialog.CloseButtonText = "";
                bar.IsIndeterminate = true;
                status.Text = KinoPaths.IsPortable ? "Restarting Kino…" : "Starting the installer… Kino will close and start again.";
                Diag.Add("update", $"downloaded {asset} {release.Version}; applying");
                await LeaveSessionAsync();
                if (KinoPaths.IsPortable) Updater.StartPortableUpdate(path, AppContext.BaseDirectory, Environment.ProcessId);
                else Updater.StartInstaller(path);
                stage = UpdateStage.Done;
                dialog.Hide(); // the window closes after ShowAsync returns
                return;
            }
            catch (OperationCanceledException)
            {
                Diag.Add("update", "cancelled");
                _updating = false;
                return; // the dialog is already closing
            }
            catch (UpdateException e)
            {
                error = e.Message;
            }
            catch (Exception e)
            {
                error = "Something went wrong: " + e.Message;
            }
            Diag.Add("update", $"failed: {error}");
            _updating = false;
            stage = UpdateStage.Failed;
            dialog.Title = "Couldn't update Kino";
            dialog.Content = new TextBlock { Text = error + "\n\nYou can also download the new version from the release page.", TextWrapping = TextWrapping.Wrap };
            dialog.PrimaryButtonText = "Open release page";
            dialog.CloseButtonText = "Close";
        }

        _updateDialogOpen = true;
        _offerDialog = dialog;
        _offerManual = manual;
        bool withdrawn = false;
        dialog.Closing += (_, _) => withdrawn = stage == UpdateStage.Offer && _promptedVersion is null;
        ContentDialogResult result;
        try { result = await dialog.ShowAsync(); }
        finally
        {
            _updateDialogOpen = false;
            _offerDialog = null;
        }
        if (withdrawn) return; // the home page went away: offered again when it's back

        if (stage == UpdateStage.Done)
        {
            Close(); // the installer (or the portable script) starts Kino again
        }
        else if (result == ContentDialogResult.Secondary && stage == UpdateStage.Offer)
        {
            _settings.SkippedVersion = release.Version;
            SaveSettings();
        }
        else if (result == ContentDialogResult.Primary && (stage == UpdateStage.Failed || cantUpdate is not null))
        {
            await Windows.System.Launcher.LaunchUriAsync(release.Page);
        }
    }

    private enum UpdateStage { Offer, Downloading, Applying, Done, Failed }

    private void ShowUpdateBar(InfoBarSeverity severity, string title, string message, string? action, Action? onAction)
    {
        UpdateBar.Severity = severity;
        UpdateBar.Title = title;
        UpdateBar.Message = message;
        _updateBarAction = onAction;
        UpdateBarButton.Content = action ?? "";
        UpdateBarButton.Visibility = action is null ? Visibility.Collapsed : Visibility.Visible;
        UpdateBar.IsOpen = true;
    }

    private void OnUpdateBarClick(object sender, RoutedEventArgs e) => _updateBarAction?.Invoke();

    private async void OnCheckUpdatesClick(object sender, RoutedEventArgs e) => await CheckNowAsync(manual: true);

    /// <summary>The home page's line under Check for updates (read out by screen readers as it changes).</summary>
    private void ShowUpdateStatus(string text)
    {
        UpdateStatusText.Text = text;
        UpdateStatusText.Visibility = Visibility.Visible;
        Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.FromElement(UpdateStatusText)
            ?.RaiseAutomationEvent(Microsoft.UI.Xaml.Automation.Peers.AutomationEvents.LiveRegionChanged);
    }

    private void SaveSettings()
    {
        try { _settings.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* still works for this run */ }
    }
}
