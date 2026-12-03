namespace Kino.Core.Media;

/// <summary>What dropping files on the window does (C-13.6).</summary>
public enum DropAction
{
    /// <summary>Nothing to drop: no media files.</summary>
    None,
    /// <summary>Outside a screen: play the first file here.</summary>
    PlayHere,
    /// <summary>One file while the current item has no copy here yet: it becomes your copy.</summary>
    UseAsCopy,
    /// <summary>Add the files to the playlist (files that match an item already on it are only matched).</summary>
    Add,
    /// <summary>No permission to add: offer the files for matching against the playlist.</summary>
    Match,
}

/// <summary>
/// The drop's action and the words shown while dragging (C-13.6: "a drop highlight says which will happen"). The same
/// rules for the video and for the rest of the window.
/// </summary>
public sealed record DropPlan(DropAction Action, string Caption)
{
    /// <param name="files">Media files in the drop (see <see cref="MediaPaths"/>).</param>
    /// <param name="firstName">The first file's name (in the order they'd be added).</param>
    /// <param name="inScreen">In a screen, rather than playing alone.</param>
    /// <param name="needsCopyOf">The current item's name when it's a local file with no copy matched here.</param>
    /// <param name="canAdd">May add to the playlist.</param>
    public static DropPlan For(int files, string? firstName, bool inScreen, string? needsCopyOf, bool canAdd)
    {
        if (files <= 0) return new(DropAction.None, "No video or audio files here");
        if (!inScreen) return new(DropAction.PlayHere, $"Play {firstName} here");
        if (files == 1 && needsCopyOf is not null) return new(DropAction.UseAsCopy, $"Use as your copy of {needsCopyOf}");
        if (canAdd) return new(DropAction.Add, files == 1 ? "Add to the playlist" : $"Add {files} files to the playlist");
        return new(DropAction.Match, files == 1 ? "Match with the playlist" : $"Match {files} files with the playlist");
    }

    /// <summary>
    /// The media files in a drop, in natural name order: files with a media extension, and those at the top level of a
    /// dropped folder (as "Add folder" does).
    /// </summary>
    public static List<string> MediaPaths(IEnumerable<string> paths)
    {
        var found = new List<string>();
        foreach (string p in paths)
        {
            if (Directory.Exists(p))
            {
                try { found.AddRange(Directory.EnumerateFiles(p).Where(IsMedia)); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            else if (IsMedia(p)) found.Add(p);
        }
        return found.Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(Path.GetFileName, MediaMatch.NaturalComparer)
            .ToList();
    }

    private static bool IsMedia(string path) => MediaMatch.MediaExtensions.Contains(Path.GetExtension(path));
}
