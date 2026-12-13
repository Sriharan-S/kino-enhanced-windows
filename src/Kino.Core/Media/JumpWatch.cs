namespace Kino.Core.Media;

/// <summary>
/// Notices a jump the player made by itself (the sign of the 0:00-and-back reports): the position moved more than
/// <see cref="Threshold"/> s from where it should be, with no seek or load from Kino just before. Since 0.6.2 the
/// clock restarts when the player pauses or plays: before, pressing Play after a pause counted the whole pause as time
/// played, and every play was logged as a jump; a wait for data (paused-for-cache) counts as paused, and a new file starts
/// afresh. Thread-safe (positions come on libmpv's thread, Play from the UI).
/// </summary>
public sealed class JumpWatch
{
    /// <summary>Seconds off the expected position that count as a jump.</summary>
    public const double Threshold = 1.5;

    private readonly Lock _gate = new();
    private double _lastPos = double.NaN, _lastAt;
    private bool _paused = true;

    /// <summary>Paused or playing (asked by Kino, or reported by the player), at <paramref name="now"/> seconds.</summary>
    public void SetPaused(bool paused, double now)
    {
        lock (_gate)
        {
            if (paused == _paused) return;
            _paused = paused;
            _lastAt = now; // the position moves from here on (or stops here)
        }
    }

    /// <summary>A new position at <paramref name="now"/> s. A jump returns where it was before (else null).</summary>
    /// <param name="commanded">Kino seeked or loaded in the last moments: any move is expected.</param>
    public double? Sample(double pos, double now, bool commanded)
    {
        lock (_gate)
        {
            double? from = null;
            if (double.IsFinite(_lastPos) && double.IsFinite(pos))
            {
                double expected = _lastPos + (_paused ? 0 : now - _lastAt);
                if (Math.Abs(pos - expected) > Threshold && !commanded) from = _lastPos;
            }
            _lastPos = pos;
            _lastAt = now;
            return from;
        }
    }

    /// <summary>A new file: no position to compare with until it reports one.</summary>
    public void Reset()
    {
        lock (_gate) _lastPos = double.NaN;
    }

    /// <summary>Paused, as last set.</summary>
    public bool Paused { get { lock (_gate) return _paused; } }
}
