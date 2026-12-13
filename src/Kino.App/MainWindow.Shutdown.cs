using Kino.Core;
using Kino.Player;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Kino;

/// <summary>
/// Closing Kino (0.4.1). 0.4.0 tidied up in <c>Window.Closed</c>, after an <c>await</c> of the screen's goodbye: once the
/// window was gone that code could run late or never, and libmpv was ended on the UI thread with a plain wait while its
/// video thread needed the UI thread to destroy its window inside the video host. The process then never exited, and the
/// window libmpv made (disabled by <see cref="VideoHost.ReleaseChildInput"/>, full-screen sized after fullscreen) could stay
/// over the desktop answering every click with the error sound. Now everything is ended in <c>AppWindow.Closing</c>,
/// before the window is destroyed, synchronously and in this order; nothing waits without a bound, and a watchdog ends
/// the process if it is somehow still alive.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>How long libmpv gets to end; past that it is left to the process exit.</summary>
    private static readonly TimeSpan PlayerShutdownTimeout = TimeSpan.FromSeconds(2);

    /// <summary>How long the screen's goodbye ("leave") gets, counted from the start of closing.</summary>
    private static readonly TimeSpan LeaveTimeout = TimeSpan.FromSeconds(1.5);

    /// <summary>If Kino is still running this long after closing began, it exits; then is terminated a little later.</summary>
    private static readonly TimeSpan ExitAfter = TimeSpan.FromSeconds(4), TerminateAfter = TimeSpan.FromSeconds(2);

    private ShutdownSequence? _shutdown;
    private bool _closing;

    /// <summary>The window's close affordances (the X, Alt+F4, the taskbar) and <c>Window.Close()</c> both end here; it runs once.</summary>
    private void ShutDown()
    {
        if (_shutdown is not null) return;
        _closing = true;
        var started = System.Diagnostics.Stopwatch.StartNew();
        Task leave = Task.CompletedTask;
        bool playerEnded = false;

        _shutdown = new ShutdownSequence()
            .Add("watchdog", () => new ExitWatchdog(ExitAfter, () => Environment.Exit(0), TerminateAfter,
                () => System.Diagnostics.Process.GetCurrentProcess().Kill()).Start())
            .Add("timers", StopTimers)
            .Add("leave the screen", () =>
            {
                if (_session is not { } s) return;
                _session = null; // first, so its Closed event is ignored
                leave = Task.Run(async () => await s.DisposeAsync()); // sent now, waited for (bounded) at the end
            })
            .Add("display awake", _awake.Release)
            .Add("remember", () =>
            {
                RememberPosition(); // needs the player, so before it ends
                _prefs.Save(_prefsFile);
                _syncLog?.Dispose();
                _syncLog = null;
            })
            .Add("chapter pictures", StopChapterPictures)
            .Add("pop-ups", CloseAllPopups)
            .Add("media keys", DisposeMediaControls)
            .Add("video window", _videoHost.PrepareForShutdown)
            .Add("hide", () => AppWindow.Hide())
            .Add("YouTube", () => { if (_yt is not null) YouTubeView.Close(); })
            .Add("player", () => playerEnded = _player.Shutdown(PlayerShutdownTimeout, NativeWait.PumpingSentMessages))
            .Add("drops", _videoHost.RevokeFileDrops)
            .Add("video host", () =>
            {
                // Destroying the host while libmpv's window is still inside it would wait on libmpv's stuck thread.
                if (playerEnded) _videoHost.Dispose();
            })
            .Add("goodbye", () => Bounded.Wait(leave, LeaveTimeout - started.Elapsed));

        Log.Info("app", "closing");
        var failed = _shutdown.Run((step, e) => Diag.Add("close", $"{step} failed: {e.Message}"));
        Diag.Add("close", $"closed in {started.ElapsedMilliseconds} ms{(failed.Count > 0 ? $", failed: {string.Join(", ", failed)}" : "")}");
        Log.Info("app", AppLog.CleanExit);
        Log.Flush(TimeSpan.FromMilliseconds(500));
    }

    private void StopTimers()
    {
        foreach (var t in new[] { _chromeTimer, _clickTimer, _lobbyTimer, _noticeTimer, _resumeTimer, _updateTimer, _popsNearTimer, _dropHintHide, _ytUiTimer })
            t?.Stop();
        _fade?.Stop();
        StopPanelAnimation(); // the side panel's per-frame handler
        StopGlow();
    }

    /// <summary>
    /// Every windowed popup (chat pop-ups, notices, toasts, the fullscreen bars, the seek preview, reactions, menus) is a
    /// window of its own: closed before the main window goes.
    /// </summary>
    private void CloseAllPopups()
    {
        ClearReactions();
        ChatPopStack.Children.Clear();
        ToastStack.Children.Clear();
        foreach (var p in new[] { OverlayPopup, NoticePopup, ToastPopup, ChatPopPopup, DropPopup, TopBarPopup, BottomBarPopup, SeekPreviewPopup, DialogPopup, VolumePopup })
            p.IsOpen = false;
        foreach (var p in _glowEdges) if (p is not null) p.IsOpen = false;
        if (Root.XamlRoot is { } root)
            foreach (var p in VisualTreeHelper.GetOpenPopupsForXamlRoot(root))
                p.IsOpen = false;
    }
}
