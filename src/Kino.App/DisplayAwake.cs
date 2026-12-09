using System.Runtime.InteropServices;

namespace Kino;

/// <summary>
/// Windows' "keep the display on" request (C-12.11): <c>SetThreadExecutionState</c> with ES_DISPLAY_REQUIRED and
/// ES_SYSTEM_REQUIRED while playing, ES_CONTINUOUS alone to release it. The request belongs to the calling thread, so it
/// is always made from the UI thread, which lives as long as the window.
/// </summary>
internal static class DisplayAwake
{
    private const uint EsContinuous = 0x80000000, EsSystemRequired = 0x00000001, EsDisplayRequired = 0x00000002;

    public static void Set(bool on) =>
        SetThreadExecutionState(on ? EsContinuous | EsSystemRequired | EsDisplayRequired : EsContinuous);

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);
}
