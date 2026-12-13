using Kino.Core.Protocol;
using Kino.Core.Ui;

namespace Kino.Core.Tests;

/// <summary>0.6.1: what the host is told before leaving (the theatre's handover and absence rules).</summary>
public class HostLeaveTests
{
    private static ViewerInfo V(string id, bool connected = true) => new(id, id.ToUpperInvariant(), "windows", id == "h", 20, false) { Connected = connected };

    [Fact]
    public void TheFirstCoHostPresentTakesOver()
    {
        CoHostInfo[] coHosts = [new("c1", "Cleo"), new("c2", "Dev")];
        Assert.Equal("c2", HostLeave.TakesOver(coHosts, [V("h"), V("c2"), V("x")], "h")?.Id); // c1 isn't here
        Assert.Equal("c1", HostLeave.TakesOver(coHosts, [V("h"), V("c2"), V("c1", connected: false)], "h")?.Id); // grace counts
        Assert.Null(HostLeave.TakesOver(coHosts, [V("h"), V("x")], "h"));
        Assert.Null(HostLeave.TakesOver([], [V("h"), V("x")], "h"));
        Assert.Null(HostLeave.TakesOver([new("h", "Host")], [V("h")], "h")); // never the one leaving
    }

    [Fact]
    public void TheWordsFollowTheTheatresRules()
    {
        Assert.Equal("Cleo will take over while you're away.", HostLeave.Text("Cleo", othersPresent: true));
        Assert.Equal("It closes in 15 minutes if you don't come back.", HostLeave.Text(null, othersPresent: true));
        Assert.Equal("It closes in 5 minutes if no one comes back.", HostLeave.Text(null, othersPresent: false));
        Assert.Equal("Leave the screen?", HostLeave.Title);
    }
}
