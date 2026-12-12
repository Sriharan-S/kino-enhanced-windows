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
    public void The_ring_pulses_twice_over_1_6_s_then_fades()
    {
        var f = ChatPops.RingFrames(animations: true);
        Assert.Equal([0, 1, 0.35, 1, 0.35, 0], f.Select(x => x.Opacity));
        Assert.Equal([0, 0.4, 0.8, 1.2, 1.6, 2.0], f.Select(x => Math.Round(x.At.TotalSeconds, 3)));
        Assert.All(f, x => Assert.False(x.Step));
    }

    [Fact]
    public void Without_animations_the_ring_shows_for_1_6_s_and_goes_without_a_pulse()
    {
        var f = ChatPops.RingFrames(animations: false);
        Assert.Equal([(0.0, 1.0), (1.6, 0.0)], f.Select(x => (Math.Round(x.At.TotalSeconds, 3), x.Opacity)));
        Assert.All(f, x => Assert.True(x.Step));
    }

    [Fact]
    public void The_ring_is_the_senders_colour_at_45_percent()
    {
        Assert.Equal(115, ChatPops.RingAlphaByte);
        Assert.Equal(2, ChatPops.OutlineWidth);
        Assert.Equal(3, ChatPops.RingWidth);
    }
}
