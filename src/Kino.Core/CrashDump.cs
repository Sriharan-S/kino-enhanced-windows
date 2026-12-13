using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Kino.Core;

/// <summary>
/// Small minidumps for the log folder (0.6.1): a native crash (libmpv, a driver) that .NET's handlers never see, and a
/// UI thread that stopped answering. <c>MiniDumpWithIndirectlyReferencedMemory</c> with thread and module information:
/// the stacks and what they point at, not the whole memory (a few MB).
/// <para>
/// A process can't safely dump itself (Windows suspends its other threads, and one may hold a lock dbghelp needs), so
/// the dump is written by a second, short-lived Kino.exe (<see cref="HelperArguments"/>, <see cref="RunHelper"/>) that
/// reads the crashed or stuck process from outside, as Windows Error Reporting does.
/// </para>
/// </summary>
public static class CrashDump
{
    /// <summary>Normal, plus the memory the stacks point at, thread times and unloaded modules: small but enough for a stack.</summary>
    public const uint DumpType = MiniDumpWithIndirectlyReferencedMemory | MiniDumpWithThreadInfo | MiniDumpWithUnloadedModules | MiniDumpScanMemory;

    private const uint MiniDumpScanMemory = 0x10, MiniDumpWithIndirectlyReferencedMemory = 0x40, MiniDumpWithUnloadedModules = 0x20,
                       MiniDumpWithThreadInfo = 0x1000;

    /// <summary>The first argument that makes Kino.exe a dump writer instead of the app.</summary>
    public const string HelperFlag = "--kino-dump";

    /// <summary>The helper's arguments: the process, the faulting thread and its <c>EXCEPTION_POINTERS*</c> (0 for none), the file.</summary>
    public static string[] HelperArguments(int processId, uint threadId, IntPtr exceptionPointers, string path) =>
        [HelperFlag, processId.ToString(CultureInfo.InvariantCulture), threadId.ToString(CultureInfo.InvariantCulture),
         ((long)exceptionPointers).ToString(CultureInfo.InvariantCulture), path];

    /// <summary>
    /// The helper's work (Kino.exe started with <see cref="HelperArguments"/>): writes the dump; 0 if it did. Null when
    /// <paramref name="args"/> aren't the helper's (start the app as usual).
    /// </summary>
    public static int? RunHelper(string[] args)
    {
        if (args.Length != 5 || args[0] != HelperFlag) return null;
        if (!int.TryParse(args[1], CultureInfo.InvariantCulture, out int pid) || !uint.TryParse(args[2], CultureInfo.InvariantCulture, out uint tid)
            || !long.TryParse(args[3], CultureInfo.InvariantCulture, out long pointers))
            return 2;
        return Write(pid, args[4], tid, (IntPtr)pointers) ? 0 : 1;
    }

    /// <summary>
    /// Writes a dump of process <paramref name="processId"/> (another process: see the class) to <paramref name="path"/>.
    /// <paramref name="exceptionPointers"/>, an address in that process (from its exception filter) with the faulting
    /// <paramref name="threadId"/>, makes it the dump's exception. False if it couldn't; never throws.
    /// </summary>
    public static bool Write(int processId, string path, uint threadId = 0, IntPtr exceptionPointers = 0)
    {
        if (!OperatingSystem.IsWindows()) return false;
        return WriteWindows(processId, path, threadId, exceptionPointers);
    }

    /// <summary>
    /// Starts the helper (<paramref name="exe"/>, this Kino.exe) for this process and waits for it, at most
    /// <paramref name="timeout"/>. True if the dump is there.
    /// </summary>
    public static bool WriteWithHelper(string exe, string path, uint threadId, IntPtr exceptionPointers, TimeSpan timeout)
    {
        try
        {
            var psi = new ProcessStartInfo(exe, HelperArguments(Environment.ProcessId, threadId, exceptionPointers, path))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var helper = Process.Start(psi);
            if (helper is null) return false;
            if (!helper.WaitForExit(timeout)) return false;
            return helper.ExitCode == 0 && File.Exists(path);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    [SupportedOSPlatform("windows")]
    private static bool WriteWindows(int processId, string path, uint threadId, IntPtr exceptionPointers)
    {
        IntPtr process = OpenProcess(PROCESS_QUERY_INFORMATION | PROCESS_VM_READ | PROCESS_DUP_HANDLE, false, (uint)processId);
        if (process == IntPtr.Zero) return false;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            bool ok;
            using (var file = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            {
                IntPtr handle = file.SafeFileHandle.DangerousGetHandle();
                if (exceptionPointers != 0)
                {
                    var info = new MinidumpExceptionInformation { ThreadId = threadId, ExceptionPointers = exceptionPointers, ClientPointers = 1 };
                    ok = MiniDumpWriteDump(process, (uint)processId, handle, DumpType, ref info, 0, 0);
                }
                else ok = MiniDumpWriteDumpNoException(process, (uint)processId, handle, DumpType, 0, 0, 0);
            }
            if (!ok) File.Delete(path);
            return ok;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException
                                      or InvalidOperationException or ArgumentException)
        {
            return false;
        }
        finally { CloseHandle(process); }
    }

    private const uint PROCESS_QUERY_INFORMATION = 0x0400, PROCESS_VM_READ = 0x0010, PROCESS_DUP_HANDLE = 0x0040;

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct MinidumpExceptionInformation
    {
        public uint ThreadId;
        public IntPtr ExceptionPointers;
        public int ClientPointers;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("dbghelp.dll", EntryPoint = "MiniDumpWriteDump", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MiniDumpWriteDump(IntPtr process, uint processId, IntPtr file, uint dumpType,
        ref MinidumpExceptionInformation exception, IntPtr userStream, IntPtr callback);

    [DllImport("dbghelp.dll", EntryPoint = "MiniDumpWriteDump", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MiniDumpWriteDumpNoException(IntPtr process, uint processId, IntPtr file, uint dumpType,
        IntPtr exception, IntPtr userStream, IntPtr callback);
}
