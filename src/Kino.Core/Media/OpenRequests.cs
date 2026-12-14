namespace Kino.Core.Media;

/// <summary>What Kino does with a file or link opened from outside (Open with, the command line, another launch).</summary>
public enum OpenAction
{
    /// <summary>Alone or in the lobby: it replaces what plays alone and plays at once.</summary>
    PlayAlone,

    /// <summary>
    /// Alone: another file of the same Explorer selection (one Kino starts per selected file). Ignored, as a drop of
    /// several files plays only the first.
    /// </summary>
    Ignore,

    /// <summary>In a screen: opened as in-screen opening does (Open now, or only matched; or the notice).</summary>
    OpenInScreen,

    /// <summary>In a screen: another file of the same selection: added to the playlist (as a drop of several files is).</summary>
    AddToScreen,
}

/// <summary>
/// Files arriving from outside (0.7.1, docs §13.9). Selecting several files in Explorer and choosing Open with starts
/// Kino once per file, a moment apart; the copies after the first hand theirs to the first. Those arriving within
/// <see cref="Window"/> of the previous one are treated as one selection, as a drop of the same files is
/// (<see cref="DropPlan"/>): alone, the first plays and the rest are ignored; in a screen, the first opens and the rest
/// are added. "First" is the first to reach Kino; Explorer starts them in the order of the selection.
/// </summary>
public sealed class OpenRequests
{
    /// <summary>How close together files must arrive to count as one selection.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(2);

    private DateTimeOffset? _last;
    private int _ignored;

    /// <summary>How many files the current selection ignored (alone), for the notice.</summary>
    public int Ignored => _ignored;

    /// <summary>What to do with a file or link arriving at <paramref name="now"/>.</summary>
    public OpenAction Next(DateTimeOffset now, bool inScreen)
    {
        bool sameSelection = _last is { } last && now - last >= TimeSpan.Zero && now - last <= Window;
        _last = now; // a long selection keeps the window open file by file
        if (!sameSelection)
        {
            _ignored = 0;
            return inScreen ? OpenAction.OpenInScreen : OpenAction.PlayAlone;
        }
        if (inScreen) return OpenAction.AddToScreen;
        _ignored++;
        return OpenAction.Ignore;
    }

    /// <summary>The notice after files of one selection were ignored alone (each new count replaces the last).</summary>
    public const string IgnoredPrefix = "Kino plays one file at a time alone";

    /// <summary>The notice after files of one selection were ignored alone.</summary>
    public static string IgnoredText(int ignored, string playing) =>
        $"{IgnoredPrefix}: playing {playing}, {(ignored == 1 ? "1 other file" : $"{ignored} other files")} left out. " +
        "Make it a screen to play them as a playlist.";
}

/// <summary>What happens to a file or link opened while in a screen (docs §13.9, in-screen opening).</summary>
public enum InScreenOpen
{
    /// <summary>May add it: it is opened now (the theatre's <c>load</c>) or, if already on the playlist, only matched.</summary>
    OpenNow,

    /// <summary>May not add it, but it is this viewer's copy of an item on the playlist: matched.</summary>
    Matched,

    /// <summary>May not add it and it isn't on the playlist: the notice, with Play alone instead.</summary>
    CantAdd,
}

/// <summary>The in-screen rule for an opened file or link, and its notice.</summary>
public static class InScreenOpening
{
    /// <param name="isLocal">A file on this PC (a link needs <c>playlist.add_external</c>, a file <c>playlist.add</c>).</param>
    /// <param name="canAddLocal">The viewer has <c>playlist.add</c>.</param>
    /// <param name="canAddExternal">The viewer has <c>playlist.add_external</c>.</param>
    /// <param name="matchesItem">A file that matches an item already on the playlist (always false for links).</param>
    public static InScreenOpen Decide(bool isLocal, bool canAddLocal, bool canAddExternal, bool matchesItem)
    {
        if (isLocal ? canAddLocal : canAddExternal) return InScreenOpen.OpenNow;
        return isLocal && matchesItem ? InScreenOpen.Matched : InScreenOpen.CantAdd;
    }

    /// <summary>The notice when it can't be played for everyone.</summary>
    public static string CantAddText(string name, bool isLocal) =>
        $"{name} can't play for everyone: you can't add {(isLocal ? "files" : "links")} to this screen's playlist.";

    /// <summary>The notice's button: leaves the screen and plays it alone.</summary>
    public const string PlayAloneInstead = "Play alone instead";
}
