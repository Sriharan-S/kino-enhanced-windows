namespace Kino.Core.Media;

/// <summary>
/// A subtitle file that comes with the video (C-17.2, the web's and Android's rule): named after it, optionally with a
/// language (<c>Film.srt</c>, <c>Film.en.srt</c>, <c>Film.pt-br.ass</c> for <c>Film.mkv</c>). It is offered as "Next to
/// the video: {name}" and never turned on by itself (libmpv's own <c>sub-auto</c> is off).
/// </summary>
public static class SubtitleFiles
{
    private static readonly System.Text.RegularExpressions.Regex Language = new(@"\.[a-z]{2,3}(-[a-z]{2})?$");

    /// <summary>The subtitle file belongs to the video: the same name, or the same name and a language code.</summary>
    public static bool MatchesVideo(string subName, string videoName)
    {
        string sub = Base(subName), video = Base(videoName);
        return sub == video || Language.Replace(sub, "") == video;
    }

    /// <summary>
    /// The subtitle file next to <paramref name="videoPath"/> among <paramref name="files"/> (the paths in its folder), or
    /// null: an exact name first, else the first with a language code (by name).
    /// </summary>
    public static string? NextTo(string videoPath, IEnumerable<string> files)
    {
        string video = Path.GetFileName(videoPath);
        var subs = files
            .Where(f => ScreenSession.SubtitleFormatOf(f) is not null && MatchesVideo(Path.GetFileName(f), video))
            .OrderBy(f => Base(Path.GetFileName(f)) == Base(video) ? 0 : 1)
            .ThenBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
            .ToList();
        return subs.FirstOrDefault();
    }

    /// <summary>Looks in the video's own folder (top level only); null if there is none or the folder can't be read.</summary>
    public static string? FindNextTo(string videoPath)
    {
        try
        {
            string? dir = Path.GetDirectoryName(videoPath);
            return dir is null || !Directory.Exists(dir) ? null : NextTo(videoPath, Directory.EnumerateFiles(dir));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static string Base(string name) => Path.GetFileNameWithoutExtension(name).ToLowerInvariant();
}
