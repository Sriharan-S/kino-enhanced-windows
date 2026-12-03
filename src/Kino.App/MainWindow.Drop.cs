using Kino.Core.Media;
using Kino.Core.Protocol;
using Microsoft.UI.Xaml;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;

namespace Kino;

/// <summary>
/// Files dragged in from Explorer (C-13.6). Over the video the native video window takes the drag (its own OLE drop
/// target) and a hint over the video says what will happen; anywhere else XAML takes it and the drag's caption says.
/// The rules are <see cref="DropPlan"/>.
/// </summary>
public sealed partial class MainWindow
{
    private DropPlan? _xamlDrop;
    private IReadOnlyList<string> _xamlDropPaths = [];
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _dropHintHide;

    private void InitFileDrop()
    {
        _videoHost.AcceptFileDrops(
            enter: paths =>
            {
                var plan = PlanDrop(paths, out _);
                ShowDropHint(plan);
                return plan.Action != DropAction.None;
            },
            leave: HideDropHintSoon,
            drop: paths =>
            {
                HideDropHint();
                _ = DropFilesAsync(paths);
            });

        Root.AllowDrop = true;
        foreach (UIElement target in new UIElement[] { Root, DropHint })
        {
            target.DragEnter += OnFileDragEnter;
            target.DragOver += OnFileDragOver;
            target.DragLeave += OnFileDragLeave;
            target.Drop += OnFileDrop;
        }
    }

    /// <summary>What a drop of these paths would do now, and the media files in it.</summary>
    private DropPlan PlanDrop(IReadOnlyList<string> paths, out List<string> media)
    {
        media = DropPlan.MediaPaths(paths);
        var s = _session;
        string? needsCopyOf = s?.CurrentItem is { IsLocal: true } cur && !_mapping.ContainsKey(cur.Id) ? cur.Name : null;
        return DropPlan.For(media.Count, media.Count > 0 ? Path.GetFileName(media[0]) : null, s is not null, needsCopyOf,
            s?.Can(Permissions.PlaylistAdd) == true);
    }

    /// <summary>Does what <see cref="PlanDrop"/> says, with the state at the time of the drop.</summary>
    private async Task DropFilesAsync(IReadOnlyList<string> paths)
    {
        var plan = PlanDrop(paths, out var media);
        Kino.Core.Diag.Add("media", $"drop {paths.Count} path(s): {plan.Action}, {media.Count} media file(s)");
        switch (plan.Action)
        {
            case DropAction.None:
                Toast("Nothing to add: drop video or audio files (or a folder of them).");
                break;
            case DropAction.PlayHere:
                OpenMedia(media[0]);
                break;
            case DropAction.UseAsCopy when _session?.CurrentItem is { } item:
                await UseFileForAsync(item, media[0]);
                Toast($"Using {Path.GetFileName(media[0])} as your copy of {item.Name}.");
                break;
            case DropAction.Add:
                int added = await OfferFilesAsync(media, addToPlaylist: true);
                int matchedOnly = media.Count - added;
                Toast(added == 0 ? (media.Count == 1 ? "Already on the playlist: matched as your copy." : "Already on the playlist: matched as your copies.")
                    : added == 1 && media.Count == 1 ? $"Added {Path.GetFileName(media[0])}."
                    : matchedOnly > 0 ? $"Added {added} file{(added == 1 ? "" : "s")}; {matchedOnly} already on the playlist."
                    : $"Added {added} files.");
                break;
            case DropAction.Match:
                await OfferFilesAsync(media, addToPlaylist: false);
                int matched = _session?.Playlist.Count(i => i.IsLocal && _mapping.ContainsKey(i.Id)) ?? 0;
                int local = _session?.Playlist.Count(i => i.IsLocal) ?? 0;
                Toast($"Matched {matched} of {local} items.");
                break;
        }
    }

    // ---- The hint over the video -------------------------------------------------------------------------

    private void ShowDropHint(DropPlan plan)
    {
        _dropHintHide?.Stop();
        if (_page != Page.Video || VideoArea.XamlRoot is null) return;
        DropHintText.Text = plan.Caption;
        DropHint.Opacity = plan.Action == DropAction.None ? 0.7 : 1;
        DropPopup.IsOpen = true;
        DropHint.UpdateLayout();
        Point origin = VideoArea.TransformToVisual(null).TransformPoint(new Point(0, 0));
        var (top, _) = BarInsets();
        DropPopup.HorizontalOffset = origin.X + Math.Max(16, (VideoArea.ActualWidth - DropHint.ActualWidth) / 2);
        DropPopup.VerticalOffset = origin.Y + 24 + top;
    }

    private void HideDropHint()
    {
        _dropHintHide?.Stop();
        DropPopup.IsOpen = false;
    }

    /// <summary>
    /// A moment later, so moving between the video, the hint and the rest of the window (each its own drop target)
    /// doesn't make the hint flicker: entering the next one shows it again first.
    /// </summary>
    private void HideDropHintSoon()
    {
        if (_dropHintHide is null)
        {
            _dropHintHide = _ui.CreateTimer();
            _dropHintHide.Interval = TimeSpan.FromMilliseconds(200);
            _dropHintHide.IsRepeating = false;
            _dropHintHide.Tick += (_, _) => DropPopup.IsOpen = false;
        }
        _dropHintHide.Stop();
        _dropHintHide.Start();
    }

    // ---- XAML: the bars, the side panel, the lobby -------------------------------------------------------

    private async void OnFileDragEnter(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.Handled = true;
        var deferral = e.GetDeferral();
        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            _xamlDropPaths = items.Select(i => i.Path).Where(p => !string.IsNullOrEmpty(p)).ToList();
            _xamlDrop = PlanDrop(_xamlDropPaths, out _);
            ApplyDrop(e, _xamlDrop);
            if (ReferenceEquals(sender, DropHint)) ShowDropHint(_xamlDrop); // still over the video's hint
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            _xamlDrop = null;
        }
        finally { deferral.Complete(); }
    }

    private void OnFileDragOver(object sender, DragEventArgs e)
    {
        if (_xamlDrop is null || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.Handled = true;
        ApplyDrop(e, _xamlDrop);
    }

    private void OnFileDragLeave(object sender, DragEventArgs e)
    {
        if (ReferenceEquals(sender, DropHint)) HideDropHintSoon();
    }

    private void OnFileDrop(object sender, DragEventArgs e)
    {
        if (_xamlDrop is null || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.Handled = true;
        var paths = _xamlDropPaths;
        _xamlDrop = null;
        HideDropHint();
        _ = DropFilesAsync(paths);
    }

    private static void ApplyDrop(DragEventArgs e, DropPlan plan)
    {
        e.AcceptedOperation = plan.Action == DropAction.None ? DataPackageOperation.None : DataPackageOperation.Copy;
        e.DragUIOverride.Caption = plan.Caption;
        e.DragUIOverride.IsCaptionVisible = true;
        e.DragUIOverride.IsGlyphVisible = true;
    }
}
