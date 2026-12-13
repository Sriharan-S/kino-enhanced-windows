using System.Globalization;
using System.Runtime.InteropServices;
using Kino.Core;
using Kino.Core.Media;

namespace Kino.Player;

/// <summary>
/// Chapter pictures from a second, hidden libmpv (owner request 2026-12-13): no window and no video output
/// (<c>vo=null</c>), no audio, no subtitles, software decoding with two threads, and every frame scaled down to
/// 160 × 90 by a filter, so each picture is a small JPEG from <c>screenshot-to-file … video</c> after a seek while
/// paused (checked offscreen with libmpv 0.42: ~10–40 ms each for a local 720p file). A small demuxer cache keeps its
/// memory low. It never touches the main player.
/// </summary>
public sealed class MpvThumbnails : IThumbnailSource
{
    public const int Width = 160, Height = 90;

    public Task<IThumbnailSession?> OpenAsync(string source, CancellationToken ct) =>
        Task.Run<IThumbnailSession?>(() => Session.Open(source, ct), ct);

    private sealed class Session : IThumbnailSession
    {
        private readonly IntPtr _ctx;
        private readonly bool _link;
        private bool _disposed;

        private Session(IntPtr ctx, bool link)
        {
            _ctx = ctx;
            _link = link;
        }

        public static Session? Open(string source, CancellationToken ct)
        {
            IntPtr ctx = LibMpv.Create();
            if (ctx == IntPtr.Zero) return null;
            bool link = source.Contains("://", StringComparison.Ordinal);
            var session = new Session(ctx, link);
            try
            {
                foreach (var (k, v) in new[]
                {
                    ("vo", "null"), ("audio", "no"), ("sid", "no"), ("terminal", "no"), ("pause", "yes"), ("hwdec", "no"),
                    ("vd-lavc-threads", "2"), ("vd-lavc-skiploopfilter", "all"),
                    ("vf", $"scale=w={Width}:h={Height}:force_original_aspect_ratio=decrease"),
                    ("screenshot-format", "jpg"), ("screenshot-jpeg-quality", "80"), ("keep-open", "yes"),
                    ("demuxer-max-bytes", "8MiB"), ("demuxer-max-back-bytes", "1MiB"), ("ytdl", "no"), ("load-scripts", "no"),
                    ("osc", "no"), ("config", "no"), ("input-default-bindings", "no"), ("sub-auto", "no"), ("audio-file-auto", "no"),
                    ("user-agent", MpvRules.UserAgentFor(source)), ("cache-pause", "no"),
                })
                    LibMpv.SetOptionString(ctx, k, v);
                if (LibMpv.Initialize(ctx) < 0) { session.Dispose(); return null; }
                Log.Info("chapters", $"hidden player opening {LogText.Url(source)}");
                if (session.Command("loadfile", source) < 0 || !session.WaitFor(LibMpv.EventId.FileLoaded, link ? 30 : 10, ct))
                {
                    Log.Warn("chapters", "the hidden player couldn't open it");
                    session.Dispose();
                    return null;
                }
                session.WaitFor(LibMpv.EventId.PlaybackRestart, link ? 20 : 5, ct); // the first picture, so a seek's restart isn't confused with it
                return session;
            }
            catch
            {
                session.Dispose();
                throw;
            }
        }

        public Task<bool> CaptureAsync(double seconds, string path, CancellationToken ct) => Task.Run(() =>
        {
            // Exact for files (the chapter's own picture); to the nearest keyframe for links, which costs far less to fetch.
            string mode = _link ? "absolute+keyframes" : "absolute+exact";
            if (Command("seek", seconds.ToString("0.###", CultureInfo.InvariantCulture), mode) < 0) return false;
            if (!WaitFor(LibMpv.EventId.PlaybackRestart, _link ? 20 : 8, ct)) return false;
            return Command("screenshot-to-file", path, "video") >= 0 && File.Exists(path);
        }, ct);

        /// <summary>Waits for an event (polling, so a cancel is seen within 100 ms). False on a timeout, the file ending, or a cancel.</summary>
        private bool WaitFor(LibMpv.EventId id, double timeoutSeconds, CancellationToken ct)
        {
            var until = DateTime.UtcNow.AddSeconds(timeoutSeconds);
            while (DateTime.UtcNow < until)
            {
                ct.ThrowIfCancellationRequested();
                var ev = Marshal.PtrToStructure<LibMpv.Event>(LibMpv.WaitEvent(_ctx, 0.1));
                if (ev.EventId == id) return true;
                if (ev.EventId is LibMpv.EventId.EndFile or LibMpv.EventId.Shutdown) return false;
            }
            return false;
        }

        private int Command(params string[] args)
        {
            var ptrs = new IntPtr[args.Length + 1];
            try
            {
                for (int i = 0; i < args.Length; i++) ptrs[i] = Marshal.StringToCoTaskMemUTF8(args[i]);
                return LibMpv.Command(_ctx, ptrs);
            }
            finally
            {
                foreach (var p in ptrs) if (p != IntPtr.Zero) Marshal.FreeCoTaskMem(p);
            }
        }

        /// <summary>Ends the hidden libmpv. It has no window, so ending it never waits on the UI thread.</summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Log.Info("chapters", "hidden player closed");
            try { LibMpv.TerminateDestroy(_ctx); }
            catch (Exception e) when (e is SEHException) { Diag.Add("chapters", "hidden player didn't close cleanly"); }
        }
    }
}
