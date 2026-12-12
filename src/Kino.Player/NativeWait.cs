using System.Runtime.InteropServices;

namespace Kino.Player;

/// <summary>
/// Waiting on the UI thread for another thread that may need it. libmpv's video thread owns a window inside the video
/// host (a window of the UI thread); while it destroys that window Windows sends the UI thread messages and waits for the
/// answers (cross-thread <c>SendMessage</c>: parent notifications, focus and activation). A UI thread blocked in a plain
/// wait never answers, so both wait for ever. This wait answers those sent messages, and only those: no input, no
/// posted messages, no XAML work runs inside it.
/// </summary>
public static partial class NativeWait
{
    /// <summary>Waits up to <paramref name="timeout"/> for <paramref name="done"/>, answering sent messages meanwhile. True if it was set.</summary>
    public static bool PumpingSentMessages(WaitHandle done, TimeSpan timeout)
    {
        long end = Environment.TickCount64 + (long)Math.Max(0, timeout.TotalMilliseconds);
        bool added = false;
        var safe = done.SafeWaitHandle;
        try
        {
            safe.DangerousAddRef(ref added);
            IntPtr[] handles = [safe.DangerousGetHandle()];
            while (true)
            {
                PeekMessageW(out _, IntPtr.Zero, 0, 0, PM_NOREMOVE | PM_QS_SENDMESSAGE); // answers what was sent so far
                long left = end - Environment.TickCount64;
                if (left <= 0) return done.WaitOne(0);
                uint r = MsgWaitForMultipleObjectsEx(1, handles, (uint)left, QS_SENDMESSAGE, 0);
                if (r == WAIT_OBJECT_0) return true;
                if (r == WAIT_OBJECT_0 + 1) continue; // a sent message: answered at the top of the loop
                if (r == WAIT_TIMEOUT) return done.WaitOne(0);
                return done.WaitOne(TimeSpan.FromMilliseconds(Math.Max(0, end - Environment.TickCount64))); // the wait failed: plain wait
            }
        }
        finally
        {
            if (added) safe.DangerousRelease();
        }
    }

    private const uint QS_SENDMESSAGE = 0x0040;
    private const uint PM_NOREMOVE = 0x0000, PM_QS_SENDMESSAGE = QS_SENDMESSAGE << 16;
    private const uint WAIT_OBJECT_0 = 0, WAIT_TIMEOUT = 0x102;

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam, lParam;
        public uint time;
        public int x, y;
        public uint lPrivate;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PeekMessageW(out MSG msg, IntPtr hwnd, uint filterMin, uint filterMax, uint remove);

    [LibraryImport("user32.dll")]
    private static partial uint MsgWaitForMultipleObjectsEx(uint count, IntPtr[] handles, uint milliseconds, uint wakeMask, uint flags);
}
