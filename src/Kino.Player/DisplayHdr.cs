using System.Runtime.InteropServices;
using Kino.Core;

namespace Kino.Player;

/// <summary>
/// Whether the display a window is on has Windows' HDR on (owner request 2026-12-13): DXGI's
/// <c>IDXGIOutput6::GetDesc1</c> for the output whose monitor is the window's, and its colour space
/// <c>DXGI_COLOR_SPACE_RGB_FULL_G2084_NONE_P2020</c> (what Windows uses with "Use HDR" on). Raw COM through the
/// vtables, so no extra package; any failure (no DXGI 1.6, a remote session) counts as "not HDR". A few milliseconds;
/// call it when the window changes monitor and now and then while an HDR video is loaded.
/// </summary>
public static unsafe partial class DisplayHdr
{
    private static readonly Guid IidFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");
    private static readonly Guid IidOutput6 = new("068346e8-aaec-4b84-add7-137f513f77a1");

    /// <summary>The monitor a window is mostly on (a handle to compare: it changes when the window moves to another display).</summary>
    public static IntPtr MonitorOf(IntPtr hwnd) => MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);

    /// <summary>The DXGI colour space of the output showing <paramref name="monitor"/>, or null when it can't be read.</summary>
    public static int? ColourSpaceOf(IntPtr monitor)
    {
        IntPtr factory = IntPtr.Zero;
        try
        {
            Guid iid = IidFactory1;
            if (CreateDXGIFactory1(&iid, &factory) < 0 || factory == IntPtr.Zero) return null;
            for (uint a = 0; ; a++)
            {
                IntPtr adapter;
                // IDXGIFactory1::EnumAdapters1 is slot 12.
                int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)VTable(factory, 12))(factory, a, &adapter);
                if (hr < 0) break; // DXGI_ERROR_NOT_FOUND: no more adapters
                try
                {
                    for (uint o = 0; ; o++)
                    {
                        IntPtr output;
                        // IDXGIAdapter::EnumOutputs is slot 7.
                        if (((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)VTable(adapter, 7))(adapter, o, &output) < 0) break;
                        try
                        {
                            if (Describe(output) is { } desc && desc.Monitor == monitor) return desc.ColorSpace;
                        }
                        finally { Release(output); }
                    }
                }
                finally { Release(adapter); }
            }
            return null;
        }
        catch (Exception e) when (e is SEHException or EntryPointNotFoundException or DllNotFoundException)
        {
            Diag.Add("hdr", $"display check failed: {e.Message}");
            return null;
        }
        finally
        {
            if (factory != IntPtr.Zero) Release(factory);
        }
    }

    /// <summary>
    /// For the log file (0.6.1): each graphics adapter (its name, vendor id and video memory) and the displays on it
    /// ("\\.\DISPLAY1 2560×1440 HDR on"). Empty if DXGI can't be asked.
    /// </summary>
    public static IReadOnlyList<string> Describe()
    {
        var lines = new List<string>();
        IntPtr factory = IntPtr.Zero;
        try
        {
            Guid iid = IidFactory1;
            if (CreateDXGIFactory1(&iid, &factory) < 0 || factory == IntPtr.Zero) return lines;
            for (uint a = 0; a < 16; a++)
            {
                IntPtr adapter;
                if (((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)VTable(factory, 12))(factory, a, &adapter) < 0) break;
                try
                {
                    AdapterDesc1 desc;
                    // IDXGIAdapter1::GetDesc1 is slot 10 (IUnknown 3, IDXGIObject 4, IDXGIAdapter 3).
                    string name = ((delegate* unmanaged[Stdcall]<IntPtr, AdapterDesc1*, int>)VTable(adapter, 10))(adapter, &desc) >= 0
                        ? $"{new string(desc.Description).TrimEnd('\0')} (vendor {desc.VendorId:x4}, device {desc.DeviceId:x4}, {(long)desc.DedicatedVideoMemory / (1024 * 1024)} MB{((desc.Flags & 2) != 0 ? ", software" : "")})"
                        : "an adapter that didn't describe itself";
                    var outputs = new List<string>();
                    for (uint o = 0; o < 16; o++)
                    {
                        IntPtr output;
                        if (((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)VTable(adapter, 7))(adapter, o, &output) < 0) break;
                        try
                        {
                            if (Describe(output) is { } d)
                                outputs.Add($"{new string(d.DeviceName).TrimEnd('\0')} {d.Right - d.Left}x{d.Bottom - d.Top} " +
                                            $"{(Kino.Core.Media.Hdr.IsHdrColourSpace(d.ColorSpace) ? "HDR on" : "SDR")} {d.BitsPerColor} bit");
                        }
                        finally { Release(output); }
                    }
                    lines.Add(outputs.Count == 0 ? name : $"{name}: {string.Join(", ", outputs)}");
                }
                finally { Release(adapter); }
            }
        }
        catch (Exception e) when (e is SEHException or EntryPointNotFoundException or DllNotFoundException)
        {
            lines.Add($"adapters couldn't be listed: {e.Message}");
        }
        finally
        {
            if (factory != IntPtr.Zero) Release(factory);
        }
        return lines;
    }

    /// <summary>DXGI_ADAPTER_DESC1.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct AdapterDesc1
    {
        public fixed char Description[128];
        public uint VendorId, DeviceId, SubSysId, Revision;
        public nuint DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public uint LuidLow;
        public int LuidHigh;
        public uint Flags;
    }

    /// <summary>The window's display has Windows' HDR on.</summary>
    public static bool IsOn(IntPtr hwnd) => ColourSpaceOf(MonitorOf(hwnd)) is int cs && Kino.Core.Media.Hdr.IsHdrColourSpace(cs);

    private static OutputDesc1? Describe(IntPtr output)
    {
        IntPtr output6;
        Guid iid = IidOutput6;
        // IUnknown::QueryInterface is slot 0.
        if (((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)VTable(output, 0))(output, &iid, &output6) < 0 || output6 == IntPtr.Zero)
            return null; // older Windows: no DXGI 1.6
        try
        {
            OutputDesc1 desc;
            // IDXGIOutput6::GetDesc1 is slot 27 (IUnknown 3, IDXGIObject 4, IDXGIOutput 12, IDXGIOutput1 4, 2 to 5 one each).
            return ((delegate* unmanaged[Stdcall]<IntPtr, OutputDesc1*, int>)VTable(output6, 27))(output6, &desc) < 0 ? null : desc;
        }
        finally { Release(output6); }
    }

    private static IntPtr VTable(IntPtr com, int slot) => (*(IntPtr**)com)[slot];

    private static void Release(IntPtr com) => ((delegate* unmanaged[Stdcall]<IntPtr, uint>)VTable(com, 2))(com);

    /// <summary>DXGI_OUTPUT_DESC1.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct OutputDesc1
    {
        public fixed char DeviceName[32];
        public int Left, Top, Right, Bottom;
        public int AttachedToDesktop;
        public int Rotation;
        public IntPtr Monitor;
        public uint BitsPerColor;
        public int ColorSpace;
        public fixed float Primaries[8]; // red, green, blue, white point (x, y each)
        public float MinLuminance, MaxLuminance, MaxFullFrameLuminance;
    }

    private const uint MONITOR_DEFAULTTONEAREST = 2;

    [LibraryImport("dxgi.dll")]
    private static partial int CreateDXGIFactory1(Guid* riid, IntPtr* factory);

    [LibraryImport("user32.dll")]
    private static partial IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
}
