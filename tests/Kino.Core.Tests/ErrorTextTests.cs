namespace Kino.Core.Tests;

public class ErrorTextTests
{
    [Theory]
    // rate_limited: the theatre's words as a sentence (chat, reactions, name.set), else the web's fallback.
    [InlineData("rate_limited", "slow down a little", "Slow down a little.")]
    [InlineData("rate_limited", "too many messages; slow down", "Too many messages; slow down.")]
    [InlineData("rate_limited", "", "Too many attempts. Try again in a minute.")]
    // forbidden: a permission key is named in words.
    [InlineData("forbidden", "you don't have permission: chat.gif", "You don't have permission to do that (Send GIFs).")]
    [InlineData("forbidden", "you don't have permission: playback.seek", "You don't have permission to do that (Seek).")]
    [InlineData("forbidden", "you don't have permission: future.thing", "You don't have permission to do that.")]
    [InlineData("forbidden", "you are muted in this screen", "You are muted in this screen.")]
    [InlineData("forbidden", "", "You don't have permission to do that.")]
    // Anything else: the theatre's message as a sentence.
    [InlineData("bad_request", "messages must be 1-500 characters", "Messages must be 1-500 characters.")]
    [InlineData("bad_request", "that ready check is over.", "That ready check is over.")]
    [InlineData("not_found", "", "not_found")]
    public void Errors_read_as_plain_sentences(string code, string message, string expected) =>
        Assert.Equal(expected, ErrorText.Describe(code, message));
}
