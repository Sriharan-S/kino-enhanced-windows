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
        // Which control was used: clicks and Enter/Space on buttons, toggles, tabs and list items in the window (menus and
        // flyouts log their own items). Handled events too, so every click is seen.
        Root.AddHandler(UIElement.TappedEvent, new TappedEventHandler((_, e) => LogUse("click", e.OriginalSource as DependencyObject)), true);
        Root.AddHandler(UIElement.KeyUpEvent, new KeyEventHandler((_, e) =>
        {
            if (e.Key is Windows.System.VirtualKey.Enter or Windows.System.VirtualKey.Space)
                LogUse($"key {e.Key}", FocusManager.GetFocusedElement(Root.XamlRoot) as DependencyObject);
        }), true);
    }

    /// <summary>"click: Join (Button)": the control's accessible name, else its x:Name, else its text; never a text box's text.</summary>
    private static void LogUse(string how, DependencyObject? source)
    {
        for (var e = source; e is not null; e = VisualTreeHelper.GetParent(e))
        {
            if (e is TextBox or PasswordBox or AutoSuggestBox or RichEditBox) return; // typing, not a control to name
            if (e is not (ButtonBase or ToggleSwitch or SelectorItem or SelectorBarItem or Slider or ComboBox or MenuFlyoutItemBase)) continue;
            Log.Info("use", $"{how}: {ControlName((FrameworkElement)e)} ({e.GetType().Name})");
            return;
        }
    }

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
        TryReapplyAudio(tracks);
        if (_switchingTo is { } what && SwitchDone(what, tracks))
        {
            _switchingTo = null;
            AudioTracksHint.Visibility = Visibility.Collapsed;
            if (SubStatus.Text.StartsWith(LoadingSubsText, StringComparison.Ordinal)) SubStatus.Visibility = Visibility.Collapsed;
        }
        if (SubtitlesFlyout.IsOpen) UpdateSubOptions();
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
