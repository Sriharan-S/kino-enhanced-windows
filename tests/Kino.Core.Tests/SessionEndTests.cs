namespace Kino.Core.Tests;

public class SessionEndTests
{
    [Theory]
    [InlineData("couldn't reconnect (No such host is known.)", "couldn't be restored")]
    [InlineData("replaced by a newer connection", "somewhere else")]
    [InlineData("closed", "has closed")]
    [InlineData("not_found", "has closed")]
    [InlineData("kicked", "removed")]
    [InlineData("banned", "banned")]
    [InlineData("full", "full")]
    [InlineData("update_required", "too old")]
    [InlineData("socket error", "(socket error)")]
    public void Every_ending_has_a_readable_reason(string reason, string expected) =>
        Assert.Contains(expected, SessionEnd.Describe(reason));
}
