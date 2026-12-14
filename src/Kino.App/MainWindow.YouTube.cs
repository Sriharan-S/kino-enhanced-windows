using Kino.Core;
using Kino.Core.Media;
using Kino.Core.Protocol;
using Kino.Core.Sync;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;

namespace Kino;

/// <summary>YouTube items (§13.6, §14.13): shown in a WebView2 over the video area while they're current.</summary>
public sealed partial class MainWindow
{
    private YouTubePlayer? _yt;
    private bool _ytActive;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _ytUiTimer;

    private YouTubePlayer YouTubePlayer
    {
        get
        {
            if (_yt is not null) return _yt;
            _yt = new YouTubePlayer(YouTubeView, _ui);
            _yt.VideoReady += id => _ui.TryEnqueue(() => OnYouTubeReady(id));
            _yt.VideoEnded += id => _ui.TryEnqueue(() => OnYouTubeEnded(id));
            _yt.Error += msg => _ui.TryEnqueue(() => OnYouTubeError(msg));
            _yt.SetVolume(Math.Min(100, VolumeSlider.Value));
            return _yt;
        }
    }

    /// <summary>Switches the stage (and the engine's player) between libmpv and YouTube.</summary>
    private void ShowYouTube(bool on)
    {
        if (on == _ytActive) return;
        _ytActive = on;
        YouTubeView.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        YouTubeView.IsHitTestVisible = on && _yt?.NativeControls == true; // only with YouTube's own controls on
        _videoHost.Visible = !on && _page == Page.Video;
        // YouTube's player has no Kino subtitles (C-17.13): YouTube's own controls have its captions (Audio menu). A YouTube
        // item played natively (0.7.0) has them as subtitle tracks.
        SubtitlesButton.IsEnabled = !on;
        AutomationProperties.SetName(SubtitlesButton, on ? "Subtitles (not in YouTube's own player)" : "Subtitles");
        if (on) SubtitlesFlyout.Hide();
        if (on)
        {
            LoadChapters(); // none for YouTube: the drop-up and the marks go
            _player.SetPaused(true);
            _switch.Active = YouTubePlayer;
            _ytUiTimer ??= CreateYouTubeUiTimer();
            _ytUiTimer.Start();
        }
        else
        {
            _yt?.Stop();
            _switch.Active = _player;
            _ytUiTimer?.Stop();
        }
    }

    /// <summary>libmpv drives the time display through its events; for YouTube, poll the player instead.</summary>
    private Microsoft.UI.Dispatching.DispatcherQueueTimer CreateYouTubeUiTimer()
    {
        var t = _ui.CreateTimer();
        t.Interval = TimeSpan.FromMilliseconds(500);
        t.Tick += (_, _) =>
        {
            if (_yt is null) return;
            if (_yt.MediaDuration is double d) { _duration = d; SeekSlider.Maximum = Math.Max(1, d); }
            if (_yt.Position is double p) OnPosition(p);
        };
        return t;
    }

    /// <summary>
    /// Loads the current YouTube item: natively in libmpv (0.7.0, MainWindow.YouTubeNative.cs) unless it fell back this
    /// session, else in YouTube's player (cued, paused; the engine starts it once YouTube accepts it).
    /// </summary>
    private void EnsureYouTubeLoaded(ScreenSession s, Item item)
    {
        if (YouTube.VideoId(item.Url) is not { } id)
        {
            StopNativeYouTube();
            ShowYouTube(true);
            _loadedFileName = item.Name;
            Toast("This YouTube link isn't valid.", sticky: true);
            s.Engine.LoadedItemId = null;
            _ = ReportYouTubeEndedOnceAsync(s, item); // never hold the screen up (C-14.10)
            return;
        }
        if (TryNativeYouTube(s, item, id)) return;
        StopNativeYouTube();
        ShowYouTube(true);
        s.Engine.Settings = SyncSettings.YouTube; // no rate correction; seek past 1.5 s
        _loadedFileName = item.Name;
        if (YouTubePlayer.VideoId == id && _loadingItemId != item.Id && s.Engine.LoadedItemId == item.Id) return;
        if (_loadingItemId == item.Id) return;
        _loadingItemId = item.Id;
        _loadingPath = null;
        s.Engine.LoadedItemId = null;
        YouTubePlayer.Load(id);
    }

    private void OnYouTubeReady(string videoId)
    {
        if (_session is not { CurrentItem: { IsYouTube: true } item } s || YouTube.VideoId(item.Url) != videoId) return;
        if (_loadingItemId == item.Id) _loadingItemId = null;
        s.Engine.LoadedItemId = item.Id;
    }

    /// <summary>The screen moves on only when everyone has finished (§14.13).</summary>
    private async void OnYouTubeEnded(string videoId)
    {
        if (_session is { CurrentItem: { IsYouTube: true } item } s && YouTube.VideoId(item.Url) == videoId)
            await ReportYouTubeEndedOnceAsync(s, item);
    }

    /// <summary>
    /// It can't play here (a YouTube error, or no WebView2 Runtime): say why, and count it as finished on this device so
    /// the screen isn't held at its end waiting for us (C-14.10, as the web does). The others see "no file" for us.
    /// </summary>
    private void OnYouTubeError(string message)
    {
        Toast(message, sticky: true);
        if (_session is not { CurrentItem: { IsYouTube: true } item } s) return;
        if (_loadingItemId == item.Id) _loadingItemId = null;
        s.Engine.LoadedItemId = null;
        _ = ReportYouTubeEndedOnceAsync(s, item);
    }

    private string? _youTubeEndedSent;

    /// <summary>One end report per item, whatever reports it first (the player, an error, an invalid link).</summary>
    private async Task ReportYouTubeEndedOnceAsync(ScreenSession s, Item item)
    {
        if (_youTubeEndedSent == item.Id) return;
        _youTubeEndedSent = item.Id;
        await s.ReportEndedAsync(item.Id);
    }

    /// <summary>A title for a pasted YouTube link (oEmbed, no API key), or a fallback.</summary>
    private static async Task<string> YouTubeTitleAsync(string videoId)
    {
        try
        {
            var url = $"https://www.youtube.com/oembed?format=json&url={Uri.EscapeDataString(YouTube.WatchUrl(videoId))}";
            using var doc = System.Text.Json.JsonDocument.Parse(await Http.GetStringAsync(url));
            if (doc.RootElement.TryGetProperty("title", out var t) && t.GetString() is { Length: > 0 } title)
                return title.Length > 200 ? title[..200] : title;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException) { }
        return $"YouTube video {videoId}";
    }
}
