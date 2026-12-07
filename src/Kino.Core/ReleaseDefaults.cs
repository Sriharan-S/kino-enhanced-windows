namespace Kino.Core;

/// <summary>
/// What is on before the viewer chooses (C-20.8). Releases show only the media, the controls and the interactions; the
/// diagnosis aids (the sync details over the video) are off until turned on in Picture and sound. The diagnostics log
/// (C-19.8) is recorded either way.
/// </summary>
public static class ReleaseDefaults
{
    /// <summary>Production defaults, from 0.2.0 (owner decision, 2026-12-07).</summary>
    public static bool Production { get; } = true;

    /// <summary>Sync details over the video when the viewer hasn't chosen.</summary>
    public static bool ShowSyncDetails => !Production;
}
