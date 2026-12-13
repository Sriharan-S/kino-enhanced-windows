namespace Kino.Core.Media;

/// <summary>
/// Which subtitle options apply right now (owner request 2026-12-13): the rest are disabled, not just ignored, with a
/// short reason under them. No subtitles shown: the look and timing are off (only the source applies). A picture track
/// (PGS, VobSub): its font, colour, outline and box can't change, but its size and position can (libmpv's
/// <c>sub-scale</c> and <c>sub-pos</c> scale and move picture subtitles too, checked offscreen with libmpv 0.42). YouTube:
/// the whole panel is off (its button is disabled), as before.
/// </summary>
public sealed record SubtitleOptions(bool Source, bool Timing, bool Text, bool Size, bool Position, string? Reason)
{
    public const string NoneReason = "Turn on subtitles to change their timing and look.";
    public const string PictureReason =
        "This subtitle track is made of pictures (as on Blu-ray and DVD), so its font, colour, outline and box can't change. Its size and position can.";
    public const string YouTubeReason = "YouTube videos show YouTube's own captions (Audio, Show YouTube's controls).";

    public static SubtitleOptions For(bool youTube, bool showing, bool picture)
    {
        if (youTube) return new(false, false, false, false, false, YouTubeReason);
        if (!showing) return new(true, false, false, false, false, NoneReason);
        if (picture) return new(true, true, false, true, true, PictureReason);
        return new(true, true, true, true, true, null);
    }
}
