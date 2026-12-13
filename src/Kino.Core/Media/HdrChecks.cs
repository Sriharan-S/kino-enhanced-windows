namespace Kino.Core.Media;

/// <summary>
/// The display's HDR state is read off the UI thread (0.6.2): one read at a time, and a request that comes while one runs
/// makes it read once more when it ends (never two at once, never a request lost). Thread-safe.
/// </summary>
public sealed class HdrChecks
{
    /// <summary>With an HDR video loaded, the display is read again this often in case Windows' change event never comes.</summary>
    public const int FallbackSeconds = 30;

    private int _state; // 0 idle, 1 reading, 2 reading and asked again

    /// <summary>Asks for a read. True: start one now. False: one is running and will read again when it ends.</summary>
    public bool Request()
    {
        while (true)
        {
            int s = Volatile.Read(ref _state);
            if (s == 0 && Interlocked.CompareExchange(ref _state, 1, 0) == 0) return true;
            if (s == 1 && Interlocked.CompareExchange(ref _state, 2, 1) == 1) return false;
            if (s == 2) return false;
        }
    }

    /// <summary>A read ended. True: read again (asked meanwhile). False: nothing more to do.</summary>
    public bool Done()
    {
        while (true)
        {
            int s = Volatile.Read(ref _state);
            if (s == 2 && Interlocked.CompareExchange(ref _state, 1, 2) == 2) return true;
            if (s == 1 && Interlocked.CompareExchange(ref _state, 0, 1) == 1) return false;
            if (s == 0) return false;
        }
    }
}
