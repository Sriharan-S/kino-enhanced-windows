using Kino.Core.Media;

namespace Kino.Core.Tests;

public class KeepAwakeTests
{
    [Fact]
    public void Asks_Windows_only_when_playing_starts_or_stops()
    {
        var calls = new List<bool>();
        var awake = new KeepAwake(calls.Add);

        awake.Update(false);
        awake.Update(true);
        awake.Update(true); // every chrome tick: no new request
        awake.Update(true);
        Assert.True(awake.IsOn);
        awake.Update(false); // paused
        awake.Update(true);
        awake.Release();     // window closed
        awake.Release();

        Assert.Equal([false, true, false, true, false], calls);
        Assert.False(awake.IsOn);
    }
}
