using Kino.Core.Chat;

namespace Kino.Core.Tests;

public class ChatColorsTests
{
    [Fact]
    public void Hashes_with_32_bit_FNV_1a()
    {
        Assert.Equal(0x811C9DC5u, ChatColors.Fnv1a(""));
        Assert.Equal(0xE40C292Cu, ChatColors.Fnv1a("a"));
        Assert.Equal(0x1A47E90Bu, ChatColors.Fnv1a("abc"));
        Assert.Equal(0xEF22A651u, ChatColors.Fnv1a("0f9e8d7c6b5a"));
    }

    [Fact]
    public void Picks_the_palette_like_every_client()
    {
        Assert.Equal(3, ChatColors.IndexOf("abc"));
        Assert.Equal(1, ChatColors.IndexOf("0f9e8d7c6b5a"));
        Assert.Equal(0, ChatColors.IndexOf(null));
        Assert.Equal(((byte)0xFF, (byte)0xC7, (byte)0x74), ChatColors.Of("abc"));
    }

    [Theory]
    [InlineData("sriharan", "S")]
    [InlineData("  _9lives", "9")]
    [InlineData("élan", "É")]
    [InlineData("🎬", "?")]
    [InlineData(null, "?")]
    public void Initial_is_the_first_letter_or_digit(string? name, string initial) => Assert.Equal(initial, ChatColors.Initial(name));
}
