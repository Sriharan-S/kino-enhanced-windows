using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Kino.Core;

namespace Kino;

/// <summary>
/// The log file's app side (0.6.1, <see cref="Log"/>): where it goes, the first lines of a run, crash handlers (.NET,
/// XAML, unobserved tasks, and native crashes through an unhandled-exception filter with a minidump), a watchdog for a
/// UI thread that stops answering (a line and one dump), and what the last run left behind. Nothing here is shown in the
/// UI; "Save diagnostics" names the file.
/// </summary>
internal static class AppLog
{
    /// <summary>
    /// The folder: %LOCALAPPDATA%\Kino\Logs (portable: Data\Logs next to Kino.exe) for the default profile, a sub-folder
    /// per other profile (two profiles can run at once, each keeping its own last runs).
    /// </summary>
    public static string FolderFor(string profile) =>
        profile == "default" ? KinoPaths.For("Logs") : KinoPaths.For("Logs", Sanitise(profile));

    private static string Sanitise(string profile) =>
        string.Concat(profile.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_')) is { Length: > 0 } s ? s[..Math.Min(40, s.Length)] : "profile";

    /// <summary>The line every clean exit ends with, so the next run can tell a crash or a kill from a normal close.</summary>
    public const string CleanExit = "exit: done";

    private static string? _folder;

    /// <summary>A path as the owner would type it: "%LOCALAPPDATA%\Kino\Logs\…" (no user name in it).</summary>
    public static string Display(string path)
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return local.Length > 0 && path.StartsWith(local, StringComparison.OrdinalIgnoreCase) ? "%LOCALAPPDATA%" + path[local.Length..] : path;
    }

    /// <summary>Starts the log for this run and writes what the run is (from the command line; the window adds the rest).</summary>
    public static void Start(string[] argv)
    {
        string profile = ProfileOf(argv);
        _folder = FolderFor(profile);
        string? previous = PreviousLog(_folder);
        string? path = Log.Start(_folder);
        if (path is null) return;
        Log.Info("app", $"Kino for Windows {Updates.CurrentVersion} ({RuntimeInformation.ProcessArchitecture}{(KinoPaths.IsPortable ? ", portable" : "")}) pid {Environment.ProcessId}");
        Log.Info("app", $"Windows {Environment.OSVersion.Version} ({RuntimeInformation.OSDescription}), .NET {Environment.Version}, " +
                        $"{Environment.ProcessorCount} CPUs, {GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024 * 1024)} MB memory");
        Log.Info("app", $"profile {profile}; command line: {Flags(argv)}");
        if (previous is not null) _ = Task.Run(() => CheckPreviousRun(previous));
    }

    /// <summary>The profile from --profile (as LaunchOptions reads it), else "default".</summary>
    private static string ProfileOf(string[] argv)
    {
        int i = Array.IndexOf(argv, "--profile");
        return i >= 0 && i + 1 < argv.Length ? argv[i + 1] : "default";
    }

    /// <summary>
    /// The flags given, without their values (a code, a name, a path), except the profile; a media argument is only its
    /// kind and an invite link only "an invite link".
    /// </summary>
    internal static string Flags(string[] argv)
    {
        var parts = new List<string>();
        for (int i = 0; i < argv.Length; i++)
        {
            string a = argv[i];
            if (a == "--profile" && i + 1 < argv.Length) { parts.Add($"--profile {argv[++i]}"); continue; }
            if (a.StartsWith("--", StringComparison.Ordinal))
            {
                parts.Add(a);
                if (a is not ("--autoplay" or "--sub-share") && i + 1 < argv.Length && !argv[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    parts.Add("…");
                    i++;
                }
                continue;
            }
            parts.Add(InviteLink.TryParse(a) is not null ? "(an invite link)" : $"({LogText.Url(a)})");
        }
        return parts.Count == 0 ? "(none)" : string.Join(" ", parts);
    }

    private static string? PreviousLog(string folder)
    {
        try
        {
            return Directory.Exists(folder)
                ? new DirectoryInfo(folder).GetFiles("kino-*.log").OrderByDescending(f => f.Name, StringComparer.Ordinal).FirstOrDefault()?.FullName
                : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// The last run didn't end with <see cref="CleanExit"/>: it crashed, hung or was ended from outside. Its last lines
    /// are copied here, and Windows' own record of a Kino crash since then (Application Error, .NET Runtime, Application
    /// Hang: the faulting module and code), so one file tells the story.
    /// </summary>
    private static void CheckPreviousRun(string path)
    {
        try
        {
            string[] tail;
            using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var r = new StreamReader(f))
                tail = r.ReadToEnd().Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).TakeLast(8).ToArray();
            if (tail.Length == 0 || tail.Any(l => l.EndsWith(CleanExit, StringComparison.Ordinal))) return;
            Log.Warn("app", $"the last run ({Path.GetFileName(path)}) didn't close normally; its last lines:\n{string.Join("\n", tail)}");
            var since = File.GetCreationTimeUtc(path);
            foreach (var e in WindowsCrashEvents(since)) Log.Warn("app", $"Windows recorded: {e}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Windows' Application log entries about Kino.exe since <paramref name="sinceUtc"/> (wevtutil; best effort, 5 s).</summary>
    private static IEnumerable<string> WindowsCrashEvents(DateTime sinceUtc)
    {
        long ms = Math.Clamp((long)(DateTime.UtcNow - sinceUtc).TotalMilliseconds + 60_000, 60_000, 7L * 24 * 3600 * 1000);
        string query = $"*[System[(EventID=1000 or EventID=1002 or EventID=1026) and TimeCreated[timediff(@SystemTime) <= {ms}]]]";
        var psi = new ProcessStartInfo("wevtutil.exe", ["qe", "Application", $"/q:{query}", "/c:20", "/rd:true", "/f:text"])
        {
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        string text;
        try
        {
            using var p = Process.Start(psi);
            if (p is null) yield break;
            var read = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(5000)) { try { p.Kill(); } catch (InvalidOperationException) { } yield break; }
            text = read.Result;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { yield break; }
        foreach (var ev in text.Split("Event[", StringSplitOptions.RemoveEmptyEntries))
        {
            if (!ev.Contains("Kino.exe", StringComparison.OrdinalIgnoreCase)) continue;
            int at = ev.IndexOf("Description:", StringComparison.Ordinal);
            string desc = at >= 0 ? ev[(at + 12)..] : ev;
            var lines = desc.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Take(14);
            string date = ev.Split('\n').FirstOrDefault(l => l.TrimStart().StartsWith("Date:", StringComparison.Ordinal))?.Trim() ?? "";
            yield return $"{date}\n{string.Join("\n", lines)}";
        }
    }

    // ---- Crashes ------------------------------------------------------------------------------------------

    /// <summary>.NET's last word: written and flushed before the process goes.</summary>
    public static void Fatal(string where, Exception? e)
    {
        Log.Fatal("crash", $"{where}: {(e is null ? "(no exception object)" : LogText.Exception(e))}");
    }

    private static IntPtr _previousFilter;
    private static int _inFilter;
    private static bool _filterSet;

    /// <summary>
    /// Native crashes (an access violation in libmpv or a driver) never reach .NET's handlers: Windows' unhandled-exception
    /// filter gets them. Kino's writes a line and a small dump, then hands over to the filter that was there before
    /// (.NET's, then Windows Error Reporting). Set again after XAML starts, in case it replaced it.
    /// </summary>
    public static unsafe void InstallNativeCrashFilter()
    {
        if (!OperatingSystem.IsWindows()) return;
        var mine = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int>)&OnNativeCrash;
        IntPtr previous = SetUnhandledExceptionFilter(mine);
        if (previous != mine) _previousFilter = previous;
        if (!_filterSet) Log.Info("app", "native crash filter set");
        _filterSet = true;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static unsafe int OnNativeCrash(IntPtr exceptionPointers)
    {
        if (Interlocked.Exchange(ref _inFilter, 1) == 0)
        {
            try
            {
                var pointers = (ExceptionPointers*)exceptionPointers;
                uint code = pointers is null || pointers->Record is null ? 0 : pointers->Record->Code;
                IntPtr address = pointers is null || pointers->Record is null ? 0 : pointers->Record->Address;
                string where = ModuleAt(address);
                string dump = _folder is null || Log.FilePath is null ? "" : Path.Combine(_folder, LogFiles.DumpNameFor(Log.FilePath, "crash"));
                Log.Fatal("crash", $"native crash 0x{code:X8} at {where} on thread {Environment.CurrentManagedThreadId}; writing {Path.GetFileName(dump)}");
                bool ok = dump.Length > 0 && Environment.ProcessPath is { } exe
                    && CrashDump.WriteWithHelper(exe, dump, GetCurrentThreadId(), exceptionPointers, TimeSpan.FromSeconds(20));
                Log.Fatal("crash", ok ? "dump written" : "the dump couldn't be written");
            }
            catch (Exception) { /* nothing more can be done here */ }
        }
        IntPtr previous = _previousFilter;
        if (previous != 0) return ((delegate* unmanaged[Stdcall]<IntPtr, int>)previous)(exceptionPointers);
        return 0; // EXCEPTION_CONTINUE_SEARCH: Windows Error Reporting as usual
    }

    /// <summary>"libmpv-2.dll+0x1a2b3c" for an address, or the raw address if no module holds it.</summary>
    private static string ModuleAt(IntPtr address)
    {
        if (address == 0) return "an unknown address";
        if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT, address, out IntPtr module) || module == 0)
            return $"0x{address:X}";
        var name = new char[260];
        uint n = GetModuleFileNameW(module, name, (uint)name.Length);
        string file = n > 0 ? Path.GetFileName(new string(name, 0, (int)n)) : "a module";
        return $"{file}+0x{(long)address - (long)module:X}";
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct ExceptionPointers
    {
        public ExceptionRecord* Record;
        public IntPtr Context;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExceptionRecord
    {
        public uint Code;
        public uint Flags;
        public IntPtr Next;
        public IntPtr Address;
    }

    private const uint GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT = 0x2, GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS = 0x4;

    [DllImport("kernel32.dll")]
    private static extern IntPtr SetUnhandledExceptionFilter(IntPtr filter);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetModuleHandleExW(uint flags, IntPtr address, out IntPtr module);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetModuleFileNameW(IntPtr module, [Out] char[] name, uint size);

    // ---- The UI thread watchdog ----------------------------------------------------------------------------

    /// <summary>The UI thread is called unresponsive after this long without answering.</summary>
    public static readonly TimeSpan HangAfter = TimeSpan.FromSeconds(8);

    private static long _beatAt;
    private static bool _hangDumped;

    /// <summary>
    /// Every second a heartbeat is posted to the UI thread. If it hasn't run for <see cref="HangAfter"/>, a line says so (and
    /// again every 10 s while it lasts); the first time in a run, a dump shows where it's stuck. A line when it answers again.
    /// </summary>
    public static void WatchUiThread(Microsoft.UI.Dispatching.DispatcherQueue ui, Func<bool> closing)
    {
        Volatile.Write(ref _beatAt, Environment.TickCount64);
        var thread = new Thread(() =>
        {
            bool hung = false;
            long lastReport = 0;
            long loopAt = Environment.TickCount64;
            while (!closing())
            {
                Thread.Sleep(1000);
                long woke = Environment.TickCount64;
                if (woke - loopAt > 5000) Volatile.Write(ref _beatAt, woke); // the PC slept (or this thread was held): not a hang
                loopAt = woke;
                ui.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.High, () => Volatile.Write(ref _beatAt, Environment.TickCount64));
                long now = Environment.TickCount64, since = now - Volatile.Read(ref _beatAt);
                if (since >= HangAfter.TotalMilliseconds)
                {
                    if (!hung || now - lastReport >= 10_000)
                    {
                        Log.Error("hang", $"the UI thread hasn't answered for {since / 1000} s");
                        lastReport = now;
                    }
                    if (!hung && !_hangDumped && _folder is not null && Log.FilePath is { } logPath)
                    {
                        _hangDumped = true;
                        string dump = Path.Combine(_folder, LogFiles.DumpNameFor(logPath, "hang"));
                        bool ok = Environment.ProcessPath is { } exe && CrashDump.WriteWithHelper(exe, dump, 0, 0, TimeSpan.FromSeconds(30));
                        Log.Error("hang", ok ? $"wrote {Path.GetFileName(dump)}" : "the hang dump couldn't be written");
                    }
                    hung = true;
                }
                else if (hung)
                {
                    hung = false;
                    Log.Warn("hang", "the UI thread answers again");
                }
            }
        })
        { IsBackground = true, Name = "kino-watchdog", Priority = ThreadPriority.AboveNormal };
        thread.Start();
    }
}
