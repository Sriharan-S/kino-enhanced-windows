namespace Kino.Core;

/// <summary>
/// What is on before the viewer chooses (C-20.8). For the final production release only the media, the controls and
/// the interactions are on; the diagnosis aids (the sync details over the video) are off until turned on in settings.
/// Until then they stay on, for testing. The diagnostics log (C-19.8) is recorded either way.
/// </summary>
public static class ReleaseDefaults
{
    /// <summary>Set to true for the final production release (owner decision, 2026-12-03).</summary>
    public static bool Production { get; } = false;

    /// <summary>Sync details over the video when the viewer hasn't chosen.</summary>
    public static bool ShowSyncDetails => !Production;
}
