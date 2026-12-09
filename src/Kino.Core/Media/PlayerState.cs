namespace Kino.Core.Media;

/// <summary>What libmpv's properties say about the player (spec §15.3), kept apart from libmpv so it is unit tested.</summary>
public static class PlayerState
{
    /// <summary>
    /// The player can't play right now (C-12.9): it waits for its cache (<c>paused-for-cache</c>), is seeking
    /// (<c>seeking</c>), or should be playing but its core is idle (<c>core-idle</c> while not paused: restarting after a
    /// seek or a load). A pause, or the end of the file (keep-open holds the last frame), is never buffering: core-idle
    /// is true then too, and the sync engine must still hold or start the player itself.
    /// </summary>
    public static bool IsBuffering(bool pausedForCache, bool seeking, bool coreIdle, bool paused, bool eofReached) =>
        pausedForCache || seeking || (coreIdle && !paused && !eofReached);
}
