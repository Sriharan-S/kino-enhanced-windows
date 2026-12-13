using System.Globalization;
using Kino.Core.Protocol;

namespace Kino.Core.Media;

/// <summary>Where the quality cap came from: the screen's setting, the viewer's own choice, or Auto (this display).</summary>
public enum QualitySource { Screen, ScreenAuto, Own, OwnAuto }

/// <summary>
/// YouTube quality (feature <c>youtube.quality</c>, docs §6.3 and §15.6, Reference §3.5): the screen's cap, each viewer's
/// own choice (kept on the device as <c>youtubeQuality</c>: <c>screen</c>, <c>auto</c> or a height), Auto's height from the
/// display, and the texts of the Picture panel, the player bar's tooltip and the settings.
/// </summary>
public static class YouTubeQuality
{
    /// <summary>The heights the screen setting offers, lowest first.</summary>
    public static readonly int[] Steps = [144, 240, 360, 480, 720, 1080, 1440, 2160, 4320];

    /// <summary>The screen's default, and what a theatre without <c>youtube.quality</c> means.</summary>
    public const int DefaultHeight = 1080;

    /// <summary>The device preference's values (prefs key <c>youtubeQuality</c>).</summary>
    public const string ScreenPref = "screen", AutoPref = "auto";

    /// <summary>A display's height rounded up to the next step (Auto): 1600 → 2160; past 4320, 4320; unknown → 1080.</summary>
    public static int RoundUp(int displayHeight)
    {
        if (displayHeight <= 0) return DefaultHeight;
        foreach (int s in Steps) if (s >= displayHeight) return s;
        return Steps[^1];
    }

    /// <summary>A stored preference read back: "screen" (also for anything unreadable), "auto", or a positive height.</summary>
    public static string NormalisePref(string? pref) =>
        pref == AutoPref ? AutoPref
        : int.TryParse(pref, NumberStyles.None, CultureInfo.InvariantCulture, out int h) && h > 0 && h <= 10000 ? h.ToString(CultureInfo.InvariantCulture)
        : ScreenPref;

    /// <summary>
    /// The cap to play with: the viewer's own height, or Auto (the display's height rounded up), or the screen's setting
    /// (Auto the same way; a theatre without the feature: 1080).
    /// </summary>
    public static (int Cap, QualitySource Source) Cap(string? pref, YouTubeQualityValue? screen, int displayHeight)
    {
        pref = NormalisePref(pref);
        if (pref == AutoPref) return (RoundUp(displayHeight), QualitySource.OwnAuto);
        if (pref != ScreenPref) return (int.Parse(pref, CultureInfo.InvariantCulture), QualitySource.Own);
        if (screen is { IsAuto: true }) return (RoundUp(displayHeight), QualitySource.ScreenAuto);
        return (screen is { Height: > 0 } s ? s.Height : DefaultHeight, QualitySource.Screen);
    }

    /// <summary>"1080p", "2160p (4K)", "4320p (8K)".</summary>
    public static string HeightLabel(int h) => h switch
    {
        2160 => "2160p (4K)",
        4320 => "4320p (8K)",
        _ => $"{h.ToString(CultureInfo.InvariantCulture)}p",
    };

    /// <summary>
    /// What plays, for the Picture panel and the player bar's tooltip: "Quality: 1080p (screen default)", "Quality: 720p
    /// (your choice)", "Quality: 720p (the highest this video has)", "Quality: Auto (1440p)".
    /// </summary>
    public static string Status(int playing, int cap, QualitySource source, int? highest)
    {
        string h = HeightLabel(playing);
        if (source is QualitySource.ScreenAuto or QualitySource.OwnAuto) return $"Quality: Auto ({h})";
        if (highest is int top && playing == top && top < cap) return $"Quality: {h} (the highest this video has)";
        if (playing > cap) return $"Quality: {h} (the lowest this video has)";
        return source == QualitySource.Own ? $"Quality: {h} (your choice)" : $"Quality: {h} (screen default)";
    }

    /// <summary>One entry of the Picture panel's Quality list: its words and the preference it stores.</summary>
    public sealed record Option(string Label, string Pref);

    /// <summary>
    /// The Picture panel's Quality list during a YouTube item: "Screen default (1080p)" (or "(Auto)"), "Auto (this device
    /// decides)", then every height the video has, highest first.
    /// </summary>
    public static IReadOnlyList<Option> Options(YouTubeQualityValue? screen, IEnumerable<int> heights)
    {
        string screenLabel = screen is { IsAuto: true } ? "Screen default (Auto)" : $"Screen default ({HeightLabel(screen is { Height: > 0 } s ? s.Height : DefaultHeight)})";
        var list = new List<Option> { new(screenLabel, ScreenPref), new("Auto (this device decides)", AutoPref) };
        foreach (int h in heights.Where(h => h > 0).Distinct().OrderByDescending(h => h))
            list.Add(new Option(HeightLabel(h), h.ToString(CultureInfo.InvariantCulture)));
        return list;
    }

    /// <summary>The screen settings' list: "Auto", "144p" … "1080p", "1440p", "2160p (4K)", "4320p (8K)" (index 0 is Auto).</summary>
    public static IReadOnlyList<(string Label, YouTubeQualityValue Value)> SettingOptions { get; } =
        [("Auto", YouTubeQualityValue.Auto), .. Steps.Select(h => (HeightLabel(h), new YouTubeQualityValue(h)))];

    /// <summary>The screen settings' entry for a value (the closest step for one that isn't in the list).</summary>
    public static int SettingIndex(YouTubeQualityValue? value)
    {
        if (value is not { } v) return Array.IndexOf(Steps, DefaultHeight) + 1;
        if (v.IsAuto) return 0;
        int best = 0;
        for (int i = 0; i < Steps.Length; i++) if (Math.Abs(Steps[i] - v.Height) < Math.Abs(Steps[best] - v.Height)) best = i;
        return best + 1;
    }
}
