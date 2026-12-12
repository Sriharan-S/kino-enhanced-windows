using Kino.Core.Media;
using Kino.Core.Net;

namespace Kino.Core.Tests;

public class SubtitleTests
{
    [Fact]
    public void Style_maps_to_libmpv_properties()
    {
        var props = new SubtitleStyle { Font = "Georgia", Size = 50, Colour = "#FFE34D", Outline = 2, Position = 80 }.MpvProperties(offsetMs: -250).ToDictionary();
        Assert.Equal("-0.25", props["sub-delay"]);
        Assert.Equal("Georgia", props["sub-font"]);
        Assert.Equal("50", props["sub-font-size"]);
        Assert.Equal("#FFE34D", props["sub-color"]);
        Assert.Equal("2", props["sub-outline-size"]);
        Assert.Equal("80", props["sub-pos"]);
        Assert.Equal("outline-and-shadow", props["sub-border-style"]);
        Assert.Equal("#00000000", props["sub-back-color"]);

        var boxed = new SubtitleStyle { Background = true, BackgroundOpacity = 0.5 }.MpvProperties(0).ToDictionary();
        Assert.Equal("background-box", boxed["sub-border-style"]);
        Assert.Equal("#80000000", boxed["sub-back-color"]); // alpha first
    }

    [Fact]
    public void Only_current_libmpv_names_are_used()
    {
        // sub-border-color and sub-border-size are deprecated aliases since libmpv 0.38; sub-ass-override is an option set
        // once before libmpv starts (changing it while playing left SRT subtitles in their old look).
        var names = new SubtitleStyle().MpvProperties(0).Select(p => p.Name).ToList();
        Assert.DoesNotContain("sub-border-color", names);
        Assert.DoesNotContain("sub-border-size", names);
        Assert.DoesNotContain("sub-ass-override", names);
        Assert.Equal(names.Count, names.Distinct().Count());
    }

    [Fact]
    public void Ass_subtitles_take_the_style_too()
    {
        // libmpv's default (scale) keeps an ASS file's own styles: the font, colour, size, outline and box were ignored.
        Assert.Contains(("sub-ass-override", "force"), SubtitleStyle.MpvOptions);
    }

    [Fact]
    public void Colours_are_hex_and_a_bad_saved_colour_falls_back()
    {
        var props = new SubtitleStyle { Colour = "yellow", OutlineColour = "#12" }.MpvProperties(0).ToDictionary();
        Assert.Equal("#FFFFFF", props["sub-color"]);
        Assert.Equal("#000000", props["sub-outline-color"]);
        Assert.All(SubtitleStyle.Colours, c => Assert.Matches("^#[0-9A-F]{6}$", c.Hex));
        Assert.All(SubtitleStyle.OutlineColours, c => Assert.Matches("^#[0-9A-F]{6}$", c.Hex));
    }

    [Fact]
    public void Style_is_clamped()
    {
        var s = new SubtitleStyle { Size = 500, Outline = -3, Position = 140, Font = " ", OutlineColour = "red" }.Clamped();
        Assert.Equal(90, s.Size);
        Assert.Equal(0, s.Outline);
        Assert.Equal(100, s.Position);
        Assert.Equal("Segoe UI", s.Font);
        Assert.Equal("#000000", s.OutlineColour);
    }

    [Fact]
    public void The_outline_colour_is_the_outline_without_a_box_and_the_box_colour_with_one()
    {
        var outlined = new SubtitleStyle { OutlineColour = "#1A2A5A" }.MpvProperties(0).ToDictionary();
        Assert.Equal("#1A2A5A", outlined["sub-outline-color"]);
        var boxed = new SubtitleStyle { OutlineColour = "#FFFFFF", Background = true, BackgroundOpacity = 1 }.MpvProperties(0).ToDictionary();
        Assert.Equal("#FF000000", boxed["sub-outline-color"]); // the box's colour
        Assert.Equal("#FF000000", boxed["sub-back-color"]);
        Assert.Contains(SubtitleStyle.OutlineColours, c => c.Hex == "#000000");
    }

    [Theory]
    [InlineData("hdmv_pgs_subtitle", true)]
    [InlineData("dvd_subtitle", true)]
    [InlineData("subrip", false)]
    [InlineData("ass", false)]
    [InlineData(null, false)]
    public void Picture_subtitles_cant_be_restyled(string? codec, bool picture) =>
        Assert.Equal(picture, SubtitleStyle.IsPictureCodec(codec));

    [Theory]
    [InlineData("Film.srt", "Film.mkv", true)]
    [InlineData("film.EN.srt", "Film.mkv", true)]  // a language, any case
    [InlineData("Film.pt-br.ass", "Film.mkv", true)]
    [InlineData("Film.director.srt", "Film.mkv", false)]
    [InlineData("Film 2.srt", "Film.mkv", false)]
    [InlineData("Other.srt", "Film.mkv", false)]
    public void A_subtitle_file_belongs_to_a_video_by_its_name(string sub, string video, bool matches) =>
        Assert.Equal(matches, SubtitleFiles.MatchesVideo(sub, video));

    [Fact]
    public void Next_to_the_video_prefers_the_exact_name_and_ignores_other_files()
    {
        string[] folder = [@"C:\v\Film.mkv", @"C:\v\Film.en.srt", @"C:\v\Film.srt", @"C:\v\Film.txt", @"C:\v\Other.srt"];
        Assert.Equal(@"C:\v\Film.srt", SubtitleFiles.NextTo(@"C:\v\Film.mkv", folder));
        Assert.Equal(@"C:\v\Film.en.srt", SubtitleFiles.NextTo(@"C:\v\Film.mkv", folder.Where(f => !f.EndsWith("Film.srt"))));
        Assert.Null(SubtitleFiles.NextTo(@"C:\v\Clip.mp4", folder));
    }

    [Fact]
    public void Next_to_the_video_reads_the_videos_folder()
    {
        string dir = Path.Combine(Path.GetTempPath(), "kino-subs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "Clip.mp4"), "");
            File.WriteAllText(Path.Combine(dir, "Clip.vtt"), "WEBVTT");
            Assert.Equal(Path.Combine(dir, "Clip.vtt"), SubtitleFiles.FindNextTo(Path.Combine(dir, "Clip.mp4")));
            Assert.Null(SubtitleFiles.FindNextTo(Path.Combine(dir, "missing", "Clip.mp4")));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Theory]
    [InlineData(@"C:\subs\EP 01.en.SRT", "srt")]
    [InlineData("x.vtt", "vtt")]
    [InlineData("x.ass", "ass")]
    [InlineData("x.txt", null)]
    public void Subtitle_formats_come_from_the_extension(string path, string? format) =>
        Assert.Equal(format, ScreenSession.SubtitleFormatOf(path));

    [Fact]
    public void Gzip_round_trips()
    {
        byte[] data = System.Text.Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("1\n00:00:01,000 --> 00:00:02,000\nHello\n\n", 200)));
        byte[] gz = TheatreApi.Gzip(data);
        Assert.True(gz.Length < data.Length / 5);
        using var back = new System.IO.Compression.GZipStream(new MemoryStream(gz), System.IO.Compression.CompressionMode.Decompress);
        using var ms = new MemoryStream();
        back.CopyTo(ms);
        Assert.Equal(data, ms.ToArray());
    }
}
