using System.Runtime.InteropServices;
using Kino.Core.Ui;

namespace Kino.Player;

/// <summary>
/// A native child window placed over a XAML element; libmpv renders video into it via the "wid" option.
/// Because it's a real HWND, XAML can't draw on top of it ("airspace"); overlays use windowed popups.
/// <para>
/// It has its own window class so it owns the mouse over the video: it answers hit tests as client area (a STATIC
/// control answers "transparent", which let the window underneath show a resize cursor), sets the cursor itself (an
/// arrow, or none while <see cref="CursorHidden"/>), and reports clicks and double-clicks.
/// </para>
/// </summary>
public sealed partial class VideoHost : IDisposable
{
    private const string ClassName = "KinoVideoHost";
    private static readonly WndProc Proc = StaticWndProc; // kept alive: native code calls it
    private static readonly Dictionary<IntPtr, VideoHost> Hosts = [];
    private static ushort _atom;

    private bool _swallowUp;
    private bool _cursorHidden;

    public IntPtr Hwnd { get; private set; }

    /// <summary>A left click on the video (button released), on the window's thread.</summary>
    public event Action? Clicked;

    /// <summary>A left double-click on the video. The first click of the pair is reported as <see cref="Clicked"/> first.</summary>
    public event Action? DoubleClicked;

    /// <summary>The mouse wheel over the video: the raw delta (120 per notch, positive away from the user).</summary>
    public event Action<int>? Wheel;

    public VideoHost(IntPtr parentHwnd)
    {
        IntPtr instance = GetModuleHandleW(null);
        if (_atom == 0)
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                style = CS_DBLCLKS,
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(Proc),
                hInstance = instance,
                hbrBackground = GetStockObject(BLACK_BRUSH),
                lpszClassName = ClassName,
            };
            _atom = RegisterClassExW(ref wc);
            if (_atom == 0) throw new InvalidOperationException($"RegisterClassEx failed: {Marshal.GetLastPInvokeError()}");
        }

        Hwnd = CreateWindowExW(
            0, ClassName, null,
            WS_CHILD | WS_VISIBLE | WS_CLIPSIBLINGS | WS_CLIPCHILDREN,
            0, 0, 1, 1, parentHwnd, IntPtr.Zero, instance, IntPtr.Zero);

        if (Hwnd == IntPtr.Zero)
            throw new InvalidOperationException($"CreateWindowEx failed: {Marshal.GetLastPInvokeError()}");
        Hosts[Hwnd] = this;
    }

    /// <summary>
    /// Hidden while XAML content (e.g. the lobby) must be visible in the same area: XAML can't draw over this window.
    /// Playback keeps running while hidden.
    /// </summary>
    public bool Visible
    {
        get => _visible;
        set
        {
            if (Hwnd == IntPtr.Zero || (_closing && value)) return; // closing: it stays hidden
            _visible = value;
            ShowWindow(Hwnd, value ? SW_SHOWNA : SW_HIDE);
        }
    }

    private bool _visible = true;

    /// <summary>No cursor over the video (fullscreen with the controls hidden). Takes effect at once, not on the next move.</summary>
    public bool CursorHidden
    {
        get => _cursorHidden;
        set
        {
            if (_cursorHidden == value) return;
            _cursorHidden = value;
            if (GetCursorPos(out var pt) && WindowFromPoint(pt) == Hwnd) ApplyCursor();
        }
    }

    private (int X, int Y, int Width, int Height)? _bounds;

    /// <summary>
    /// Position in physical pixels relative to the parent window's client area, above XAML's own window. Since 0.6.2 (the
    /// owner's fullscreen hitches on HDR) Windows is asked only when something changed: nothing when the place and size
    /// are the same and no sibling window is above it; the z-order only when one is (otherwise SWP_NOZORDER); never the old
    /// pixels copied to the new place (SWP_NOCOPYBITS: libmpv redraws the picture for the new size anyway, and a copied
    /// frame would smear). Returns true if it called Windows.
    /// </summary>
    public bool SetBounds(int x, int y, int width, int height)
    {
        if (Hwnd == IntPtr.Zero || _closing) return false;
        var bounds = (x, y, Math.Max(1, width), Math.Max(1, height));
        bool onTop = GetWindow(Hwnd, GW_HWNDPREV) == IntPtr.Zero; // no sibling above it
        bool show = _visible && !IsWindowVisible(Hwnd);
        if (!VideoPlacement.NeedsMove(_bounds, bounds, onTop, show)) return false;
        _bounds = bounds;
        SetWindowPos(Hwnd, HWND_TOP, bounds.Item1, bounds.Item2, bounds.Item3, bounds.Item4,
                     VideoPlacement.Flags(onTop, show));
        return true;
    }

    /// <summary>
    /// Windows that libmpv (or a driver) creates inside the host would take the mouse; disabled, they let it through to
    /// the host. Returns how many it disabled.
    /// </summary>
    public int ReleaseChildInput()
    {
        if (_closing) return 0;
        int n = 0;
        foreach (IntPtr child in OwnChildWindows())
        {
            if (!IsWindowEnabled(child)) continue;
            EnableWindow(child, false);
            n++;
        }
        return n;
    }

    /// <summary>
    /// The windows directly inside the host that belong to this process (libmpv's), and nothing else. With no host window,
    /// <c>FindWindowEx(NULL, …)</c> lists every top-level window on the desktop: 0.4.0 and earlier then disabled every
    /// other app's windows once the host was destroyed while the 200 ms tick still ran (clicks beeped, apps open at the
    /// time stayed frozen until restarted). Hence: a live host only, and each window's parent and process checked.
    /// </summary>
    private List<IntPtr> OwnChildWindows()
    {
        var found = new List<IntPtr>();
        IntPtr host = Hwnd;
        if (host == IntPtr.Zero || !IsWindow(host)) return found;
        uint self = (uint)Environment.ProcessId;
        for (IntPtr child = FindWindowExW(host, IntPtr.Zero, null, null); child != IntPtr.Zero;
             child = FindWindowExW(host, child, null, null))
        {
            if (GetAncestor(child, GA_PARENT) != host) continue;
            GetWindowThreadProcessId(child, out uint pid);
            if (pid != self) continue;
            found.Add(child);
        }
        return found;
    }

    private bool _closing;

    /// <summary>
    /// The first step of closing Kino, before libmpv ends: gives libmpv's windows their input back (a disabled window
    /// that outlives its process's UI answers every click with the error sound; <see cref="ReleaseChildInput"/> no
    /// longer runs after this) and hides the host, and with it everything libmpv drew, so nothing of the video can stay
    /// on screen whatever happens next.
    /// </summary>
    public void PrepareForShutdown()
    {
        _closing = true;
        if (Hwnd == IntPtr.Zero) return;
        foreach (IntPtr child in OwnChildWindows())
            if (!IsWindowEnabled(child)) EnableWindow(child, true);
        Visible = false;
    }

    /// <summary>Takes back the file drop registration (closing Kino), without destroying the window.</summary>
    public void RevokeFileDrops()
    {
        if (!_dropsRegistered || Hwnd == IntPtr.Zero) return;
        _dropsRegistered = false;
        FileDropTarget.Revoke(Hwnd);
    }

    private bool _dropsRegistered;

    /// <summary>
    /// Takes files dragged from Explorer over the video (C-13.6). <paramref name="enter"/> gets the paths and says
    /// whether a drop would do anything; <paramref name="leave"/> runs when the drag leaves or is refused;
    /// <paramref name="drop"/> gets the paths on a drop. All on this window's thread. False if OLE refused.
    /// </summary>
    public bool AcceptFileDrops(Func<IReadOnlyList<string>, bool> enter, Action leave, Action<IReadOnlyList<string>> drop)
    {
        if (_dropsRegistered) return true;
        _dropsRegistered = FileDropTarget.Register(Hwnd, new FileDropTarget(enter, leave, drop));
        return _dropsRegistered;
    }

    private void ApplyCursor() => SetCursor(_cursorHidden ? IntPtr.Zero : LoadCursorW(IntPtr.Zero, IDC_ARROW));

    private IntPtr OnMessage(uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case WM_SETCURSOR:
                ApplyCursor();
                return 1;
            case WM_LBUTTONUP:
                if (_swallowUp) _swallowUp = false; // the release that ends a double-click
                else Clicked?.Invoke();
                return 0;
            case WM_LBUTTONDBLCLK:
                _swallowUp = true;
                DoubleClicked?.Invoke();
                return 0;
            case WM_MOUSEWHEEL:
                Wheel?.Invoke((short)((long)wParam >> 16 & 0xFFFF));
                return 0;
        }
        return DefWindowProcW(Hwnd, msg, wParam, lParam);
    }

    /// <summary>
    /// Called by Windows. An exception must never leave it: one escaping a window procedure ends the process at once, with
    /// none of .NET's handlers (0.6.1); it is logged and the message handled as Windows would.
    /// </summary>
    private static IntPtr StaticWndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            return Hosts.TryGetValue(hwnd, out var host) ? host.OnMessage(msg, wParam, lParam) : DefWindowProcW(hwnd, msg, wParam, lParam);
        }
        catch (Exception e)
        {
            Kino.Core.Log.Exception("video", e, $"handling window message 0x{msg:X4} failed");
            return DefWindowProcW(hwnd, msg, wParam, lParam);
        }
    }

    public void Dispose()
    {
        if (Hwnd != IntPtr.Zero)
        {
            Hosts.Remove(Hwnd);
            RevokeFileDrops();
            DestroyWindow(Hwnd);
        }
        Hwnd = IntPtr.Zero;
    }

    private const uint WS_CHILD = 0x40000000, WS_VISIBLE = 0x10000000,
                       WS_CLIPSIBLINGS = 0x04000000, WS_CLIPCHILDREN = 0x02000000;
    private const uint CS_DBLCLKS = 0x0008;
    private const int BLACK_BRUSH = 4;
    private const uint WM_SETCURSOR = 0x0020, WM_LBUTTONUP = 0x0202, WM_LBUTTONDBLCLK = 0x0203, WM_MOUSEWHEEL = 0x020A;
    private const uint GW_HWNDPREV = 3;
    private static readonly IntPtr HWND_TOP = IntPtr.Zero;
    private static readonly IntPtr IDC_ARROW = 32512;
    private const int SW_HIDE = 0, SW_SHOWNA = 8;

    private delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize, style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW wc);

    [LibraryImport("user32.dll", EntryPoint = "DefWindowProcW")]
    private static partial IntPtr DefWindowProcW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleHandleW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr GetModuleHandleW(string? name);

    [LibraryImport("gdi32.dll")]
    private static partial IntPtr GetStockObject(int obj);

    [LibraryImport("user32.dll")]
    private static partial IntPtr SetCursor(IntPtr cursor);

    [LibraryImport("user32.dll", EntryPoint = "LoadCursorW")]
    private static partial IntPtr LoadCursorW(IntPtr instance, IntPtr name);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(out POINT pt);

    [LibraryImport("user32.dll")]
    private static partial IntPtr WindowFromPoint(POINT pt);

    [LibraryImport("user32.dll", EntryPoint = "FindWindowExW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr FindWindowExW(IntPtr parent, IntPtr after, string? className, string? windowName);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowEnabled(IntPtr hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindow(IntPtr hwnd);

    private const uint GA_PARENT = 1;

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetAncestor(IntPtr hwnd, uint flags);

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnableWindow(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool enable);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(IntPtr hwnd, int cmd);

    [LibraryImport("user32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr CreateWindowExW(uint exStyle, string className, string? windowName, uint style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetWindow(IntPtr hwnd, uint cmd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(IntPtr hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyWindow(IntPtr hwnd);
}
