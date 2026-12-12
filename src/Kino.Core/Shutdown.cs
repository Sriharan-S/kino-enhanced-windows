namespace Kino.Core;

/// <summary>
/// What closing Kino does, in order (WIN close fix, 0.4.1). Every step runs even when an earlier one throws, and the whole
/// sequence runs once, however many close events arrive (the window's Closing, then its Closed).
/// </summary>
public sealed class ShutdownSequence
{
    private readonly List<(string Name, Action Run)> _steps = [];
    private int _ran;

    /// <summary>Adds a step; steps run in the order added.</summary>
    public ShutdownSequence Add(string name, Action run)
    {
        _steps.Add((name, run));
        return this;
    }

    /// <summary>True once <see cref="Run"/> has started.</summary>
    public bool HasRun => Volatile.Read(ref _ran) != 0;

    /// <summary>
    /// Runs every step once, in order. A step that throws is reported to <paramref name="failed"/> and the next one still
    /// runs. Returns the names of the steps that failed (none on a second call: nothing runs then).
    /// </summary>
    public IReadOnlyList<string> Run(Action<string, Exception>? failed = null)
    {
        if (Interlocked.Exchange(ref _ran, 1) != 0) return [];
        var failures = new List<string>();
        foreach (var (name, run) in _steps)
        {
            try { run(); }
            catch (Exception e)
            {
                failures.Add(name);
                try { failed?.Invoke(name, e); } catch (Exception) { /* reporting must not stop the rest */ }
            }
        }
        return failures;
    }
}

/// <summary>Waiting for work that may never finish (a network goodbye, a native library's teardown) without hanging.</summary>
public static class Bounded
{
    /// <summary>
    /// Starts <paramref name="work"/> on the thread pool, so it never needs the calling thread, and waits at most
    /// <paramref name="timeout"/>. True if it finished (even with an error) in time; false if it is still running, in which
    /// case it is left to finish or die with the process.
    /// </summary>
    public static bool Run(Func<Task> work, TimeSpan timeout)
    {
        var task = Task.Run(work);
        return Wait(task, timeout);
    }

    /// <summary>Waits at most <paramref name="timeout"/> for <paramref name="task"/>; never throws its error.</summary>
    public static bool Wait(Task task, TimeSpan timeout)
    {
        try { return task.Wait(timeout < TimeSpan.Zero ? TimeSpan.Zero : timeout); }
        catch (AggregateException) { return true; } // it finished, with an error: nothing to wait for
    }
}

/// <summary>
/// Makes sure a closing Kino really ends. Started when the window starts to close: if the process is still alive after
/// <c>soft</c>, it exits it (<see cref="Environment.Exit"/> in the app); if even that hasn't ended it after a further
/// <c>hard</c>, it terminates it. A process that never exits kept its windows (a disabled video window, the fullscreen
/// presenter) on screen and stopped the installer replacing Kino.exe. Normally the process has ended long before.
/// </summary>
public sealed class ExitWatchdog : IDisposable
{
    private readonly TimeSpan _soft, _hard;
    private readonly Action _softExit, _hardExit;
    private readonly CancellationTokenSource _cts = new();
    private int _started;

    public ExitWatchdog(TimeSpan soft, Action softExit, TimeSpan hard, Action hardExit)
    {
        _soft = soft;
        _hard = hard;
        _softExit = softExit;
        _hardExit = hardExit;
    }

    /// <summary>Starts the countdown (once; later calls do nothing). Runs on its own background threads.</summary>
    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) != 0) return;
        var token = _cts.Token;
        StartThread("exit-watchdog", () =>
        {
            if (token.WaitHandle.WaitOne(_soft)) return; // cancelled
            // The hard exit is armed first, on its own thread: the soft exit may itself hang (it runs exit handlers).
            StartThread("exit-watchdog-hard", () =>
            {
                if (!token.WaitHandle.WaitOne(_hard)) _hardExit();
            });
            _softExit();
        });
    }

    private static void StartThread(string name, Action run) => new Thread(() => run()) { IsBackground = true, Name = name }.Start();

    /// <summary>Stops the countdown (tests; the app never needs to).</summary>
    public void Dispose()
    {
        _cts.Cancel();
    }
}
