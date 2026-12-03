using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Kino.Player;

/// <summary>OLE's drop target interface (oleidl.h).</summary>
[GeneratedComInterface]
[Guid("00000122-0000-0000-C000-000000000046")]
internal partial interface IDropTarget
{
    [PreserveSig] int DragEnter(IntPtr dataObject, uint keyState, POINTL pt, ref uint effect);
    [PreserveSig] int DragOver(uint keyState, POINTL pt, ref uint effect);
    [PreserveSig] int DragLeave();
    [PreserveSig] int Drop(IntPtr dataObject, uint keyState, POINTL pt, ref uint effect);
}

[StructLayout(LayoutKind.Sequential)]
internal struct POINTL { public int X, Y; }

/// <summary>
/// Files dragged from Explorer over the video window (C-13.6). XAML can't take drops over a native window, so the video
/// window registers its own OLE drop target. Callbacks run on the window's thread, inside OLE's drag loop: keep them
/// short (the drop handler should start its work and return).
/// </summary>
[GeneratedComClass]
internal sealed partial class FileDropTarget(
    Func<IReadOnlyList<string>, bool> enter, Action leave, Action<IReadOnlyList<string>> drop) : IDropTarget
{
    private const uint DROPEFFECT_NONE = 0, DROPEFFECT_COPY = 1;
    private const int S_OK = 0;
    private bool _accept;

    public int DragEnter(IntPtr dataObject, uint keyState, POINTL pt, ref uint effect)
    {
        try { _accept = enter(ReadFiles(dataObject)); }
        catch (Exception) { _accept = false; }
        effect = Effect(effect);
        return S_OK;
    }

    public int DragOver(uint keyState, POINTL pt, ref uint effect)
    {
        effect = Effect(effect);
        return S_OK;
    }

    public int DragLeave()
    {
        _accept = false;
        try { leave(); } catch (Exception) { }
        return S_OK;
    }

    public int Drop(IntPtr dataObject, uint keyState, POINTL pt, ref uint effect)
    {
        effect = Effect(effect);
        bool accept = _accept;
        _accept = false;
        try
        {
            if (accept) drop(ReadFiles(dataObject));
            else leave();
        }
        catch (Exception) { }
        return S_OK;
    }

    /// <summary>Copy (the files stay where they are), if the source allows it.</summary>
    private uint Effect(uint allowed) => _accept && (allowed & DROPEFFECT_COPY) != 0 ? DROPEFFECT_COPY : DROPEFFECT_NONE;

    // ---- Reading the file names (CF_HDROP) ----------------------------------------------------------------

    private const ushort CF_HDROP = 15;
    private const uint DVASPECT_CONTENT = 1, TYMED_HGLOBAL = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct FORMATETC { public ushort cfFormat; public IntPtr ptd; public uint dwAspect; public int lindex; public uint tymed; }

    [StructLayout(LayoutKind.Sequential)]
    private struct STGMEDIUM { public uint tymed; public IntPtr handle; public IntPtr pUnkForRelease; }

    /// <summary>The dropped paths, or none when the data isn't files (e.g. text or a link).</summary>
    private static unsafe List<string> ReadFiles(IntPtr dataObject)
    {
        var files = new List<string>();
        if (dataObject == IntPtr.Zero) return files;
        var format = new FORMATETC { cfFormat = CF_HDROP, dwAspect = DVASPECT_CONTENT, lindex = -1, tymed = TYMED_HGLOBAL };
        STGMEDIUM medium;
        // IDataObject::GetData is the fourth entry of its vtable (after QueryInterface, AddRef and Release).
        var getData = (delegate* unmanaged[Stdcall]<IntPtr, FORMATETC*, STGMEDIUM*, int>)(*(IntPtr**)dataObject)[3];
        if (getData(dataObject, &format, &medium) < 0) return files;
        try
        {
            uint count = DragQueryFileW(medium.handle, 0xFFFFFFFF, null, 0);
            for (uint i = 0; i < count; i++)
            {
                uint length = DragQueryFileW(medium.handle, i, null, 0);
                if (length == 0) continue;
                var buffer = new char[length + 1];
                fixed (char* b = buffer)
                {
                    uint got = DragQueryFileW(medium.handle, i, b, length + 1);
                    files.Add(new string(b, 0, (int)got));
                }
            }
        }
        finally { ReleaseStgMedium(&medium); }
        return files;
    }

    [LibraryImport("shell32.dll", EntryPoint = "DragQueryFileW")]
    private static unsafe partial uint DragQueryFileW(IntPtr drop, uint index, char* file, uint length);

    [LibraryImport("ole32.dll")]
    private static unsafe partial void ReleaseStgMedium(STGMEDIUM* medium);

    // ---- Registration -------------------------------------------------------------------------------------

    private static readonly StrategyBasedComWrappers Wrappers = new();

    /// <summary>Registers the target for a window of this thread. False if OLE refused (no drops there then).</summary>
    public static bool Register(IntPtr hwnd, FileDropTarget target)
    {
        IntPtr unknown = Wrappers.GetOrCreateComInterfaceForObject(target, CreateComInterfaceFlags.None);
        try
        {
            Guid iid = typeof(IDropTarget).GUID;
            if (Marshal.QueryInterface(unknown, in iid, out IntPtr drop) < 0) return false;
            try
            {
                int hr = RegisterDragDrop(hwnd, drop);
                if (hr == E_OUTOFMEMORY) // OLE isn't initialised on this thread yet (documented as E_OUTOFMEMORY)
                {
                    OleInitialize(IntPtr.Zero);
                    hr = RegisterDragDrop(hwnd, drop);
                }
                return hr >= 0; // OLE holds its own reference
            }
            finally { Marshal.Release(drop); }
        }
        finally { Marshal.Release(unknown); }
    }

    public static void Revoke(IntPtr hwnd) => RevokeDragDrop(hwnd);

    private const int E_OUTOFMEMORY = unchecked((int)0x8007000E);

    [LibraryImport("ole32.dll")]
    private static partial int RegisterDragDrop(IntPtr hwnd, IntPtr dropTarget);

    [LibraryImport("ole32.dll")]
    private static partial int RevokeDragDrop(IntPtr hwnd);

    [LibraryImport("ole32.dll")]
    private static partial int OleInitialize(IntPtr reserved);
}
