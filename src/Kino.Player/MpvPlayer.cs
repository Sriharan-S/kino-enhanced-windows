using System.Runtime.InteropServices;
using System.Globalization;
using Kino.Core;
using Kino.Core.Media;
using Kino.Core.Sync;

namespace Kino.Player;

/// <summary>
/// Managed wrapper around one libmpv instance that renders into a native window (HWND).
/// Property changes are raised on the mpv event thread; callers must marshal to the UI thread.
/// libmpv's client API is thread-safe, so <see cref="IPlayback"/> members may be called from any thread.
/// </summary>
public sealed class MpvPlayer : IDisposable, IPlayback
{
    private enum Prop : ulong { TimePos = 1, Duration, Pause, PausedForCache, Speed, EofReached, CoreIdle, Seeking, SubCodec, Gamma }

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
    bool IPlayback.IsBuffering => PlayerState.IsBuffering(_pausedForCache, _seeking, _coreIdle, _paused, _eof);
    void IPlayback.Seek(double seconds) => SeekAbsolute(seconds);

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

    public MpvPlayer(IntPtr hostHwnd)
    {
        _ctx = LibMpv.Create();
        if (_ctx == IntPtr.Zero) throw new InvalidOperationException("mpv_create failed");

        // Options must be set before mpv_initialize.
        Set("wid", ((long)hostHwnd).ToString());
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
        LibMpv.RequestLogMessages(_ctx, "warn"); // to name codecs we can't decode (spec §15.5)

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

        _eventThread = new Thread(EventLoop) { IsBackground = true, Name = "mpv-events" };
        _eventThread.Start();
    }

    // ---- Commands -------------------------------------------------------------------------

    private long _lastCommandAt; // Stopwatch timestamp of Kino's last seek or load
    private double _lastPos = double.NaN;
    private long _lastPosAt;
    private double _loggedSpeed = 1;

    public void Load(string pathOrUrl)
    {
        Diag.Add("player", pathOrUrl.Contains("://", StringComparison.Ordinal) ? "load a link" : "load a file");
        _lastCommandAt = System.Diagnostics.Stopwatch.GetTimestamp();
        Duration = double.NaN; // unknown until the new file reports it
        Command("loadfile", pathOrUrl, "replace");
    }

    public void SetPaused(bool paused)
    {
        if (paused != _paused) Diag.Add("player", $"{(paused ? "pause" : "play")} at {GetPosition():0.000}");
        _paused = paused; // optimistic; the observed property confirms it shortly after
        int flag = paused ? 1 : 0;
        Call(ctx => LibMpv.SetProperty(ctx, "pause", LibMpv.Format.Flag, ref flag));
    }

    public void SeekAbsolute(double seconds)
    {
        Diag.Add("player", $"seek {GetPosition():0.000} → {seconds:0.000}");
        _lastCommandAt = System.Diagnostics.Stopwatch.GetTimestamp();
        Command("seek", seconds.ToString(System.Globalization.CultureInfo.InvariantCulture), "absolute+exact");
    }

    /// <summary>Playback rate. The sync engine uses fine steps (e.g. 0.95–1.05); pitch is preserved.</summary>
    public void SetSpeed(double speed)
    {
        if (Math.Abs(speed - _loggedSpeed) >= 0.005 || (speed == 1 && _loggedSpeed != 1))
        {
            Diag.Add("player", $"speed {speed:0.0000}");
            _loggedSpeed = speed;
        }
        Call(ctx => LibMpv.SetProperty(ctx, "speed", LibMpv.Format.Double, ref speed));
    }

    public void SetVolume(double percent) => Call(ctx => LibMpv.SetProperty(ctx, "volume", LibMpv.Format.Double, ref percent));

    public void SetMuted(bool muted)
    {
        int flag = muted ? 1 : 0;
        Call(ctx => LibMpv.SetProperty(ctx, "mute", LibMpv.Format.Flag, ref flag));
    }

    // ---- Picture (local only, spec §16) -----------------------------------------------------

    /// <summary>Applies zoom, pan, aspect and fit. <paramref name="windowAspect"/> is the video area's width / height.</summary>
    public void ApplyView(ViewSettings v, double windowAspect)
    {
        v = v.Clamped();
        SetString("video-zoom", ViewMath.MpvZoom(v.Zoom).ToString("0.####", CultureInfo.InvariantCulture));
        SetString("video-pan-x", v.PanX.ToString("0.####", CultureInfo.InvariantCulture));
        SetString("video-pan-y", v.PanY.ToString("0.####", CultureInfo.InvariantCulture));
        SetString("video-aspect-override", ViewMath.MpvAspect(v.Aspect));
        double videoAspect = AspectOf(v.Aspect) ?? VideoAspect ?? 16.0 / 9;
        var (keep, panscan) = ViewMath.FitProperties(v.Fit, videoAspect, windowAspect > 0 ? windowAspect : 16.0 / 9);
        SetString("keepaspect", keep ? "yes" : "no");
        SetString("panscan", panscan.ToString("0.##", CultureInfo.InvariantCulture));
    }

    /// <summary>The picture's display aspect ratio, once a video is loaded.</summary>
    public double? VideoAspect =>
        Call(ctx => LibMpv.GetProperty(ctx, "video-params/aspect", LibMpv.Format.Double, out var a) >= 0 && a > 0 ? a : (double?)null, null);

    private static double? AspectOf(string ratio)
    {
        var parts = ratio.Split(":");
        return parts.Length == 2 && double.TryParse(parts[0], CultureInfo.InvariantCulture, out var w) && double.TryParse(parts[1], CultureInfo.InvariantCulture, out var h) && h > 0 ? w / h : null;
    }

    // ---- Tracks ------------------------------------------------------------------------------

    public sealed record Track(int Id, string Type, string Label, bool Selected, bool External);

    /// <summary>The loaded file's tracks of one type ("audio", "video", "sub").</summary>
    public IReadOnlyList<Track> Tracks(string type)
    {
        var list = new List<Track>();
        if (GetDouble("track-list/count") is not { } count) return list;
        for (int i = 0; i < (int)count; i++)
        {
            if (GetString($"track-list/{i}/type") != type) continue;
            if (!int.TryParse(GetString($"track-list/{i}/id"), out int id)) continue;
            string? title = GetString($"track-list/{i}/title"), lang = GetString($"track-list/{i}/lang"), codec = GetString($"track-list/{i}/codec");
            string channels = GetString($"track-list/{i}/demux-channel-count") is { } ch ? $"{ch} ch" : "";
            string label = string.Join(" · ", new[] { title, lang?.ToUpperInvariant(), codec, channels }.Where(x => !string.IsNullOrEmpty(x)));
            list.Add(new Track(id, type, label.Length > 0 ? label : $"Track {id}", GetString($"track-list/{i}/selected") == "yes",
                               GetString($"track-list/{i}/external") == "yes"));
        }
        return list;
    }

    /// <summary>The loaded file's chapters (start time in seconds, title if any), in order. Empty when it has none.</summary>
    public IReadOnlyList<(double Time, string? Title)> Chapters()
    {
        var list = new List<(double, string?)>();
        if (GetDouble("chapter-list/count") is not { } count) return list;
        for (int i = 0; i < (int)count; i++)
        {
            if (GetDouble($"chapter-list/{i}/time") is not { } t || !double.IsFinite(t)) continue;
            list.Add((t, GetString($"chapter-list/{i}/title")));
        }
        return list;
    }

    // ---- Subtitles (spec §17) ----------------------------------------------------------------

    /// <summary>Adds an external subtitle file and shows it. Returns its track id.</summary>
    public int? AddSubtitle(string path)
    {
        Command("sub-add", path, "select");
        return int.TryParse(GetString("sid"), out int id) ? id : null;
    }

    /// <summary>Shows subtitle track <paramref name="id"/>, or none.</summary>
    public void SelectSubtitle(int? id) => SetString("sid", id?.ToString(CultureInfo.InvariantCulture) ?? "no");

    /// <summary>Local look and timing (spec §17.4). <paramref name="picture"/>: the shown track is made of pictures (sized by scale).</summary>
    public void ApplySubtitleStyle(SubtitleStyle style, double offsetMs, bool picture = false)
    {
        foreach (var (name, value) in style.MpvProperties(offsetMs, picture))
        {
            int rc = Call(ctx => LibMpv.SetPropertyString(ctx, name, value), 0);
            if (rc < 0) Diag.Add("player", $"subtitle style: {name} refused ({LibMpv.Error(rc)})"); // never silently again
        }
    }

    public void SelectAudio(int id) => SetString("aid", id.ToString(CultureInfo.InvariantCulture));

    /// <summary>The shown subtitle track is made of pictures (PGS, VobSub), which only scale and move.</summary>
    public bool PictureSubtitles => SubtitleStyle.IsPictureCodec(GetString("current-tracks/sub/codec"));

    /// <summary>A subtitle track is shown.</summary>
    public bool SubtitlesShown => GetString("current-tracks/sub/id") is { Length: > 0 };

    // ---- HDR (owner request 2026-12-13) ------------------------------------------------------------

    /// <summary>The loaded video's dynamic range, from video-params and the track's Dolby Vision profile (Unknown before a picture).</summary>
    public DynamicRange DynamicRange =>
        Hdr.Detect(GetString("video-params/gamma"), GetString("video-params/primaries"), GetString("current-tracks/video/dolby-vision-profile"));

    /// <summary>
    /// HDR passes through to an HDR display (<c>target-colorspace-hint=auto</c>, libmpv 0.42's default, which sets the
    /// swap chain's colour space from the display on D3D11) or is tone-mapped to SDR (<c>no</c>). Logged, with what
    /// libmpv reports, so a report can tell what happened.
    /// </summary>
    public void SetHdr(bool on)
    {
        string hint = Hdr.ColourspaceHint(on);
        int rc = Call(ctx => LibMpv.SetPropertyString(ctx, "target-colorspace-hint", hint), 0);
        Diag.Add("player", rc < 0 ? $"target-colorspace-hint={hint} refused ({LibMpv.Error(rc)})" : $"target-colorspace-hint={hint}");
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

    private void SetString(string name, string value) => Call(ctx => LibMpv.SetPropertyString(ctx, name, value));

    public double GetPosition() => GetDouble("time-pos") ?? double.NaN;

    private double? GetDouble(string name) =>
        Call(ctx => LibMpv.GetProperty(ctx, name, LibMpv.Format.Double, out double v) >= 0 ? v : (double?)null, null);

    // ---- Internals ------------------------------------------------------------------------

    private void Set(string name, string value) => Check(LibMpv.SetOptionString(_ctx, name, value), $"option {name}");

    private void Command(params string[] args)
    {
        var ptrs = new IntPtr[args.Length + 1];
        try
        {
            for (int i = 0; i < args.Length; i++) ptrs[i] = Marshal.StringToCoTaskMemUTF8(args[i]);
            int rc = Call(ctx => LibMpv.Command(ctx, ptrs), 0);
            if (rc < 0) Error?.Invoke($"{args[0]} failed: {LibMpv.Error(rc)}");
        }
        finally
        {
            foreach (var p in ptrs) if (p != IntPtr.Zero) Marshal.FreeCoTaskMem(p);
        }
    }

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

            switch (ev.EventId)
            {
                case LibMpv.EventId.Shutdown:
                    return;
                case LibMpv.EventId.FileLoaded:
                    Diag.Add("player", "file loaded");
                    FileLoaded?.Invoke("loaded");
                    break;
                case LibMpv.EventId.EndFile:
                    var ef = Marshal.PtrToStructure<LibMpv.EventEndFile>(ev.Data);
                    Diag.Add("player", $"end of file (error {ef.Error})");
                    if (ef.Error < 0) Error?.Invoke($"Can't play this file: {LibMpv.Error(ef.Error)}");
                    break;
                case LibMpv.EventId.LogMessage:
                    var log = Marshal.PtrToStructure<LibMpv.EventLogMessage>(ev.Data);
                    if (CodecProblem(Marshal.PtrToStringUTF8(log.Text)) is { } problem) Error?.Invoke(problem);
                    break;
                case LibMpv.EventId.PropertyChange:
                    OnPropertyChange((Prop)ev.ReplyUserdata, Marshal.PtrToStructure<LibMpv.EventProperty>(ev.Data));
                    break;
            }
        }
    }

    private void OnPropertyChange(Prop id, LibMpv.EventProperty p)
    {
        if (id is Prop.SubCodec or Prop.Gamma)
        {
            string? text = p.Format == LibMpv.Format.String && p.Data != IntPtr.Zero && Marshal.ReadIntPtr(p.Data) is var sp && sp != IntPtr.Zero
                ? Marshal.PtrToStringUTF8(sp) : null;
            if (id == Prop.SubCodec) SubtitleCodecChanged?.Invoke(text);
            else VideoParamsChanged?.Invoke();
            return;
        }
        if (p.Format == LibMpv.Format.None || p.Data == IntPtr.Zero)
        {
            // Unavailable (no file loaded): a state flag mustn't stay stuck on from the last file.
            switch (id)
            {
                case Prop.PausedForCache: _pausedForCache = false; break;
                case Prop.CoreIdle: _coreIdle = false; break;
                case Prop.Seeking: _seeking = false; break;
                case Prop.EofReached: _eof = false; break;
            }
            return;
        }

        switch (id)
        {
            case Prop.TimePos:
                double pos = ReadDouble(p.Data);
                CheckJump(pos);
                PositionChanged?.Invoke(pos);
                break;
            case Prop.Duration: Duration = ReadDouble(p.Data); DurationChanged?.Invoke(Duration); break;
            case Prop.Speed: SpeedChanged?.Invoke(ReadDouble(p.Data)); break;
            case Prop.Pause: _paused = Marshal.ReadInt32(p.Data) != 0; PausedChanged?.Invoke(_paused); break;
            case Prop.PausedForCache: _pausedForCache = Marshal.ReadInt32(p.Data) != 0; BufferingChanged?.Invoke(_pausedForCache); break;
            case Prop.CoreIdle: _coreIdle = Marshal.ReadInt32(p.Data) != 0; break;
            case Prop.Seeking: _seeking = Marshal.ReadInt32(p.Data) != 0; break;
            case Prop.EofReached: _eof = Marshal.ReadInt32(p.Data) != 0; EofChanged?.Invoke(_eof); break;
        }
    }

    /// <summary>
    /// Logs a jump libmpv made by itself: the position moved more than 1.5 s from where it should be with no seek or load
    /// from Kino in the last 2 s (the sign of what the 0:00-and-back reports describe).
    /// </summary>
    private void CheckJump(double pos)
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        double since = System.Diagnostics.Stopwatch.GetElapsedTime(_lastPosAt, now).TotalSeconds;
        if (double.IsFinite(_lastPos))
        {
            double expected = _lastPos + (_paused ? 0 : since);
            bool commanded = System.Diagnostics.Stopwatch.GetElapsedTime(_lastCommandAt, now).TotalSeconds < 2;
            if (Math.Abs(pos - expected) > 1.5 && !commanded) Diag.Add("JUMP", $"player position {_lastPos:0.000} → {pos:0.000} by itself (paused={_paused})");
        }
        _lastPos = pos;
        _lastPosAt = now;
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
        return finished && _terminated;
    }

    private volatile bool _terminated;

    public void Dispose() => Shutdown(TimeSpan.FromSeconds(3));
}
