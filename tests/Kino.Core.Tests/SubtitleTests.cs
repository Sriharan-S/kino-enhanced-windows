using Kino.Core.Media;
using Kino.Core.Net;

namespace Kino.Core.Tests;

public class SubtitleTests
{
    [Fact]
    public void Style_maps_to_libmpv_properties()
    {
        var props = new SubtitleStyle { Size = 50, Colour = "#FFE34D", Outline = 2 }.MpvProperties(offsetMs: -250).ToDictionary();
        Assert.Equal("-0.25", props["sub-delay"]);
        Assert.Equal("50", props["sub-font-size"]);
        Assert.Equal("#FFE34D", props["sub-color"]);
        Assert.Equal("outline-and-shadow", props["sub-border-style"]);
        Assert.Equal("#00000000", props["sub-back-color"]);

        var boxed = new SubtitleStyle { Background = true, BackgroundOpacity = 0.5 }.MpvProperties(0).ToDictionary();
        Assert.Equal("background-box", boxed["sub-border-style"]);
        Assert.Equal("#80000000", boxed["sub-back-color"]);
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
    public void The_outline_colour_is_the_border_colour_without_a_box()
    {
        var outlined = new SubtitleStyle { OutlineColour = "#1A2A5A" }.MpvProperties(0).ToDictionary();
        Assert.Equal("#1A2A5A", outlined["sub-border-color"]);
        var boxed = new SubtitleStyle { OutlineColour = "#FFFFFF", Background = true, BackgroundOpacity = 1 }.MpvProperties(0).ToDictionary();
        Assert.Equal("#FF000000", boxed["sub-border-color"]); // the box's colour
        Assert.Contains(SubtitleStyle.OutlineColours, c => c.Hex == "#000000");
    }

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
