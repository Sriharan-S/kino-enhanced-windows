using Kino.Core.Chat;

namespace Kino.Core.Tests;

public class ChatPopsTests
{
    [Fact]
    public void The_bubbles_sit_16_from_the_right()
    {
        // The stack's right edge keeps 8 for the mute icons, so the bubbles end 16 from the video's edge.
        Assert.Equal(1280 - 16 + 8 - 300, ChatPops.StackLeft(1280, 300));
        Assert.Equal(0, ChatPops.StackLeft(200, 300)); // never off the left edge
    }

    [Fact]
    public void Without_pop_ups_notices_stay_centred()
    {
        Assert.Equal(((1280 - 480) / 2.0, 0.0), ChatPops.ToastPlacement(1280, 480, 0, 0));
    }

    [Fact]
    public void Notices_that_clear_the_pop_ups_stay_centred()
    {
        // Pop-ups from 1280-16+8-200 = 1072; centred notices end at 880.
        Assert.Equal((400.0, 0.0), ChatPops.ToastPlacement(1280, 480, 200, 120));
    }

    [Fact]
    public void Notices_that_would_overlap_go_left_of_the_pop_ups()
    {
        // 1000 wide: pop-ups from 1000-16+8-340 = 652; centred notices (260..740) would overlap; beside: 652-8-480 = 164.
        var (left, lift) = ChatPops.ToastPlacement(1000, 480, 340, 120);
        Assert.Equal(164, left);
        Assert.Equal(0, lift);
        Assert.True(left + 480 <= ChatPops.StackLeft(1000, 340) - ChatPops.Gap);
    }

    [Fact]
    public void Without_room_beside_them_notices_go_above_the_pop_ups()
    {
        // 720 wide: pop-ups from 372; beside would start at -116.
        var (left, lift) = ChatPops.ToastPlacement(720, 480, 340, 120);
        Assert.Equal(120, left);
        Assert.Equal(120 + ChatPops.Gap, lift);
    }

    [Fact]
    public void The_screen_glow_pulses_twice_over_1_6_s_then_fades_over_0_4_s()
    {
        var f = ChatPops.GlowFrames(animations: true);
        Assert.Equal([0, 1, 0.35, 1, 0.35, 0], f.Select(x => x.Opacity));
        Assert.Equal([0, 0.4, 0.8, 1.2, 1.6, 2.0], f.Select(x => Math.Round(x.At.TotalSeconds, 3)));
        Assert.All(f, x => Assert.False(x.Step));
        Assert.Equal(TimeSpan.FromSeconds(2), ChatPops.GlowLength(animations: true));
    }

    [Fact]
    public void Without_animations_the_glow_shows_for_1_6_s_and_goes_without_a_pulse()
    {
        var f = ChatPops.GlowFrames(animations: false);
        Assert.Equal([(0.0, 1.0), (1.6, 0.0)], f.Select(x => (Math.Round(x.At.TotalSeconds, 3), x.Opacity)));
        Assert.All(f, x => Assert.True(x.Step));
        Assert.Equal(TimeSpan.FromSeconds(1.6), ChatPops.GlowLength(animations: false));
    }

    [Fact]
    public void The_glow_is_fullscreen_only_and_only_for_a_pop_up_that_showed()
    {
        Assert.True(ChatPops.Glows(fullscreen: true, popped: true));
        Assert.False(ChatPops.Glows(fullscreen: false, popped: true));
        Assert.False(ChatPops.Glows(fullscreen: true, popped: false)); // a muted sender never pops up
    }

    [Fact]
    public void The_glow_is_a_3_px_inset_outline_along_the_four_edges()
    {
        Assert.Equal(3, ChatPops.GlowWidth);
        var e = ChatPops.GlowEdges(1920, 1080);
        Assert.Equal((0.0, 0.0, 1920.0, 3.0), e[0]);    // top
        Assert.Equal((0.0, 1077.0, 1920.0, 3.0), e[1]); // bottom
        Assert.Equal((0.0, 3.0, 3.0, 1074.0), e[2]);    // left, between them
        Assert.Equal((1917.0, 3.0, 3.0, 1074.0), e[3]); // right
        Assert.All(ChatPops.GlowEdges(4, 2), x => Assert.True(x.Width >= 0 && x.Height >= 0)); // never negative
    }
}
