namespace Kino;

/// <summary>
/// Kino's entry point (instead of the one XAML generates, 0.6.1): Kino.exe started as the crash dump helper
/// (<see cref="Kino.Core.CrashDump"/>: <c>--kino-dump pid thread pointers path</c>) writes the dump of the Kino that
/// started it and exits, without any window; otherwise the app starts as XAML's own entry point would.
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (Kino.Core.CrashDump.RunHelper(args) is int code) return code;
        WinRT.ComWrappersSupport.InitializeComWrappers();
        Microsoft.UI.Xaml.Application.Start(p =>
        {
            var context = new Microsoft.UI.Dispatching.DispatcherQueueSynchronizationContext(Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            new App();
        });
        return 0;
    }
}
