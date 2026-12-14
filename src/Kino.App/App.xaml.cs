using Kino.Core;
using Microsoft.UI.Xaml;

namespace Kino;

public partial class App : Application
{
    private MainWindow? _window;
    private SingleInstance? _instance;

    public App()
    {
        // The log file first (AppLog, 0.6.1), so even a failure in XAML's start-up is in it.
        AppLog.Start(Environment.GetCommandLineArgs().Skip(1).ToArray());
        AppLog.InstallNativeCrashFilter();
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            AppLog.Fatal($"unhandled .NET exception{(e.IsTerminating ? " (ending Kino)" : "")}", e.ExceptionObject as Exception);
            WriteCrashLog(e.ExceptionObject as Exception);
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Kino.Core.Log.Exception("task", e.Exception, "a background task failed and nobody looked", Kino.Core.LogLevel.Warn);
            e.SetObserved(); // background work must never take the app down
        };
        InitializeComponent();
        // 0.6.2 (the owner's two XAML fail-fasts, 0xc000027b): XAML ends the process at once for some of its own errors, a
        // layout cycle among them, without raising UnhandledException or reaching the native crash filter (it is a
        // fail-fast, which skips both; WinUI desktop apps have no CoreApplication error event to hook instead). Windows'
        // own crash dumps catch it (README, "Crash dumps"). What XAML can say is asked for: a layout cycle's details go to
        // the debug output (DebugView or a debugger reads them), and a missing resource is logged.
        try
        {
            DebugSettings.LayoutCycleTracingLevel = Microsoft.UI.Xaml.LayoutCycleTracingLevel.High;
            DebugSettings.IsXamlResourceReferenceTracingEnabled = true;
            DebugSettings.XamlResourceReferenceFailed += (_, e) => Kino.Core.Log.Warn("xaml", $"resource reference failed: {e.Message}");
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Kino.Core.Log.Exception("xaml", e, "XAML's debug settings couldn't be set", Kino.Core.LogLevel.Warn);
        }
        UnhandledException += (_, e) =>
        {
            AppLog.Fatal($"unhandled exception on the UI thread ({e.Message})", e.Exception);
            WriteCrashLog(e.Exception);
        };
    }

    /// <summary>Appends to crash.log in the data folder (%LOCALAPPDATA%\Kino, or Data\ next to Kino.exe when portable).</summary>
    internal static void WriteCrashLog(Exception? ex)
    {
        try
        {
            string dir = Kino.Core.KinoPaths.DataRoot;
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "crash.log"), $"[{DateTimeOffset.Now:O}] {ex}\n\n");
        }
        catch (Exception) { /* nothing more we can do */ }
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // A relative path (Kino.exe film.mkv in a terminal) made absolute here: a running Kino that takes it has another folder.
        string[] argv = LaunchOptions.ResolveMedia(Environment.GetCommandLineArgs().Skip(1).ToArray(), Environment.CurrentDirectory);
        var options = LaunchOptions.Parse(argv);

        // Already running with this profile (e.g. an invite link was clicked, or another file opened with Kino): hand over
        // and quit. Several files opened at once from Explorer start one Kino each: the first one claims the launch, the
        // others wait for its window and hand their files over (SingleInstance).
        if (SingleInstance.TryForward(options.Profile, argv))
        {
            Kino.Core.Log.Info("app", "already running with this profile: handed the command line over");
            Kino.Core.Log.Info("app", AppLog.CleanExit);
            Kino.Core.Log.Stop(TimeSpan.FromSeconds(1));
            Exit();
            return;
        }

        ProtocolRegistration.EnsureRegistered();
        try
        {
            _window = new MainWindow(options);
        }
        catch (Exception ex)
        {
            AppLog.Fatal("the window couldn't be created", ex);
            WriteCrashLog(ex);
            throw;
        }
        AppLog.InstallNativeCrashFilter(); // again: XAML may have set its own while starting
        _window.Activate();

        _instance = new SingleInstance(options.Profile);
        _instance.Listen(forwarded => _window.DispatcherQueue.TryEnqueue(() =>
        {
            Kino.Core.Log.Info("app", $"another launch handed over: {AppLog.Flags(forwarded)}");
            _window.OnForwardedLaunch(LaunchOptions.Parse(forwarded));
        }));
        _window.Closed += (_, _) =>
        {
            _instance.Dispose();
            Kino.Core.Log.Info("app", AppLog.CleanExit);
            Kino.Core.Log.Stop(TimeSpan.FromSeconds(1));
            Exit(); // the window has ended everything (MainWindow.Shutdown.cs); end the app too, not only the window
        };
    }
}
