using Kino.Core.Protocol;

namespace Kino.Core.Media;

/// <summary>What kind of item a playlist row is, for its icon.</summary>
public enum ItemKind { File, Link, YouTube }

/// <summary>
/// A playlist row's second line (owner relayout 2026-12-13): the kind (an icon), the length, and the state of your copy:
/// "Your copy" (mapped by name), "Your copy: other.mkv" (same length, another name), "Length differs: yours 1:58:02",
/// "Pick your copy" (no file yet), "Shared link", "Your link: name" (<see cref="LocalPrefs.OwnLink"/>), or
/// "YouTube". <see cref="Warn"/> rows need attention (no copy, or a length that differs) and are counted in the title.
/// </summary>
public sealed record PlaylistLine(ItemKind Kind, string Length, string State, bool Warn)
{
    public static PlaylistLine For(Item item, LocalFile? myFile, LocalPrefs.OwnLink? ownLink = null)
    {
        string length = item.Duration is double d ? Short(d) : "";
        if (item.IsYouTube) return new(ItemKind.YouTube, length, "YouTube", false);
        if (!item.IsLocal) return new(ItemKind.Link, length, ownLink is { } own ? $"Your link: {own.Name}" : "Shared link", false);
        if (myFile is null) return new(ItemKind.File, length, "Pick your copy", true);
        return MediaMatch.Compare(item, myFile) switch
        {
            MatchKind.Match => new(ItemKind.File, length, "Your copy", false),
            MatchKind.LikelyMatch => new(ItemKind.File, length, $"Your copy: {myFile.Name}", false),
            _ => new(ItemKind.File, length, $"Length differs: yours {(myFile.Duration is double m ? Short(m) : "unknown")}", true),
        };
    }

    /// <summary>"1:58:02" or "42:07": the playlist's length format.</summary>
    public static string Short(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, double.IsFinite(seconds) ? seconds : 0));
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
    }

    /// <summary>The whole line for a screen reader: "Link, 1:58:02, Your link: film.mp4".</summary>
    public string Spoken => string.Join(", ", new[] { Kind switch { ItemKind.YouTube => "YouTube video", ItemKind.Link => "Link", _ => "File" }, Length, State }.Where(s => s.Length > 0));
}
