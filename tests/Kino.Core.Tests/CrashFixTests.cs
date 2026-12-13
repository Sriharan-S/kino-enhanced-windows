using Kino.Core.Chat;
using Kino.Core.Protocol;
using Kino.Core.Ui;

namespace Kino.Core.Tests;

/// <summary>0.6.1: what the review of the chat and panel crashes turned into rules.</summary>
public class CrashFixTests
{
    [Theory]
    [InlineData(0, 290)]
    [InlineData(290, 0)]
    [InlineData(120, 290)]
    [InlineData(290, 37)]
    public void ThePanelsWidthNeverLeavesItsEnds(double from, double to)
    {
        var duration = TimeSpan.FromMilliseconds(Motion.NormalMs);
        double lo = Math.Min(from, to), hi = Math.Max(from, to);
        for (int ms = -50; ms <= 400; ms++)
        {
            double w = Motion.PanelWidth(from, to, TimeSpan.FromMilliseconds(ms), duration);
            Assert.InRange(w, lo, hi);
        }
        Assert.Equal(to, Motion.PanelWidth(from, to, duration, duration));
        Assert.Equal(to, Motion.PanelWidth(from, to, TimeSpan.FromDays(1), duration));
        Assert.Equal(to, Motion.PanelWidth(from, to, TimeSpan.Zero, TimeSpan.Zero)); // animations off
    }

    [Fact]
    public void TheCurvesStayBetweenZeroAndOne()
    {
        foreach (var curve in new[] { Motion.Decelerate, Motion.Accelerate, Motion.Standard })
            for (int i = 0; i <= 10_000; i++)
                Assert.InRange(curve.Ease(i / 10_000.0), 0, 1);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(-1)]
    [InlineData(1e300)]
    public void AChatTimeThatIsntOneIsTheEpochNotACrash(double at)
    {
        Assert.Equal(DateTimeOffset.UnixEpoch, ChatGroups.Time(at));
        var a = new ChatMessage(1, at, "chat", "v1", "A", "hi", null);
        var b = new ChatMessage(2, at, "chat", "v1", "A", "hi", null);
        _ = ChatGroups.Continues(a, b); // no exception
    }

    [Fact]
    public void ARealChatTimeIsKept() =>
        Assert.Equal(new DateTimeOffset(2026, 12, 13, 10, 0, 0, TimeSpan.Zero), ChatGroups.Time(new DateTimeOffset(2026, 12, 13, 10, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds()));

    [Fact]
    public void TheBusyIndicatorWaitsThenAddsItsWord()
    {
        Assert.Equal(BusyStage.Hidden, BusyFeedback.Stage(0));
        Assert.Equal(BusyStage.Hidden, BusyFeedback.Stage(299));
        Assert.Equal(BusyStage.Ring, BusyFeedback.Stage(300));
        Assert.Equal(BusyStage.Ring, BusyFeedback.Stage(1999));
        Assert.Equal(BusyStage.RingAndText, BusyFeedback.Stage(2000));
        Assert.Equal((440, 332), BusyFeedback.Centre(1000, 720, 120));
        Assert.Equal((0, 0), BusyFeedback.Centre(50, 20, 120));
    }
}
