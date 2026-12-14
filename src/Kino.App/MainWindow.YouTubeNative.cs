using Kino.Core;
using Kino.Core.Media;
using Kino.Core.Protocol;
using Kino.Core.Sync;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Kino;

/// <summary>
/// Native YouTube (0.7.0; docs §15.6, C-14.14 to C-14.17): a YouTube item plays in libmpv like a link, with Kino's controls,
/// the normal sync zones and rate correction. yt-dlp (shipped, its copy kept current once a day) reads the video's formats
/// and captions; Kino picks the streams for the quality (the viewer's own, else the screen's) and hands libmpv one edl://
/// address with every audio language. After an extraction error, no picture within 20 s, or a stream that fails twice, the
/// item plays in YouTube's own player (MainWindow.YouTube.cs) for the rest of the session, with a notice and the reason in
/// the log and the diagnostics.
/// </summary>
public sealed partial class MainWindow
{
    private readonly YtDlp _ytDlp = YtDlp.ForThisCopy();
    private readonly YtPlayback _ytNative = new();
    private readonly Dictionary<string, (YtInfo Info, DateTimeOffset At)> _ytInfos = [];
    private YtInfo? _ytInfo;           // the natively playing (or loading) item's video
    private YtChoice? _ytChoice;       // the streams playing
    private string? _ytInfoItem;       // the item _ytInfo is for
    private bool _ytExtracting;
    private int _ytGeneration;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _ytPictureTimer;

    /// <summary>The streams' links expire after some hours: older answers are asked again.</summary>
    private static readonly TimeSpan YtInfoLife = TimeSpan.FromHours(3);

    /// <summary>A YouTube item plays natively here (not in YouTube's player).</summary>
    private bool NativeYouTube => _ytInfo is not null && _ytInfoItem is not null && !_ytActive
                                  && _session?.CurrentItem is { IsYouTube: true } item && item.Id == _ytInfoItem;

    /// <summary>Plays the item natively unless it fell back this session or native playback can't work on this PC (then it falls back now).</summary>
    private bool TryNativeYouTube(ScreenSession s, Item item, string videoId)
    {
        if (_ytNative.InFallback(item.Id)) return false;
        if (_ytDlp.Unavailable() is { } missing)
        {
            FallBackToEmbed(item, missing, reload: false);
            return false;
        }
        ShowYouTube(false);
        s.Engine.Settings = SyncSettings.Default; // links' zones and rate correction, not the IFrame rules
        _loadedFileName = item.Name;
        string key = YouTube.WatchUrl(videoId);
        if (_ytInfoItem == item.Id && _loadingItemId == item.Id) return true; // on its way
        if (_ytInfoItem == item.Id && _ytInfo is not null && _loadingPath is null && _loadedPath == key)
        {
            s.Engine.LoadedItemId = item.Id; // already playing it
            return true;
        }
        _loadingItemId = item.Id;
        _loadingPath = null;
        s.Engine.LoadedItemId = null;
        _player.SetPaused(true);
        _ = OpenNativeAsync(s, item, videoId, fresh: false, startAt: null);
        return true;
    }

    /// <summary>Asks yt-dlp (or its answer from earlier in the session) and loads the streams.</summary>
    private async Task OpenNativeAsync(ScreenSession s, Item item, string videoId, bool fresh, double? startAt)
    {
        int generation = ++_ytGeneration;
        _ytInfoItem = item.Id;
        _ytInfo = null;
        YtInfo info;
        try
        {
            if (!fresh && _ytInfos.TryGetValue(videoId, out var known) && DateTimeOffset.Now - known.At < YtInfoLife) info = known.Info;
            else
            {
                _ytExtracting = true;
                UpdateBusy();
                info = await Task.Run(() => _ytDlp.ExtractAsync(videoId));
                _ytInfos[videoId] = (info, DateTimeOffset.Now);
            }
        }
        catch (YtException e)
        {
            if (generation == _ytGeneration && _session == s && s.CurrentItem?.Id == item.Id) FallBackToEmbed(item, e.Reason);
            else Log.Warn("youtube", $"yt-dlp failed for an item no longer current: {e.Reason}");
            return;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Log.Exception("youtube", e, "yt-dlp couldn't be run", LogLevel.Warn);
            if (generation == _ytGeneration && _session == s && s.CurrentItem?.Id == item.Id) FallBackToEmbed(item, "yt-dlp didn't start");
            return;
        }
        finally
        {
            if (generation == _ytGeneration)
            {
                _ytExtracting = false;
                UpdateBusy();
            }
        }
        if (generation != _ytGeneration || _session != s || s.CurrentItem?.Id != item.Id || _ytNative.InFallback(item.Id)) return; // moved on
        _ytInfo = info;
        LoadNativeStream(item, info, startAt);
    }

    /// <summary>Picks the streams for this viewer's quality and audio language and hands them to libmpv (at <paramref name="startAt"/>).</summary>
    private void LoadNativeStream(Item item, YtInfo info, double? startAt, string? audioLang = null)
    {
        var (cap, source) = YouTubeCap();
        YtChoice choice;
        try { choice = YtStreams.Choose(info, cap, audioLang ?? PlayingYouTubeLanguage()); }
        catch (YtException e)
        {
            FallBackToEmbed(item, e.Reason);
            return;
        }
        var (address, aid) = YtStreams.Edl(info, choice);
        _ytChoice = choice;
        string key = YouTube.WatchUrl(info.Id);
        _loadingItemId = item.Id;
        _loadingPath = key;
        if (_session is { } s) s.Engine.LoadedItemId = null;
        _player.SetPaused(true);
        _ytNative.Loading(item.Id, Environment.TickCount64);
        StartPictureTimer();
        string shown = $"YouTube {choice.Video.Height}p {choice.Video.VCodec} + {(choice.Audio is { } a ? $"{a.ACodec} ({a.Language ?? "no language"})" : "its own sound")}, {YtStreams.LogText(address)}";
        Log.Info("youtube", $"item {item.Id}: native, cap {cap} ({source}), {shown}{(startAt is double at ? $", from {at:0.0} s" : "")}");
        Diag.Add("youtube", $"native {choice.Video.Height}p cap {cap} ({source})");
        _player.Load(address, YtStreams.LoadOptions(info, aid, startAt, ChaptersFileFor(info)), shown);
        UpdateQualityTip();
    }

    /// <summary>
    /// The video's chapters as a file for libmpv (the chapter drop-up and the seek bar's marks then show them, as for a
    /// file), or null without chapters or when it can't be written.
    /// </summary>
    private static string? ChaptersFileFor(YtInfo info)
    {
        if (info.ChaptersFile() is not { } text) return null;
        try
        {
            string dir = Path.Combine(Path.GetTempPath(), "Kino", "captions");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, $"{SafeName(info.Id)}.chapters.txt");
            File.WriteAllText(path, text);
            return path;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn("youtube", $"the chapters couldn't be written ({e.GetType().Name})");
            return null;
        }
    }

    /// <summary>The audio language playing now (to keep it on a reload), or null for YouTube's original.</summary>
    private string? PlayingYouTubeLanguage()
    {
        if (_ytInfo is not { } info || !NativeYouTube) return null;
        var audio = _player.AllTracks.Where(t => t.Type == "audio" && !t.External).OrderBy(t => t.Id).ToList();
        int i = audio.FindIndex(t => t.Selected);
        return i >= 0 && i < info.AudioLanguages.Count ? info.AudioLanguages[i].Lang : null;
    }

    /// <summary>The quality cap: this viewer's own choice, else the screen's (1080 on theatres without it); Auto from this display.</summary>
    private (int Cap, QualitySource Source) YouTubeCap()
    {
        int display = 0;
        try
        {
            var area = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(AppWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Nearest);
            display = area.OuterBounds.Height;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException) { }
        var screen = _session is { } s && s.Supports(ProtocolInfo.Features.YouTubeQuality) ? s.Screen?.YoutubeQuality : null;
        return YouTubeQuality.Cap(_prefs.YouTubeQuality, screen, display);
    }

    /// <summary>
    /// The quality changed (this viewer's, or the screen's): reload the stream at the shared position if it would play
    /// another height; the sync engine catches up. Nothing for the others.
    /// </summary>
    private void ReloadNativeForQuality(string why)
    {
        if (!NativeYouTube || _ytInfo is not { } info || _ytChoice is not { } playing || _session is not { CurrentItem: { } item } s) return;
        var (cap, _) = YouTubeCap();
        YtChoice next;
        try { next = YtStreams.Choose(info, cap, PlayingYouTubeLanguage()); }
        catch (YtException) { return; }
        UpdateQualityTip();
        if (next.Video.Id == playing.Video.Id) return;
        double at = SharedPosition(s);
        Log.Info("youtube", $"quality: {why}: {playing.Video.Height}p → {next.Video.Height}p at {at:0.0} s");
        if (_ytInfos.TryGetValue(info.Id, out var known) && DateTimeOffset.Now - known.At >= YtInfoLife)
        {
            _ = OpenNativeAsync(s, item, info.Id, fresh: true, startAt: at); // the links may have expired
            return;
        }
        LoadNativeStream(item, info, at);
    }

    /// <summary>Where the screen is now (its anchor), else where this player is.</summary>
    private double SharedPosition(ScreenSession s)
    {
        if (s.Engine.Anchor is { } a && a.ItemId == s.CurrentItem?.Id) return Math.Max(0, a.ExpectedAt(s.Clock.TheatreNowMs));
        return double.IsFinite(_player.LastPosition) ? _player.LastPosition : 0;
    }

    // ---- The 20 s rule, errors and the fallback ------------------------------------------------------------

    private void StartPictureTimer()
    {
        if (_ytPictureTimer is null)
        {
            _ytPictureTimer = _ui.CreateTimer();
            _ytPictureTimer.Interval = TimeSpan.FromSeconds(1);
            _ytPictureTimer.Tick += (_, _) =>
            {
                if (_closing || _ytNative.Current is not { } id) { _ytPictureTimer!.Stop(); return; }
                if (_ytNative.HasPicture) { _ytPictureTimer!.Stop(); return; }
                if (_ytNative.PictureOverdue(Environment.TickCount64) && _session?.CurrentItem is { Id: var cur } item && cur == id)
                {
                    _ytPictureTimer!.Stop();
                    FallBackToEmbed(item, "no picture within 20 seconds");
                }
            };
        }
        _ytPictureTimer.Start();
    }

    /// <summary>libmpv shows the stream's picture: playback has started (a later failure is retried once).</summary>
    private void OnPictureShown()
    {
        if (_ytNative.Current is { } id && _ytInfoItem == id)
        {
            if (!_ytNative.HasPicture) Log.Info("youtube", $"item {id}: picture after {(_ytChoice is { } c ? $"{c.Video.Height}p " : "")}load");
            _ytNative.Picture(id);
        }
    }

    /// <summary>
    /// libmpv couldn't play the native stream: before a picture, fall back; after one, retry once natively at the shared
    /// position with a fresh answer from yt-dlp, then fall back. True when handled here.
    /// </summary>
    private bool OnNativeYouTubeError(string message)
    {
        if (_ytNative.Current is not { } id || _session is not { CurrentItem: { IsYouTube: true } item } s || item.Id != id) return false;
        if (!message.StartsWith("Can't play", StringComparison.Ordinal) && !message.StartsWith("loadfile failed", StringComparison.Ordinal)) return false;
        Log.Warn("youtube", $"item {id}: the stream failed ({message})");
        if (_ytNative.OnStreamError() == YtNext.Retry && YouTube.VideoId(item.Url) is { } videoId)
        {
            double at = SharedPosition(s);
            Log.Info("youtube", $"item {id}: retrying natively at {at:0.0} s");
            Diag.Add("youtube", $"retry natively at {at:0.0}");
            _loadingItemId = item.Id;
            s.Engine.LoadedItemId = null;
            _ = OpenNativeAsync(s, item, videoId, fresh: true, startAt: at);
        }
        else FallBackToEmbed(item, "the stream stopped");
        return true;
    }

    /// <summary>The item plays in YouTube's own player for the rest of the session, with the notice and the reason logged.</summary>
    private void FallBackToEmbed(Item item, string reason, bool reload = true)
    {
        if (!_ytNative.Fallback(item.Id, reason)) return;
        _ytPictureTimer?.Stop();
        Log.Warn("youtube", $"item {item.Id}: YouTube's own player from now on: {reason}");
        Diag.Add("youtube", $"fallback: {reason}");
        _syncLog?.WriteLine($"# youtube fallback: {reason}");
        if (_ytInfoItem == item.Id)
        {
            _ytInfo = null;
            _ytChoice = null;
            _ytInfoItem = null;
        }
        _ytGeneration++;
        _ytExtracting = false;
        if (_loadingItemId == item.Id) _loadingItemId = null;
        if (_loadedPath is { } p && p.Contains("youtube.com/watch", StringComparison.Ordinal) || _loadingPath is { } q && q.Contains("youtube.com/watch", StringComparison.Ordinal))
        {
            _player.Unload();
            _loadedPath = _loadingPath = null;
        }
        Toast(YtPlayback.Notice(reason), sticky: true);
        UpdateBusy();
        UpdateQualityTip();
        if (reload) EnsureCurrentLoaded();
    }

    /// <summary>Native playback ends (another item, the embed, leaving): no timer or extraction acts for it any more.</summary>
    private void StopNativeYouTube()
    {
        if (_ytInfoItem is null && _ytNative.Current is null) return;
        _ytGeneration++;
        _ytExtracting = false;
        _ytNative.Stop();
        _ytPictureTimer?.Stop();
        _ytInfo = null;
        _ytChoice = null;
        _ytInfoItem = null;
        UpdateQualityTip();
    }

    /// <summary>A native YouTube item reached its end: reported once, as YouTube's player does (the screen waits for everyone).</summary>
    private void OnNativeEof(bool eof)
    {
        if (eof && NativeYouTube && _session is { CurrentItem: { } item } s && s.Engine.LoadedItemId == item.Id)
            _ = ReportYouTubeEndedOnceAsync(s, item);
    }

    // ---- Captions --------------------------------------------------------------------------------------------

    /// <summary>A YouTube caption track, fetched when chosen (kept for the session in Kino's temp folder) and added to libmpv.</summary>
    private async Task ShowCaptionAsync(int index)
    {
        if (_ytInfo is not { } info || index < 1 || index > info.Captions.Count) return;
        var c = info.Captions[index - 1];
        string dir = Path.Combine(Path.GetTempPath(), "Kino", "captions");
        string path = Path.Combine(dir, $"{info.Id}.{index}.{SafeName(c.Lang)}.{c.Ext}");
        if (_player.AllTracks.FirstOrDefault(t => t.Type == "sub" && t.External && string.Equals(t.ExternalFile, path, StringComparison.OrdinalIgnoreCase)) is { } added)
        {
            _player.SelectSubtitle(added.Id);
            return;
        }
        if (!File.Exists(path))
        {
            ShowSubStatus(LoadingSubsText);
            Log.Info("youtube", $"captions {index} ({c.Lang}{(c.Auto ? ", automatic" : "")}): fetching from {LogText.HostAndPath(c.Url)}");
            using var request = new HttpRequestMessage(HttpMethod.Get, c.Url);
            if (info.Headers.TryGetValue("User-Agent", out var ua)) request.Headers.TryAddWithoutValidation("User-Agent", ua);
            using var response = await Http.SendAsync(request);
            if (!response.IsSuccessStatusCode)
            {
                Log.Warn("youtube", $"captions {index}: HTTP {(int)response.StatusCode}");
                throw new HttpRequestException($"YouTube answered {(int)response.StatusCode}", null, response.StatusCode);
            }
            string text = await response.Content.ReadAsStringAsync();
            if (text.Trim().Length == 0) throw new HttpRequestException("YouTube sent empty captions");
            Directory.CreateDirectory(dir);
            await File.WriteAllTextAsync(path, text);
        }
        _player.AddSubtitle(path, c.Title, c.Lang);
    }

    private static string SafeName(string s) => new([.. s.Select(ch => char.IsLetterOrDigit(ch) || ch == '-' ? ch : '_')]);

    /// <summary>The caption track (1-based) libmpv shows now, if it is one of YouTube's.</summary>
    private int? ShownCaption()
    {
        if (_ytInfo is not { } info) return null;
        var shown = _player.AllTracks.FirstOrDefault(t => t.Type == "sub" && t.Selected && t.External);
        if (shown?.ExternalFile is not { } file) return null;
        string name = Path.GetFileName(file);
        for (int i = 1; i <= info.Captions.Count; i++)
            if (name.StartsWith($"{info.Id}.{i}.", StringComparison.Ordinal)) return i;
        return null;
    }

    // ---- Quality (C-14.17): the Picture panel and the player bar's tooltip ---------------------------------------

    private bool _fillingQuality;
    private IReadOnlyList<YouTubeQuality.Option> _qualityOptions = [];

    private const string PictureTip = "Picture: zoom, aspect, fit, HDR";

    /// <summary>Fills the Picture panel's Quality part (only while a YouTube item plays natively).</summary>
    private void FillQualityPart()
    {
        bool show = NativeYouTube && _ytInfo is not null;
        QualityBox.Visibility = QualityText.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        _fillingQuality = true;
        var screen = _session is { } s && s.Supports(ProtocolInfo.Features.YouTubeQuality) ? s.Screen?.YoutubeQuality : null;
        _qualityOptions = YouTubeQuality.Options(screen, _ytInfo!.Heights);
        QualityBox.Items.Clear();
        foreach (var o in _qualityOptions) QualityBox.Items.Add(o.Label);
        string pref = YouTubeQuality.NormalisePref(_prefs.YouTubeQuality);
        int i = _qualityOptions.ToList().FindIndex(o => o.Pref == pref);
        if (i < 0 && int.TryParse(pref, out int h))
        {
            // A height this video doesn't have: it stays the choice (kept for other videos), shown as itself.
            QualityBox.Items.Add(YouTubeQuality.HeightLabel(h));
            _qualityOptions = [.. _qualityOptions, new YouTubeQuality.Option(YouTubeQuality.HeightLabel(h), pref)];
            i = _qualityOptions.Count - 1;
        }
        QualityBox.SelectedIndex = Math.Max(0, i);
        QualityText.Text = QualityStatus() ?? "";
        _fillingQuality = false;
    }

    private void OnQualityChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_fillingQuality || QualityBox.SelectedIndex < 0 || QualityBox.SelectedIndex >= _qualityOptions.Count) return;
        string pref = _qualityOptions[QualityBox.SelectedIndex].Pref;
        if (pref == YouTubeQuality.NormalisePref(_prefs.YouTubeQuality)) return;
        _prefs.YouTubeQuality = pref;
        _prefs.Save(_prefsFile);
        Log.Info("use", $"YouTube quality: {pref}");
        ReloadNativeForQuality("own choice");
        QualityText.Text = QualityStatus() ?? "";
    }

    /// <summary>"Quality: 1080p (screen default)" for what plays, or null when no YouTube item plays natively.</summary>
    private string? QualityStatus()
    {
        if (!NativeYouTube || _ytInfo is not { } info || _ytChoice is not { } c || c.Video.Height is not int h) return null;
        var (cap, source) = YouTubeCap();
        return YouTubeQuality.Status(h, cap, source, info.Heights.Count > 0 ? info.Heights[0] : null);
    }

    /// <summary>The Picture button's tooltip says what plays during native YouTube items.</summary>
    private void UpdateQualityTip()
    {
        string? status = QualityStatus();
        ToolTipService.SetToolTip(PictureButton, status is null ? PictureTip : $"{PictureTip} · {status}");
        if (PictureFlyout.IsOpen) FillQualityPart();
    }

    // ---- yt-dlp's daily update --------------------------------------------------------------------------------

    /// <summary>A minute after start, in the background: the data folder's copy, then the once-a-day update check.</summary>
    private void ScheduleYtDlpUpdate()
    {
        if (_ytDlp.Unavailable() is { } missing)
        {
            Log.Info("youtube", $"native YouTube is off on this PC: {missing}");
            return;
        }
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromMinutes(1));
            if (_closing) return;
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd($"Kino/{Updates.CurrentVersion}");
            await new YtDlpUpdater(_ytDlp, http).UpdateIfDueAsync(DateTimeOffset.Now);
        });
    }
}
