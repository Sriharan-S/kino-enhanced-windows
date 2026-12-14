using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Kino.Core;
using Kino.Core.Media;
using Kino.Core.Sync;

namespace Kino.Player;

/// <summary>
/// Managed wrapper around one libmpv instance that renders into a native window (HWND).
/// Property changes are raised on the mpv event thread; callers must marshal to the UI thread.
/// libmpv's client API is thread-safe, so <see cref="IPlayback"/> members may be called from any thread.
/// <para>
/// 0.6.1 (owner reports: switching tracks on a link froze or crashed Kino, sound sometimes missing): every change Kino
/// makes (properties, seeks, loads, subtitle files) is sent with libmpv's asynchronous calls, so the caller (usually the
/// UI thread) never waits for libmpv's core, which can be busy for seconds opening a stream or the sound output; each
/// change's result is in the log file. What the UI reads often (the track list, the picture's aspect, the position) comes
/// from observed properties, not from calls. Each file is loaded with per-file options (<see cref="MpvRules.LoadOptions"/>)
/// so an audio or subtitle track picked for one file never carries over to the next.
/// </para>
/// </summary>
public sealed class MpvPlayer : IDisposable, IPlayback
{
    private enum Prop : ulong { TimePos = 1, Duration, Pause, PausedForCache, Speed, EofReached, CoreIdle, Seeking, SubCodec, Gamma, TrackList, Aspect, ChapterList }

    private readonly IntPtr _ctx;
    private volatile bool _closed;
    private int _inFlight; // calls into libmpv in progress (any thread), so it is never destroyed under one
    private readonly Thread _eventThread;
    private volatile bool _stopping;
    private volatile bool _paused = true;
    private volatile bool _pausedForCache, _coreIdle, _seeking, _eof;

    public double Duration { get; private set; } = double.NaN;

    double? IPlayback.MediaDuration => double.IsNaN(Duration) || Duration <= 0 ? null : Duration;

    // ---- IPlayback ------------------------------------------------------------------------
    double? IPlayback.Position => GetPosition() is var p && double.IsFinite(p) ? p : null;
    bool IPlayback.IsPaused => _paused;
    /// <summary>paused-for-cache, seeking, or core-idle while it should be playing (spec §15.3, C-12.9).</summary>
    bool IPlayback.IsBuffering => IsBuffering;
    void IPlayback.Seek(double seconds) => SeekAbsolute(seconds);

    /// <summary>Waiting for data or a seek while it should be playing (the buffering indicator over the video).</summary>
    public bool IsBuffering => PlayerState.IsBuffering(_pausedForCache, _seeking, _coreIdle, _paused, _eof);

    private volatile bool _opening, _awaitingStart, _hasFile;
    private long _currentEntry = -1;

    /// <summary>
    /// The spinner over the video: a file is being opened (from <see cref="Load"/> until it loaded or failed), or a loaded
    /// one is waiting for data or a seek while it should play (<see cref="IsBuffering"/>). Nothing loaded is never busy.
    /// </summary>
    public bool IsBusy => _opening || (_hasFile && IsBuffering);

    public event Action<double>? PositionChanged;
    public event Action<double>? DurationChanged;
    public event Action<bool>? PausedChanged;
    public event Action<bool>? BufferingChanged;
    public event Action<double>? SpeedChanged;
    public event Action<bool>? EofChanged;
    public event Action<string>? FileLoaded;
    public event Action<string>? Error;

    /// <summary>The shown subtitle track's codec changed (another track, or none: null). Picture tracks are sized differently.</summary>
    public event Action<string?>? SubtitleCodecChanged;

    /// <summary>The picture's transfer (video-params/gamma) changed, e.g. "pq" for HDR10: read <see cref="DynamicRange"/> again.</summary>
    public event Action? VideoParamsChanged;

    /// <summary>The loaded file's chapters changed (read <see cref="Chapters"/>).</summary>
    public event Action? ChaptersChanged;

    /// <summary>The loaded file's tracks changed (a file loaded, a track picked, a subtitle file added).</summary>
    public event Action<IReadOnlyList<MediaTrack>>? TracksChanged;

    /// <summary>The sound output couldn't be started even after the fallbacks (<see cref="AudioFallback"/>): words for a notice.</summary>
    public event Action<string>? AudioFailed;

    /// <summary>paused-for-cache, seeking, core-idle or pause changed: read <see cref="IsBuffering"/> (the spinner over the video).</summary>
    public event Action? BusyChanged;

    /// <summary>The loaded file's picture is known for the first time since it was loaded (native YouTube's 20 s rule).</summary>
    public event Action? PictureShown;

    private volatile bool _pictureSeen;

    public MpvPlayer(IntPtr hostHwnd)
    {
        _ctx = LibMpv.Create();
        if (_ctx == IntPtr.Zero) throw new InvalidOperationException("mpv_create failed");

        // Options must be set before mpv_initialize.
        Set("wid", ((long)hostHwnd).ToString(CultureInfo.InvariantCulture));
        Set("vo", "gpu-next");
        Set("hwdec", "auto-safe");
        Set("keep-open", "yes");               // stay on last frame at EOF; sync engine decides what comes next
        Set("audio-pitch-correction", "yes");  // speed changes without pitch shift (scaletempo2)
        Set("volume-max", "200");              // allow volume boost up to 200%
        Set("input-default-bindings", "no");   // Kino owns all input
        Set("input-vo-keyboard", "no");
        Set("osc", "no");
        Set("osd-level", "0");
        Set("hr-seek", "yes");                 // exact seeks
        Set("stop-screensaver", "no");         // Kino keeps the display awake itself while playing (KeepAwake, C-12.11)
        Set("sub-auto", "no");                 // a same-named subtitle file is offered, never turned on by itself (C-17.2)
        foreach (var (name, value) in SubtitleStyle.MpvOptions) Set(name, value); // ASS subtitles take Kino's style too

        Check(LibMpv.Initialize(_ctx), "mpv_initialize");
        LibMpv.RequestLogMessages(_ctx, "info"); // codecs we can't decode (spec §15.5), the sound output, and the log file
        Log.Info("mpv", $"libmpv started: {GetString("mpv-version")}, ffmpeg {GetString("ffmpeg-version")}");

        LibMpv.ObserveProperty(_ctx, (ulong)Prop.TimePos, "time-pos", LibMpv.Format.Double);
        LibMpv.ObserveProperty(_ctx, (ulong)Prop.Duration, "duration", LibMpv.Format.Double);
        LibMpv.ObserveProperty(_ctx, (ulong)Prop.Pause, "pause", LibMpv.Format.Flag);
        LibMpv.ObserveProperty(_ctx, (ulong)Prop.PausedForCache, "paused-for-cache", LibMpv.Format.Flag);
        LibMpv.ObserveProperty(_ctx, (ulong)Prop.Speed, "speed", LibMpv.Format.Double);
        LibMpv.ObserveProperty(_ctx, (ulong)Prop.EofReached, "eof-reached", LibMpv.Format.Flag);
        LibMpv.ObserveProperty(_ctx, (ulong)Prop.CoreIdle, "core-idle", LibMpv.Format.Flag);
        LibMpv.ObserveProperty(_ctx, (ulong)Prop.Seeking, "seeking", LibMpv.Format.Flag);
        LibMpv.ObserveProperty(_ctx, (ulong)Prop.SubCodec, "current-tracks/sub/codec", LibMpv.Format.String);
        LibMpv.ObserveProperty(_ctx, (ulong)Prop.Gamma, "video-params/gamma", LibMpv.Format.String);
        LibMpv.ObserveProperty(_ctx, (ulong)Prop.TrackList, "track-list", LibMpv.Format.String);
        LibMpv.ObserveProperty(_ctx, (ulong)Prop.Aspect, "video-params/aspect", LibMpv.Format.Double);
        LibMpv.ObserveProperty(_ctx, (ulong)Prop.ChapterList, "chapter-list", LibMpv.Format.String);

        _eventThread = new Thread(EventLoop) { IsBackground = true, Name = "mpv-events" };
        _eventThread.Start();
    }

    // ---- Commands -------------------------------------------------------------------------

    private long _lastCommandAt; // Stopwatch timestamp of Kino's last seek or load
    private readonly JumpWatch _jumps = new();
    private double _loggedSpeed = 1;
    private volatile string? _source; // what was loaded last (its text is replaced in libmpv's log lines)
    private volatile string? _sourceText; // what the log calls it, when not LogText.Url (an edl:// address)

    public void Load(string pathOrUrl) => Load(pathOrUrl, MpvRules.LoadOptions(pathOrUrl), null);

    /// <summary>
    /// Loads a file or address with its own per-file options (native YouTube: the edl:// address of its streams, the hosts'
    /// headers, the audio track and the start). <paramref name="logText"/> is what the log says instead of the address.
    /// </summary>
    public void Load(string pathOrUrl, string options, string? logText)
    {
        Diag.Add("player", pathOrUrl.Contains("://", StringComparison.Ordinal) ? "load a link" : "load a file");
        _pictureSeen = false;
        _lastCommandAt = Stopwatch.GetTimestamp();
        Duration = double.NaN; // unknown until the new file reports it
        _tracks = [];
        _chapterList = [];
        _videoLogged = null; // the next file's picture is logged even if it is the same
        _jumps.Reset(); // a new file starts where it starts, not where the last one was
        _audioFallback.Reset();
        _source = pathOrUrl;
        _opening = _awaitingStart = true;
        BusyChanged?.Invoke();
        bool browser = logText is null && MpvRules.UserAgentFor(pathOrUrl) != MpvRules.PlayerUserAgent;
        Log.Info("player", $"load {logText ?? LogText.Url(pathOrUrl)}{(browser ? " (with a browser's user agent)" : "")}");
        _sourceText = logText;
        CommandAsync("loadfile", pathOrUrl, "replace", "-1", options);
    }

    /// <summary>Closes the loaded file (native YouTube handed to YouTube's own player): its streams stop downloading.</summary>
    public void Unload()
    {
        Log.Info("player", "unload");
        _source = null;
        _sourceText = null;
        CommandAsync("stop");
    }

    public void SetPaused(bool paused)
    {
        if (paused != _paused) Diag.Add("player", $"{(paused ? "pause" : "play")} at {LastPosition:0.000}");
        _paused = paused; // optimistic; the observed property confirms it shortly after
        _jumps.SetPaused(paused || _pausedForCache, Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency);
        SetAsync("pause", paused ? "yes" : "no");
    }

    public void SeekAbsolute(double seconds)
    {
        Diag.Add("player", $"seek {LastPosition:0.000} → {seconds:0.000}");
        _lastCommandAt = Stopwatch.GetTimestamp();
        CommandAsync("seek", seconds.ToString(CultureInfo.InvariantCulture), "absolute+exact");
    }

    /// <summary>Playback rate. The sync engine uses fine steps (e.g. 0.95–1.05); pitch is preserved.</summary>
    public void SetSpeed(double speed)
    {
        if (Math.Abs(speed - _loggedSpeed) >= 0.005 || (speed == 1 && _loggedSpeed != 1))
        {
            Diag.Add("player", $"speed {speed:0.0000}");
            _loggedSpeed = speed;
        }
        SetAsync("speed", speed.ToString("0.######", CultureInfo.InvariantCulture), quiet: true); // the engine's steps: only failures are logged
    }

    public void SetVolume(double percent) => SetAsync("volume", percent.ToString("0.##", CultureInfo.InvariantCulture), quiet: true);

    public void SetMuted(bool muted) => SetAsync("mute", muted ? "yes" : "no");

    // ---- Picture (local only, spec §16) -----------------------------------------------------

    /// <summary>Applies zoom, pan, aspect and fit. <paramref name="windowAspect"/> is the video area's width / height.</summary>
    public void ApplyView(ViewSettings v, double windowAspect)
    {
        v = v.Clamped();
        SetAsync("video-zoom", ViewMath.MpvZoom(v.Zoom).ToString("0.####", CultureInfo.InvariantCulture), quiet: true);
        SetAsync("video-pan-x", v.PanX.ToString("0.####", CultureInfo.InvariantCulture), quiet: true);
        SetAsync("video-pan-y", v.PanY.ToString("0.####", CultureInfo.InvariantCulture), quiet: true);
        SetAsync("video-aspect-override", ViewMath.MpvAspect(v.Aspect), quiet: true);
        double videoAspect = AspectOf(v.Aspect) ?? VideoAspect ?? 16.0 / 9;
        var (keep, panscan) = ViewMath.FitProperties(v.Fit, videoAspect, windowAspect > 0 ? windowAspect : 16.0 / 9);
        SetAsync("keepaspect", keep ? "yes" : "no", quiet: true);
        SetAsync("panscan", panscan.ToString("0.##", CultureInfo.InvariantCulture), quiet: true);
    }

    private double _aspect = double.NaN;

    /// <summary>The picture's display aspect ratio, once a video is loaded (observed, never a call).</summary>
    public double? VideoAspect => _aspect is var a && double.IsFinite(a) && a > 0 ? a : null;

    private static double? AspectOf(string ratio)
    {
        var parts = ratio.Split(":");
        return parts.Length == 2 && double.TryParse(parts[0], CultureInfo.InvariantCulture, out var w) && double.TryParse(parts[1], CultureInfo.InvariantCulture, out var h) && h > 0 ? w / h : null;
    }

    // ---- Tracks ------------------------------------------------------------------------------

    public sealed record Track(int Id, string Type, string Label, bool Selected, bool External);

    private volatile IReadOnlyList<MediaTrack> _tracks = [];

    /// <summary>Every track of the loaded file, as libmpv last reported them (observed; never waits for libmpv).</summary>
    public IReadOnlyList<MediaTrack> AllTracks => _tracks;

    /// <summary>The loaded file's tracks of one type ("audio", "video", "sub").</summary>
    public IReadOnlyList<Track> Tracks(string type) =>
        _tracks.Where(t => t.Type == type).Select(t => new Track(t.Id, t.Type, t.Label, t.Selected, t.External)).ToList();

    private volatile IReadOnlyList<(double Time, string? Title)> _chapterList = [];

    /// <summary>The loaded file's chapters (start time in seconds, title if any), in order (observed: never a call into libmpv).</summary>
    public IReadOnlyList<(double Time, string? Title)> Chapters() => _chapterList;

    // ---- Subtitles (spec §17) ----------------------------------------------------------------

    /// <summary>Adds an external subtitle file and shows it (asynchronously; the track list reports it).</summary>
    public void AddSubtitle(string path)
    {
        BeginTrackChange("add a subtitle file " + LogText.Url(path));
        CommandAsync("sub-add", path, "select");
    }

    /// <summary>Adds a subtitle file with its title and language (YouTube's captions, 0.7.0) and shows it.</summary>
    public void AddSubtitle(string path, string title, string? lang)
    {
        BeginTrackChange($"add captions ({lang ?? "no language"})");
        CommandAsync("sub-add", path, "select", title, lang ?? "");
    }

    /// <summary>Shows subtitle track <paramref name="id"/>, or none. A track the file doesn't have is not asked for.</summary>
    public void SelectSubtitle(int? id)
    {
        if (id is int i && _tracks.Count > 0 && !MpvRules.Exists(_tracks, "sub", i))
        {
            Log.Warn("player", $"subtitle track {i} isn't in this file any more; not selected");
            return;
        }
        BeginTrackChange(id is null ? "subtitles off" : $"subtitle track {id}");
        SetAsync("sid", id?.ToString(CultureInfo.InvariantCulture) ?? "no");
    }

    /// <summary>Local look and timing (spec §17.4). <paramref name="picture"/>: the shown track is made of pictures (sized by scale).</summary>
    public void ApplySubtitleStyle(SubtitleStyle style, double offsetMs, bool picture = false)
    {
        foreach (var (name, value) in style.MpvProperties(offsetMs, picture))
            SetAsync(name, value, quiet: true); // a refusal is logged (never silently again)
    }

    /// <summary>Plays audio track <paramref name="id"/>. A track the file doesn't have is not asked for (that would silence it).</summary>
    public void SelectAudio(int id)
    {
        if (_tracks.Count > 0 && !MpvRules.Exists(_tracks, "audio", id))
        {
            Log.Warn("player", $"audio track {id} isn't in this file any more; not selected");
            return;
        }
        BeginTrackChange($"audio track {id}");
        SetAsync("aid", id.ToString(CultureInfo.InvariantCulture));
    }

    private volatile string? _subCodec;

    /// <summary>The shown subtitle track is made of pictures (PGS, VobSub), which only scale and move.</summary>
    public bool PictureSubtitles => SubtitleStyle.IsPictureCodec(_subCodec);

    /// <summary>A subtitle track is shown.</summary>
    public bool SubtitlesShown => _tracks.Any(t => t.Type == "sub" && t.Selected);

    // ---- HDR (owner request 2026-12-13) ------------------------------------------------------------

    private volatile DynamicRange _dynamicRange = DynamicRange.Unknown;

    /// <summary>The loaded video's dynamic range, from video-params and the track's Dolby Vision profile (Unknown before a picture); read on libmpv's event thread when the picture changes.</summary>
    public DynamicRange DynamicRange => _dynamicRange;

    private DynamicRange ReadDynamicRange() =>
        Hdr.Detect(GetString("video-params/gamma"), GetString("video-params/primaries"), GetString("current-tracks/video/dolby-vision-profile"));

    /// <summary>
    /// HDR passes through to an HDR display (<c>target-colorspace-hint=auto</c>, libmpv 0.42's default, which sets the
    /// swap chain's colour space from the display on D3D11) or is tone-mapped to SDR (<c>no</c>). Logged, with what
    /// libmpv reports, so a report can tell what happened.
    /// </summary>
    public void SetHdr(bool on)
    {
        string hint = Hdr.ColourspaceHint(on);
        Diag.Add("player", $"target-colorspace-hint={hint}");
        SetAsync("target-colorspace-hint", hint);
    }

    /// <summary>What libmpv says about the picture and its output, for the log.</summary>
    public string ColourReport() =>
        $"gamma={GetString("video-params/gamma")} primaries={GetString("video-params/primaries")} " +
        $"dv={GetString("current-tracks/video/dolby-vision-profile") ?? "none"} vo={GetString("current-vo")} " +
        $"target=({GetString("video-target-params/gamma")}, {GetString("video-target-params/primaries")}) hint={GetString("target-colorspace-hint")}";

    public string? GetString(string name)
    {
        return Call(ctx =>
        {
            IntPtr p = LibMpv.GetPropertyString(ctx, name);
            if (p == IntPtr.Zero) return null;
            try { return Marshal.PtrToStringUTF8(p); }
            finally { LibMpv.Free(p); }
        }, (string?)null);
    }

    /// <summary>The position now (a call into libmpv: the sync engine's reading). The UI uses <see cref="LastPosition"/>.</summary>
    public double GetPosition() => GetDouble("time-pos") ?? double.NaN;

    private long _lastPositionBits = BitConverter.DoubleToInt64Bits(double.NaN);

    /// <summary>The position libmpv reported last (observed; never waits for libmpv), NaN with nothing loaded.</summary>
    public double LastPosition => BitConverter.Int64BitsToDouble(Interlocked.Read(ref _lastPositionBits));

    private double? GetDouble(string name) =>
        Call(ctx => LibMpv.GetProperty(ctx, name, LibMpv.Format.Double, out double v) >= 0 ? v : (double?)null, null);

    // ---- Asynchronous calls and their results -------------------------------------------------------

    private readonly ConcurrentDictionary<ulong, (string What, long At, bool Quiet, bool Command)> _pending = new();
    private long _nextReply = 1000;

    /// <summary>Sets a property without waiting; the result is logged when libmpv answers (only failures when <paramref name="quiet"/>).</summary>
    private void SetAsync(string name, string value, bool quiet = false)
    {
        Call(ctx =>
        {
            ulong id = (ulong)Interlocked.Increment(ref _nextReply);
            _pending[id] = ($"set {name}={value}", Stopwatch.GetTimestamp(), quiet, false);
            IntPtr text = Marshal.StringToCoTaskMemUTF8(value);
            try
            {
                int rc = LibMpv.SetPropertyAsync(ctx, id, name, LibMpv.Format.String, ref text); // libmpv copies the value
                if (rc < 0)
                {
                    _pending.TryRemove(id, out _);
                    Log.Warn("mpv", $"set {name}={value} not sent: {LibMpv.Error(rc)}");
                }
            }
            finally { Marshal.FreeCoTaskMem(text); }
        });
    }

    /// <summary>Runs a command without waiting; a failure is reported (<see cref="Error"/>) and logged when libmpv answers.</summary>
    private void CommandAsync(params string[] args)
    {
        var ptrs = new IntPtr[args.Length + 1];
        try
        {
            for (int i = 0; i < args.Length; i++) ptrs[i] = Marshal.StringToCoTaskMemUTF8(args[i]);
            string what = args[0] == "loadfile"
                ? $"loadfile {(args[1] == _source && _sourceText is { } shown ? shown : LogText.Url(args[1]))}"
                : string.Join(" ", args.Select(a => a.Contains("://", StringComparison.Ordinal) || a.Contains(":\\", StringComparison.Ordinal) ? LogText.Url(a) : a));
            bool quiet = args[0] == "seek"; // the sync engine's seeks: only failures and slow ones
            Call(ctx =>
            {
                ulong id = (ulong)Interlocked.Increment(ref _nextReply);
                _pending[id] = (what, Stopwatch.GetTimestamp(), quiet, true);
                int rc = LibMpv.CommandAsync(ctx, id, ptrs); // libmpv copies the arguments
                if (rc < 0)
                {
                    _pending.TryRemove(id, out _);
                    Log.Warn("mpv", $"{what} not sent: {LibMpv.Error(rc)}");
                    if (args[0] == "loadfile") _opening = false;
                    Error?.Invoke($"{args[0]} failed: {LibMpv.Error(rc)}");
                }
            });
        }
        finally
        {
            foreach (var p in ptrs) if (p != IntPtr.Zero) Marshal.FreeCoTaskMem(p);
        }
    }

    private void OnReply(ulong id, int error)
    {
        if (!_pending.TryRemove(id, out var req)) return;
        double ms = Stopwatch.GetElapsedTime(req.At).TotalMilliseconds;
        if (error < 0)
        {
            Log.Warn("mpv", $"{req.What} → {LibMpv.Error(error)} ({ms:0} ms)");
            if (req.What.StartsWith("loadfile", StringComparison.Ordinal)) { _opening = false; BusyChanged?.Invoke(); }
            if (req.Command) Error?.Invoke($"{req.What.Split(' ')[0]} failed: {LibMpv.Error(error)}");
        }
        else if (!req.Quiet || ms > 1000) Log.Write(ms > 1000 ? LogLevel.Warn : LogLevel.Info, "mpv", $"{req.What} → ok ({ms:0} ms)");
    }

    // ---- Track changes and the sound output -----------------------------------------------------------

    private long _verboseUntil; // Environment.TickCount64 until which libmpv's verbose messages are wanted; 0: none
    private readonly AudioFallback _audioFallback = new();

    /// <summary>
    /// A track change is starting: libmpv's verbose messages of the modules it involves go to the log for a few seconds,
    /// so the reason it's slow or fails is there afterwards.
    /// </summary>
    private void BeginTrackChange(string what)
    {
        Log.Info("player", $"track change: {what}");
        long now = Environment.TickCount64;
        long before = Interlocked.Exchange(ref _verboseUntil, now + 12_000);
        if (before == 0 || now >= before) Call(ctx => LibMpv.RequestLogMessages(ctx, "v"));
    }

    /// <summary>The verbose window is over: back to info (on the event thread, as events arrive).</summary>
    private void EndVerboseIfDue()
    {
        long until = Interlocked.Read(ref _verboseUntil);
        if (until != 0 && Environment.TickCount64 >= until && Interlocked.CompareExchange(ref _verboseUntil, 0, until) == until)
            Call(ctx => LibMpv.RequestLogMessages(ctx, "info"));
    }

    private void OnLogMessage(LibMpv.EventLogMessage m)
    {
        string? prefix = Marshal.PtrToStringUTF8(m.Prefix), level = Marshal.PtrToStringUTF8(m.Level), text = Marshal.PtrToStringUTF8(m.Text)?.TrimEnd('\n');
        long now = Environment.TickCount64;
        long until = Interlocked.Read(ref _verboseUntil);
        bool verbose = until != 0 && now < until;
        if (text is null || (level == "v" && !verbose)) return;
        if (MpvRules.Keep(prefix, level, verbose)) Log.Write(MpvRules.LevelOf(level), "mpv/" + prefix, Redact(text));
        if (CodecProblem(text) is { } problem) Error?.Invoke(problem);
        if (MpvRules.IsAudioOutputStarted(text)) _audioFallback.Reset();
        else if (MpvRules.IsAudioOutputFailure(prefix, text)) OnAudioOutputFailed(now);
    }

    /// <summary>The sound output failed: WASAPI explicitly, then libmpv's default list and device, then say so (<see cref="AudioFallback"/>).</summary>
    private void OnAudioOutputFailed(long now)
    {
        var step = _audioFallback.OnFailure(now);
        if (step == AudioFallbackStep.Wait) return;
        Log.Warn("player", $"the sound output failed (attempt {_audioFallback.Attempts}): {step}");
        switch (step)
        {
            case AudioFallbackStep.UseWasapi:
                SetAsync("ao", "wasapi");
                CommandAsync("ao-reload");
                break;
            case AudioFallbackStep.UseDefault:
                SetAsync("ao", "");
                SetAsync("audio-device", "auto");
                CommandAsync("ao-reload");
                break;
            case AudioFallbackStep.GiveUp:
                AudioFailed?.Invoke("Kino couldn't start the sound on this PC. Check the sound output in Windows' settings (and that no other app has it to itself), then pick the audio track again in Audio.");
                break;
        }
    }

    /// <summary>libmpv's lines name the file or link being played: the log shows it as <see cref="LogText.Url"/> does.</summary>
    private string Redact(string text)
    {
        if (_source is { Length: > 0 } src && text.Contains(src, StringComparison.Ordinal)) text = text.Replace(src, _sourceText ?? LogText.Url(src), StringComparison.Ordinal);
        return text;
    }

    // ---- Internals ------------------------------------------------------------------------

    private void Set(string name, string value) => Check(LibMpv.SetOptionString(_ctx, name, value), $"option {name}");

    private static void Check(int rc, string what)
    {
        if (rc < 0) throw new InvalidOperationException($"{what}: {LibMpv.Error(rc)}");
    }

    private void EventLoop()
    {
        while (!_stopping)
        {
            var evPtr = LibMpv.WaitEvent(_ctx, -1);
            if (_stopping) break;
            var ev = Marshal.PtrToStructure<LibMpv.Event>(evPtr);
            if (ev.EventId == LibMpv.EventId.Shutdown) return;
            // Nothing a handler does may end this thread: an exception here used to end the whole process.
            try
            {
                OnEvent(ev);
                EndVerboseIfDue();
            }
            catch (Exception e)
            {
                Log.Exception("mpv", e, $"handling {ev.EventId} failed");
            }
        }
    }

    private void OnEvent(LibMpv.Event ev)
    {
        switch (ev.EventId)
        {
            case LibMpv.EventId.StartFile:
                _awaitingStart = false;
                Interlocked.Exchange(ref _currentEntry, ev.Data != IntPtr.Zero ? Marshal.ReadInt64(ev.Data) : -1);
                Log.Info("player", "start file");
                break;
            case LibMpv.EventId.FileLoaded:
                Diag.Add("player", "file loaded");
                _hasFile = true;
                _opening = false;
                BusyChanged?.Invoke();
                InBackground(() => Log.Info("player", $"file loaded: duration {GetDouble("duration")?.ToString("0.###", CultureInfo.InvariantCulture) ?? "unknown"} s, " +
                                                     $"demuxer {GetString("current-demuxer") ?? "?"}, {(GetString("seekable") == "yes" ? "seekable" : "not seekable")}"));
                FileLoaded?.Invoke("loaded");
                break;
            case LibMpv.EventId.EndFile:
                var ef = Marshal.PtrToStructure<LibMpv.EventEndFile>(ev.Data);
                Diag.Add("player", $"end of file (error {ef.Error})");
                _hasFile = false;
                // The end of the file being replaced comes before the new one starts: that one is still opening.
                if (!_awaitingStart && (ef.PlaylistEntryId == Interlocked.Read(ref _currentEntry) || ef.Error < 0)) _opening = false;
                BusyChanged?.Invoke();
                string reason = ef.Reason switch { 0 => "end", 2 => "stopped", 3 => "quit", 4 => "error", 5 => "redirect", _ => ef.Reason.ToString(CultureInfo.InvariantCulture) };
                Log.Write(ef.Error < 0 ? LogLevel.Warn : LogLevel.Info, "player", $"end of file: {reason}{(ef.Error < 0 ? $" ({LibMpv.Error(ef.Error)})" : "")}");
                if (ef.Error < 0) Error?.Invoke($"Can't play this file: {LibMpv.Error(ef.Error)}");
                break;
            case LibMpv.EventId.LogMessage:
                OnLogMessage(Marshal.PtrToStructure<LibMpv.EventLogMessage>(ev.Data));
                break;
            case LibMpv.EventId.PropertyChange:
                OnPropertyChange((Prop)ev.ReplyUserdata, Marshal.PtrToStructure<LibMpv.EventProperty>(ev.Data));
                break;
            case LibMpv.EventId.SetPropertyReply or LibMpv.EventId.CommandReply:
                OnReply(ev.ReplyUserdata, ev.Error);
                break;
            case LibMpv.EventId.AudioReconfig:
                Log.Debug("player", "audio reconfigured");
                break;
            case LibMpv.EventId.VideoReconfig:
                InBackground(() =>
                {
                    // libmpv often reports one change twice: a line only when what it says is new (0.6.2).
                    string text = $"video reconfigured: {GetString("video-params/w")}x{GetString("video-params/h")} {GetString("video-params/pixelformat")} hwdec={GetString("hwdec-current")}";
                    if (Interlocked.Exchange(ref _videoLogged, text) != text) Log.Info("player", text);
                });
                break;
            case LibMpv.EventId.QueueOverflow:
                Log.Warn("mpv", "libmpv's event queue overflowed (events were lost)");
                break;
        }
    }

    /// <summary>
    /// Reads that wait for libmpv's core (which is busy for a moment after a file loads) run on the thread pool, so neither
    /// the UI thread nor this event thread ever waits for them.
    /// </summary>
    private void InBackground(Action read) => Task.Run(() =>
    {
        try { read(); }
        catch (Exception e) { Log.Exception("mpv", e, "a background read failed", LogLevel.Warn); }
    });

    private string _tracksLogged = "";
    private string? _videoLogged;

    private void OnPropertyChange(Prop id, LibMpv.EventProperty p)
    {
        if (id is Prop.SubCodec or Prop.Gamma or Prop.TrackList or Prop.ChapterList)
        {
            string? text = p.Format == LibMpv.Format.String && p.Data != IntPtr.Zero && Marshal.ReadIntPtr(p.Data) is var sp && sp != IntPtr.Zero
                ? Marshal.PtrToStringUTF8(sp) : null;
            if (id == Prop.SubCodec)
            {
                _subCodec = text;
                SubtitleCodecChanged?.Invoke(text);
            }
            else if (id == Prop.Gamma)
            {
                InBackground(() =>
                {
                    _dynamicRange = ReadDynamicRange();
                    VideoParamsChanged?.Invoke();
                });
            }
            else if (id == Prop.ChapterList)
            {
                _chapterList = MpvRules.ParseChapters(text);
                ChaptersChanged?.Invoke();
            }
            else
            {
                var tracks = MpvRules.ParseTracks(text);
                _tracks = tracks;
                string summary = string.Join("; ", tracks.Select(t => t.LogText));
                if (summary != _tracksLogged)
                {
                    _tracksLogged = summary;
                    Log.Info("player", tracks.Count == 0 ? "tracks: none" : $"tracks: {summary}");
                }
                TracksChanged?.Invoke(tracks);
            }
            return;
        }
        if (p.Format == LibMpv.Format.None || p.Data == IntPtr.Zero)
        {
            // Unavailable (no file loaded): a state flag mustn't stay stuck on from the last file.
            switch (id)
            {
                case Prop.PausedForCache: _pausedForCache = false; BusyChanged?.Invoke(); break;
                case Prop.CoreIdle: _coreIdle = false; BusyChanged?.Invoke(); break;
                case Prop.Seeking: _seeking = false; BusyChanged?.Invoke(); break;
                case Prop.EofReached: _eof = false; break;
                case Prop.Aspect: _aspect = double.NaN; break;
                case Prop.TimePos: Interlocked.Exchange(ref _lastPositionBits, BitConverter.DoubleToInt64Bits(double.NaN)); break;
            }
            return;
        }

        switch (id)
        {
            case Prop.TimePos:
                double pos = ReadDouble(p.Data);
                Interlocked.Exchange(ref _lastPositionBits, BitConverter.DoubleToInt64Bits(pos));
                CheckJump(pos);
                PositionChanged?.Invoke(pos);
                break;
            case Prop.Duration: Duration = ReadDouble(p.Data); DurationChanged?.Invoke(Duration); break;
            case Prop.Speed: SpeedChanged?.Invoke(ReadDouble(p.Data)); break;
            case Prop.Pause:
                _paused = Marshal.ReadInt32(p.Data) != 0;
                _jumps.SetPaused(_paused || _pausedForCache, Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency);
                PausedChanged?.Invoke(_paused); BusyChanged?.Invoke(); break;
            case Prop.PausedForCache:
                bool cache = Marshal.ReadInt32(p.Data) != 0;
                if (cache != _pausedForCache) Log.Info("player", cache ? $"waiting for data (cache) at {LastPosition:0.0}" : "data arrived: playing on");
                _pausedForCache = cache;
                _jumps.SetPaused(_paused || _pausedForCache, Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency); // a stall isn't time played
                BufferingChanged?.Invoke(_pausedForCache);
                BusyChanged?.Invoke();
                break;
            case Prop.CoreIdle: _coreIdle = Marshal.ReadInt32(p.Data) != 0; BusyChanged?.Invoke(); break;
            case Prop.Seeking: _seeking = Marshal.ReadInt32(p.Data) != 0; BusyChanged?.Invoke(); break;
            case Prop.EofReached: _eof = Marshal.ReadInt32(p.Data) != 0; EofChanged?.Invoke(_eof); BusyChanged?.Invoke(); break;
            case Prop.Aspect:
                _aspect = ReadDouble(p.Data);
                if (double.IsFinite(_aspect) && _aspect > 0 && !_pictureSeen)
                {
                    _pictureSeen = true;
                    PictureShown?.Invoke();
                }
                break;
        }
    }

    /// <summary>
    /// Logs a jump libmpv made by itself: the position moved more than 1.5 s from where it should be with no seek or load
    /// from Kino in the last 2 s (the sign of what the 0:00-and-back reports describe).
    /// </summary>
    private void CheckJump(double pos)
    {
        long now = Stopwatch.GetTimestamp();
        bool commanded = Stopwatch.GetElapsedTime(_lastCommandAt, now).TotalSeconds < 2;
        if (_jumps.Sample(pos, now / (double)Stopwatch.Frequency, commanded) is double from)
            Diag.Add("JUMP", $"player position {from:0.000} → {pos:0.000} by itself (paused={_jumps.Paused})");
    }

    /// <summary>Turns libmpv decoder warnings into a message that names the codec (spec §15.5), or null.</summary>
    public static string? CodecProblem(string? log)
    {
        if (log is null) return null;
        var m = System.Text.RegularExpressions.Regex.Match(log, @"Failed to initialize a decoder for codec '([^']+)'");
        if (m.Success) return $"This file uses the {m.Groups[1].Value} codec, which Kino can't decode on this PC. Try another copy of the file.";
        if (log.Contains("Could not open codec", StringComparison.OrdinalIgnoreCase)) return "A codec in this file couldn't be opened. Try another copy of the file.";
        return null;
    }

    private static double ReadDouble(IntPtr p) => BitConverter.Int64BitsToDouble(Marshal.ReadInt64(p));

    // ---- Calls and shutdown -------------------------------------------------------------------------------

    /// <summary>Calls libmpv unless the player has been shut down; <paramref name="closed"/> then.</summary>
    private T Call<T>(Func<IntPtr, T> call, T closed)
    {
        Interlocked.Increment(ref _inFlight);
        try { return _closed ? closed : call(_ctx); }
        finally { Interlocked.Decrement(ref _inFlight); }
    }

    private void Call(Action<IntPtr> call)
    {
        Interlocked.Increment(ref _inFlight);
        try { if (!_closed) call(_ctx); }
        finally { Interlocked.Decrement(ref _inFlight); }
    }

    /// <summary>
    /// Ends libmpv (closing Kino). From then on every call does nothing. libmpv is destroyed on a thread of its own:
    /// <c>mpv_terminate_destroy</c> waits for its video thread, which destroys its window inside the video host and so
    /// needs answers from the UI thread; called on the UI thread with a plain wait, that never finished and Kino never
    /// exited (0.4.0's freeze after closing). <paramref name="wait"/> waits for it on the caller's thread (the UI thread
    /// passes <see cref="NativeWait.PumpingSentMessages"/>). True if libmpv finished within <paramref name="timeout"/>;
    /// if not, it is left to the process exit.
    /// </summary>
    public bool Shutdown(TimeSpan timeout, Func<WaitHandle, TimeSpan, bool>? wait = null)
    {
        if (_closed) return _terminated;
        _closed = true;
        _stopping = true;
        var done = new ManualResetEvent(false);
        void Terminate()
        {
            try
            {
                // Calls that started before _closed finish first (they are short), and the event thread leaves mpv_wait_event.
                for (int i = 0; i < 100 && Volatile.Read(ref _inFlight) > 0; i++) Thread.Sleep(5);
                if (Volatile.Read(ref _inFlight) > 0) return; // a call is still inside libmpv: never destroy under it (left to the exit)
                LibMpv.Wakeup(_ctx);
                if (!_eventThread.Join(TimeSpan.FromSeconds(1))) return; // still inside libmpv: never destroy under it
                LibMpv.TerminateDestroy(_ctx);
                _terminated = true;
            }
            catch (Exception e) { Diag.Add("player", $"shutdown failed: {e.Message}"); }
            finally { done.Set(); }
        }
        new Thread(Terminate) { IsBackground = true, Name = "mpv-terminate" }.Start();
        bool finished = (wait ?? ((h, t) => h.WaitOne(t)))(done, timeout);
        Diag.Add("player", finished ? (_terminated ? "shut down" : "shut down without destroying libmpv") : "shutdown timed out");
        Log.Info("player", finished ? (_terminated ? "libmpv ended" : "libmpv left to the process exit") : "libmpv didn't end in time");
        return finished && _terminated;
    }

    private volatile bool _terminated;

    public void Dispose() => Shutdown(TimeSpan.FromSeconds(3));
}
