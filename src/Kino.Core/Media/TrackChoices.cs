namespace Kino.Core.Media;

/// <summary>
/// The Audio and Subtitles panels' lists of choices (0.6.2, the owner's 0.6.1 logs). Before, each opening rebuilt a
/// list that ticked nothing and then, a moment later, picked the track already playing again by itself (libmpv switched
/// the sound or reloaded a subtitle file for nothing). Now the tick comes from what plays, a pick that is already playing
/// does nothing, and the list is built again only when its options or the one playing changed.
/// </summary>
public static class TrackChoices
{
    /// <summary>The audio track ticked: the one libmpv plays (-1 when none is, e.g. a file without sound).</summary>
    public static int AudioIndex(IReadOnlyList<MediaTrack> audioTracks)
    {
        for (int i = 0; i < audioTracks.Count; i++)
            if (audioTracks[i].Selected) return i;
        return -1;
    }

    /// <summary>
    /// The choice ticked among <paramref name="options"/>: the one chosen on this PC if it is still offered, else the one
    /// the player shows by itself (<paramref name="shownByPlayer"/>), else <paramref name="fallback"/> (Off for subtitles).
    /// </summary>
    public static int Current<T>(IReadOnlyList<T> options, T? chosen, Func<T, bool> shownByPlayer, int fallback = 0) where T : class
    {
        if (chosen is not null)
            for (int i = 0; i < options.Count; i++)
                if (EqualityComparer<T>.Default.Equals(options[i], chosen)) return i;
        for (int i = 0; i < options.Count; i++)
            if (shownByPlayer(options[i])) return i;
        return options.Count == 0 ? -1 : Math.Clamp(fallback, -1, options.Count - 1);
    }

    /// <summary>A click on option <paramref name="picked"/> does something only if it is one of the options and not the one playing.</summary>
    public static bool ShouldApply(int picked, int current, int count) => picked >= 0 && picked < count && picked != current;

    /// <summary>The list's options as one text, to tell whether they changed.</summary>
    public static string Signature(IEnumerable<string> options) => string.Join("\u001e", options);

    /// <summary>
    /// What to do to a list showing <paramref name="shownOptions"/> (<see cref="Signature"/>; null: nothing built yet) with
    /// <paramref name="shownCurrent"/> ticked, to show <paramref name="options"/> with <paramref name="current"/> ticked:
    /// nothing, move the tick (the buttons stay, and so does the keyboard focus), or build it again (the options changed).
    /// </summary>
    public static ListUpdate Update(string? shownOptions, int shownCurrent, string options, int current) =>
        shownOptions != options ? ListUpdate.Rebuild : shownCurrent != current ? ListUpdate.Tick : ListUpdate.Nothing;

    /// <summary>A track for the log: "audio track 2 (eng)" — its number and language, never its title (it can be a name).</summary>
    public static string LogName(MediaTrack track) =>
        $"{track.Type} track {track.Id}{(string.IsNullOrWhiteSpace(track.Lang) ? "" : $" ({track.Lang})")}";
}

/// <summary>How a choice list changes (<see cref="TrackChoices.Update"/>).</summary>
public enum ListUpdate { Nothing, Tick, Rebuild }
