using Kino.Core.Media;

namespace Kino.Core.Tests;

public class LinkNameTests
{
    [Fact]
    public void The_servers_file_name_comes_first()
    {
        var uri = new Uri("https://drive.usercontent.google.com/download?id=abc&export=download");
        Assert.Equal("Film (2004).mkv", LinkName.For(uri, "Film (2004).mkv"));
        Assert.Equal("download", LinkName.For(uri)); // without it, the path, as before
    }

    [Fact]
    public void Then_the_last_path_segment_decoded_then_the_host()
    {
        Assert.Equal("My Film.mp4", LinkName.For(new Uri("https://cdn.test/videos/My%20Film.mp4?token=1")));
        Assert.Equal("cdn.test", LinkName.For(new Uri("https://cdn.test/")));
        Assert.Equal("cdn.test", LinkName.For(new Uri("https://cdn.test/%20%20/")));
        Assert.Equal("100% real.mp4", LinkName.For(new Uri("https://cdn.test/100%25%20real.mp4")));
    }

    [Fact]
    public void A_blank_server_name_falls_back_to_the_path()
    {
        Assert.Equal("film.mp4", LinkName.For(new Uri("https://cdn.test/film.mp4"), "  \t "));
    }

    [Fact]
    public void Names_are_cleaned()
    {
        Assert.Equal("A film name", LinkName.Clean("  A\tfilm\u0000\r\n   name \u0007"));
        Assert.Null(LinkName.Clean(" \u0001\n "));
        Assert.Null(LinkName.Clean(null));
    }

    [Fact]
    public void Names_are_at_most_200_characters_and_never_cut_a_character_in_half()
    {
        string longName = new('a', 500);
        Assert.Equal(200, LinkName.Clean(longName)!.Length);
        string emoji = new string('a', 199) + "😀tail";
        string cut = LinkName.Clean(emoji)!;
        Assert.True(cut.Length <= 200);
        Assert.False(char.IsHighSurrogate(cut[^1]));
        Assert.Equal(200, LinkName.For(new Uri("https://cdn.test/" + new string('b', 400) + ".mp4")).Length);
    }

    [Fact]
    public void Safe_is_never_empty()
    {
        Assert.Equal("Video file", LinkName.Safe("   ", "Video file"));
        Assert.Equal("Video", LinkName.Safe("", ""));
        Assert.Equal(260, LinkName.Safe(new string('c', 400), "x", LinkName.TheatreMaxLength).Length);
    }

    [Fact]
    public void A_link_given_as_text_that_doesnt_parse_still_gets_a_name()
    {
        Assert.Equal("not a link", LinkName.For("not   a link"));
        Assert.Equal("Link", LinkName.For("   "));
        Assert.Equal("film.mp4", LinkName.For("https://cdn.test/film.mp4"));
    }

    [Theory]
    [InlineData("attachment; filename=\"Film.mkv\"", "Film.mkv")]
    [InlineData("attachment; filename=Film.mkv", "Film.mkv")]
    [InlineData("attachment;filename=\"Say \\\"hi\\\".mp4\"", "Say \"hi\".mp4")]
    [InlineData("attachment; filename=\"a;b.mp4\"; size=10", "a;b.mp4")]
    [InlineData("attachment; filename*=UTF-8''%E2%82%AC%20rates.mp4", "€ rates.mp4")]
    [InlineData("attachment; filename=\"fallback.mp4\"; filename*=UTF-8''%C3%A9t%C3%A9.mp4", "été.mp4")]
    [InlineData("attachment; filename*=utf-8'en'caf%C3%A9.webm; filename=\"cafe.webm\"", "café.webm")]
    [InlineData("attachment; filename*=ISO-8859-1''caf%E9.webm", "café.webm")]
    [InlineData("attachment; filename*=UTF-8''%FF%FE.mp4; filename=\"good.mp4\"", "good.mp4")] // bad UTF-8: the plain one
    [InlineData("attachment; filename=\"C:\\\\Users\\\\x\\\\film.mp4\"", "film.mp4")] // no folders
    [InlineData("attachment; filename=\"../../etc/film.mp4\"", "film.mp4")]
    [InlineData("inline", null)]
    [InlineData("attachment; filename=\"\"", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Content_disposition_file_names(string? header, string? expected) =>
        Assert.Equal(expected, LinkName.FromContentDisposition(header));

    [Fact]
    public void A_raw_UTF8_file_name_read_as_Latin1_is_repaired()
    {
        // HttpClient reads header bytes as Latin-1: "é" sent raw as UTF-8 arrives as "Ã©".
        string mojibake = System.Text.Encoding.Latin1.GetString(System.Text.Encoding.UTF8.GetBytes("Amélie.mkv"));
        Assert.Equal("Amélie.mkv", LinkName.FromContentDisposition($"attachment; filename=\"{mojibake}\""));
        Assert.Equal("Ãx.mkv", LinkName.FromContentDisposition("attachment; filename=\"Ãx.mkv\"")); // not UTF-8: kept
    }

    [Fact]
    public void Every_new_item_has_a_name_the_theatre_takes()
    {
        Assert.Equal("cdn.test", ScreenSession.NewItem.Link("https://cdn.test/", "  ").Name);
        Assert.Equal("film.mp4", ScreenSession.NewItem.Link("https://cdn.test/film.mp4", "").Name);
        Assert.Equal(200, ScreenSession.NewItem.Link("https://cdn.test/x", new string('n', 2000)).Name.Length);
        Assert.Equal("Video file", ScreenSession.NewItem.Local("\u0000", 10).Name);
        Assert.Equal("YouTube video", ScreenSession.NewItem.YouTube("dQw4w9WgXcQ", "").Name);
        Assert.Equal("A  B".Replace("  ", " "), ScreenSession.NewItem.Local("A  B", 10).Name);
    }
}
