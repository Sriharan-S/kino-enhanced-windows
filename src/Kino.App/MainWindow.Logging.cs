using Kino.Core;
using Kino.Core.Media;
using Kino.Player;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace Kino;

/// <summary>
/// What the window adds to the log file (0.6.1, <see cref="AppLog"/>): the PC's graphics and displays, which button or
/// menu was used (its name only, never what was typed), page, dialog and side panel changes, and the tracks. Also the
/// audio track a viewer picked for an item, picked again when the item's file loads again (only if it has that track).
/// </summary>
public sealed partial class MainWindow
{
    private void LogSystem()
    {
        try
        {
            foreach (var line in DisplayHdr.Describe()) Log.Info("app", $"graphics: {line}");
            Log.Info("app", $"window: display HDR {(DisplayHdr.IsOn(_hwnd) ? "on" : "off")}, scale {GetDpiForWindow(_hwnd) / 96.0:0.##}, " +
                            $"animations {(Anim.Enabled ? "on" : "off")}, WebView2 {YouTubePlayer.RuntimeVersion() ?? "not installed"}");
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Log.Exception("app", e, "describing the PC failed", LogLevel.Warn);
        }
        // Which control was used: clicks and Enter/Space on buttons, toggles, tabs and list items in the window, the
        // fullscreen bars and the flyouts (0.6.2: they live in pop-ups, outside the window's tree); menus log their own
        // items (ShowMenu). Handled events too, so every click is seen.
        foreach (var el in new UIElement[] { Root, TopBar, TransportBar })
            WatchUse(el);
        foreach (var f in new Flyout[] { PictureFlyout, SubtitlesFlyout, AudioFlyout, BoostFlyout, EmojiFlyout, ChaptersFlyout, GifFlyout })
            if (f.Content is UIElement content) WatchUse(content);
        if (AddButton.Flyout is MenuFlyout add) LogMenuChoices(add.Items, "add", []);
        NameListRows();
    }

    private object? _lastUseEvent;
    private DependencyObject? _pressedControl;
    private string? _pressedName;

    /// <summary>Logs the controls used inside <paramref name="element"/> (each event once, also where trees nest).</summary>
    private void WatchUse(UIElement element)
    {
        // The label as it was when pressed: a click can change it ("Check for updates" becomes "Checking…").
        element.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            _pressedControl = UsedControl(e.OriginalSource as DependencyObject);
            _pressedName = _pressedControl is FrameworkElement fe ? UseName(fe) : null;
        }), true);
        element.AddHandler(UIElement.TappedEvent, new TappedEventHandler((_, e) =>
        {
            if (ReferenceEquals(e, _lastUseEvent)) return;
            _lastUseEvent = e;
            var control = UsedControl(e.OriginalSource as DependencyObject);
            LogUse("click", control, ReferenceEquals(control, _pressedControl) ? _pressedName : null);
        }), true);
        element.AddHandler(UIElement.KeyUpEvent, new KeyEventHandler((_, e) =>
        {
            if (e.Key is not (Windows.System.VirtualKey.Enter or Windows.System.VirtualKey.Space) || ReferenceEquals(e, _lastUseEvent)) return;
            _lastUseEvent = e;
            LogUse($"key {e.Key}", UsedControl(FocusManager.GetFocusedElement(Root.XamlRoot) as DependencyObject));
        }), true);
    }

    /// <summary>The control an input landed on: the nearest button, toggle, tab, list row, slider or drop-down; none in text entry.</summary>
    private static FrameworkElement? UsedControl(DependencyObject? source)
    {
        for (var e = source; e is not null; e = VisualTreeHelper.GetParent(e))
        {
            if (e is TextBox or PasswordBox or AutoSuggestBox or RichEditBox) return null; // typing, not a control to name
            // A track or subtitle choice is logged by its number and language when picked (its words can hold a name).
            if (e is RadioButton) return null;
            if (e is ButtonBase or ToggleSwitch or SelectorItem or SelectorBarItem or Slider or ComboBox or MenuFlyoutItemBase) return e as FrameworkElement;
        }
        return null;
    }

    /// <summary>"click: Join (Button)": the control's name (<see cref="UseName"/>) and type.</summary>
    private void LogUse(string how, FrameworkElement? control, string? nameWhenPressed = null)
    {
        if (control is null) return;
        Log.Info("use", $"{how}: {nameWhenPressed ?? UseName(control)} ({control.GetType().Name})");
    }

    /// <summary>A list row by its list, position and name (a chat message by position only); anything else by <see cref="ControlName"/>.</summary>
    private string UseName(FrameworkElement e) => ListRowName(e) ?? ControlName(e);

    internal static string ControlName(FrameworkElement e)
    {
        string? name = AutomationProperties.GetName(e);
        if (string.IsNullOrWhiteSpace(name)) name = e is ContentControl { Content: string s } ? s : null;
        if (string.IsNullOrWhiteSpace(name) && e is MenuFlyoutItem item) name = item.Text;
        if (string.IsNullOrWhiteSpace(name)) name = e.Name;
        if (string.IsNullOrWhiteSpace(name)) name = "(unnamed)";
        return name.Length > 60 ? name[..60] + "…" : name;
    }

    // ---- Tracks ----------------------------------------------------------------------------------------

    /// <summary>The audio track picked per item (screen item id, or the file's key alone). Local; this run only.</summary>
    private readonly Dictionary<string, int> _audioChoices = [];
    private bool _reapplyAudio;
    private string? _switchingTo; // "audio 2" or "subtitles" while a switch is on its way (the flyouts say so)

    /// <summary>The file loaded: the viewer's audio choice for this item goes back on once the tracks are known.</summary>
    private void ReapplyAudioChoiceSoon()
    {
        _reapplyAudio = true;
        TryReapplyAudio(_player.AllTracks);
    }

    private void TryReapplyAudio(IReadOnlyList<MediaTrack> tracks)
    {
        if (!_reapplyAudio || tracks.Count == 0 || _ytActive) return;
        _reapplyAudio = false;
        if (SubKey is { } key && _audioChoices.TryGetValue(key, out int chosen) && MpvRules.Reapply(tracks, "audio", chosen) is int id)
        {
            Log.Info("player", $"audio track {id} again (picked for this item before)");
            _player.SelectAudio(id);
        }
    }

    private void OnTracksChanged(IReadOnlyList<MediaTrack> tracks)
    {
        if (_closing) return;
        ApplyTracksOnLoad(); // tracks for everyone first: a default replaces the viewer's earlier pick (0.7.0)
        TryReapplyAudio(tracks);
        if (_switchingTo is { } what && SwitchDone(what, tracks))
        {
            _switchingTo = null;
            AudioTracksHint.Visibility = Visibility.Collapsed;
            if (SubStatus.Text.StartsWith(LoadingSubsText, StringComparison.Ordinal)) SubStatus.Visibility = Visibility.Collapsed;
        }
        if (AudioFlyout.IsOpen && !(_ytActive && _yt is not null))
        {
            RefreshAudioTracks(); // the tick follows what plays while the panel is open
            BuildEveryonePart(AudioEveryone, Kino.Core.Media.TrackKind.Audio);
        }
        if (SubtitlesFlyout.IsOpen)
        {
            RefreshSubtitleChoices();
            UpdateSubOptions();
            BuildEveryonePart(SubEveryone, Kino.Core.Media.TrackKind.Subtitle);
        }
    }

    private const string LoadingSubsText = "Loading the subtitles…";

    private static bool SwitchDone(string what, IReadOnlyList<MediaTrack> tracks) =>
        what.StartsWith("audio ", StringComparison.Ordinal) && int.TryParse(what[6..], out int id)
            ? tracks.Any(t => t.Type == "audio" && t.Id == id && t.Selected)
            : what == "subtitles";

    /// <summary>The Audio flyout's track list: a pick is remembered for the item and said while it switches.</summary>
    private void SelectAudioTrack(int id)
    {
        if (SubKey is { } key) _audioChoices[key] = id;
        StopChapterPicturesForLinks();
        _switchingTo = $"audio {id}";
        AudioTracksHint.Text = "Switching the audio track…";
        AudioTracksHint.Visibility = Visibility.Visible;
        _player.SelectAudio(id);
    }

    /// <summary>A link's chapter pictures come from a second reader of the same stream: it stops while a track switches.</summary>
    private void StopChapterPicturesForLinks()
    {
        if (_thumbsFor is { } source && source.Contains("://", StringComparison.Ordinal))
        {
            Log.Info("chapters", "pictures stopped for a track switch on a link");
            StopChapterPictures();
        }
    }
}
