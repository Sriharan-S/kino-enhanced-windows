using System.Globalization;

namespace Kino.Core.Media;

/// <summary>Local-only subtitle look (spec §17.4). Applied to libmpv's <c>sub-*</c> properties.</summary>
public sealed record SubtitleStyle
{
    public string Font { get; init; } = "Segoe UI";

    /// <summary>libmpv's <c>sub-font-size</c> (scaled to a 720-line video). 20–90.</summary>
    public double Size { get; init; } = DefaultSize;

    public const double DefaultSize = 46;

    /// <summary>"#RRGGBB".</summary>
    public string Colour { get; init; } = "#FFFFFF";
    public string OutlineColour { get; init; } = "#000000";

    /// <summary>Outline width, 0–8.</summary>
    public double Outline { get; init; } = 3;

    /// <summary>Draw a box behind the text instead of an outline.</summary>
    public bool Background { get; init; }

    /// <summary>Background box opacity, 0–1.</summary>
    public double BackgroundOpacity { get; init; } = 0.6;

    /// <summary>Vertical position: 100 = bottom of the picture, 0 = top.</summary>
    public double Position { get; init; } = 100;

    public static readonly string[] Fonts = ["Segoe UI", "Arial", "Verdana", "Tahoma", "Georgia", "Consolas", "Comic Sans MS"];
    public static readonly (string Label, string Hex)[] Colours =
        [("White", "#FFFFFF"), ("Yellow", "#FFE34D"), ("Cyan", "#7FE8FF"), ("Green", "#8CF08C"), ("Pink", "#FF9EDB")];

    /// <summary>Outline colours (C-17.11): dark ones read over bright pictures, white over dark text colours.</summary>
    public static readonly (string Label, string Hex)[] OutlineColours =
        [("Black", "#000000"), ("Dark grey", "#404040"), ("Navy", "#1A2A5A"), ("White", "#FFFFFF")];

    /// <summary>"#RRGGBB" (a saved colour libmpv would refuse falls back to the default).</summary>
    private static bool IsHexColour(string? s) => s is not null && System.Text.RegularExpressions.Regex.IsMatch(s, "^#[0-9A-Fa-f]{6}$");

    public SubtitleStyle Clamped() => this with
    {
        Size = Math.Clamp(Size, 20, 90),
        Outline = Math.Clamp(Outline, 0, 8),
        BackgroundOpacity = Math.Clamp(BackgroundOpacity, 0, 1),
        Position = Math.Clamp(Position, 0, 100),
        Font = string.IsNullOrWhiteSpace(Font) ? "Segoe UI" : Font,
        Colour = IsHexColour(Colour) ? Colour : "#FFFFFF",
        OutlineColour = IsHexColour(OutlineColour) ? OutlineColour : "#000000",
    };

    /// <summary>
    /// libmpv options set once, before it starts. Why subtitle styling didn't apply (owner report, 0.4.x): libmpv's
    /// default <c>sub-ass-override=scale</c> keeps an ASS/SSA subtitle's own styles, so the font, colour, size, outline and
    /// box were ignored for .ass files and for most subtitle tracks inside MKV files (they are ASS). <c>force</c> makes
    /// every text subtitle use this style, as the web client does. It is an option, never changed while playing: changing
    /// <c>sub-ass-override</c> at runtime left SRT subtitles stuck in their previous look in libmpv 0.42 (checked offscreen
    /// with screenshot-to-file). Picture subtitles (PGS, VobSub) can't be restyled at all.
    /// </summary>
    public static readonly IReadOnlyList<(string Name, string Value)> MpvOptions = [("sub-ass-override", "force")];

    /// <summary>
    /// The libmpv properties for this style, plus the timing offset (ms, positive = later). The outline uses the names
    /// libmpv has had since 0.38 (<c>sub-outline-color</c>, <c>sub-outline-size</c>; the older <c>sub-border-*</c> are
    /// deprecated aliases). Colours are <c>#RRGGBB</c>, or <c>#AARRGGBB</c> with alpha first. The box is
    /// <c>sub-border-style=background-box</c> in <c>sub-back-color</c>; the outline then takes the box's colour too, so
    /// the letters don't get a differently coloured rim inside it.
    /// <para>
    /// A picture track (<paramref name="picture"/>, PGS or VobSub) ignores the font size, so its size is
    /// <c>sub-scale</c>: <see cref="Size"/> over the default size (46 is 1×, 20 to 90 is 0.43× to 1.96×), around the
    /// picture's centre; <c>sub-pos</c> moves it as it moves text (both checked offscreen with libmpv 0.42 on a PGS track,
    /// with <c>sub-ass-override=force</c>). For text the scale stays 1, since the font size already sets it.
    /// </para>
    /// </summary>
    public IReadOnlyList<(string Name, string Value)> MpvProperties(double offsetMs, bool picture = false)
    {
        var s = Clamped();
        string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
        string alpha = ((int)Math.Round(s.BackgroundOpacity * 255)).ToString("X2", CultureInfo.InvariantCulture);
        string box = $"#{alpha}000000";
        return
        [
            ("sub-delay", F(offsetMs / 1000.0)),
            ("sub-font", s.Font),
            ("sub-font-size", F(s.Size)),
            ("sub-color", s.Colour),
            ("sub-outline-color", s.Background ? box : s.OutlineColour),
            ("sub-outline-size", F(s.Background ? Math.Max(2, s.Outline) : s.Outline)),
            ("sub-back-color", s.Background ? box : "#00000000"),
            ("sub-border-style", s.Background ? "background-box" : "outline-and-shadow"),
            ("sub-pos", F(s.Position)),
            ("sub-scale", picture ? F(s.Size / DefaultSize) : "1"),
        ];
    }

    /// <summary>libmpv codec names of picture subtitles, which no style changes (only text subtitles can be restyled).</summary>
    public static bool IsPictureCodec(string? codec) =>
        codec is "hdmv_pgs_subtitle" or "dvd_subtitle" or "dvb_subtitle" or "xsub" or "dvb_teletext";
}
