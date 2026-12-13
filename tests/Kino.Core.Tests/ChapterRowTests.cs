using Kino.Core.Media;

namespace Kino.Core.Tests;

/// <summary>0.6.1: chapter rows as tall as their picture, the button's label, and reading a JPEG's size.</summary>
public class ChapterRowTests
{
    [Theory]
    [InlineData(16.0 / 9, 90)]
    [InlineData(2.35, 68)]
    [InlineData(4.0 / 3, 120)]
    [InlineData(null, 90)]
    [InlineData(double.NaN, 90)]
    [InlineData(0.1, 90)]
    [InlineData(9.0, 90)]
    public void RowsAreAsTallAsTheirPicture(double? aspect, double height) =>
        Assert.Equal(height, ChapterList.ThumbHeight(ChapterList.ThumbWidth, aspect));

    [Fact]
    public void TheButtonNamesTheChapterPlaying()
    {
        var rows = ChapterList.From([(0, "Opening"), (300, null), (600, "  Credits  ")]);
        Assert.Equal("Chapters", ChapterList.ButtonText(rows, -1));
        Assert.Equal("Opening", ChapterList.ButtonText(rows, ChapterList.Current(rows, 12)));
        Assert.Equal("Chapter 2", ChapterList.ButtonText(rows, ChapterList.Current(rows, 301)));
        Assert.Equal("Credits", ChapterList.ButtonText(rows, ChapterList.Current(rows, 9999)));
        Assert.Equal("Chapters", ChapterList.ButtonText([], 0));
    }

    [Fact]
    public void AJpegsSizeComesFromItsHeader()
    {
        // SOI, an APP0 segment, then SOF0 with height 68 and width 160 (what the hidden player writes for 2.35:1).
        byte[] jpeg =
        [
            0xFF, 0xD8,
            0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01, 0x01, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00,
            0xFF, 0xDB, 0x00, 0x04, 0x00, 0x00,
            0xFF, 0xC0, 0x00, 0x11, 0x08, 0x00, 0x44, 0x00, 0xA0, 0x03, 0x01, 0x22, 0x00, 0x02, 0x11, 0x01, 0x03, 0x11, 0x01,
        ];
        Assert.Equal((160, 68), JpegSize.Read(jpeg));
        Assert.Null(JpegSize.Read([0x89, 0x50, 0x4E, 0x47]));
        Assert.Null(JpegSize.Read([0xFF, 0xD8, 0xFF]));
        Assert.Null(JpegSize.Read(Path.Combine(Path.GetTempPath(), "no-such-file.jpg")));
    }
}
