namespace Kino;

/// <summary>
/// Kino's entry point (instead of the one XAML generates, 0.6.1): Kino.exe started as the crash dump helper
/// (<see cref="Kino.Core.CrashDump"/>: <c>--kino-dump pid thread pointers path</c>) writes the dump of the Kino that
/// started it and exits, without any window; otherwise XAML's own entry point starts the app.
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (Kino.Core.CrashDump.RunHelper(args) is int code) return code;
        XamlGeneratedProgram.XamlGeneratedMain();
        return 0;
    }
}
