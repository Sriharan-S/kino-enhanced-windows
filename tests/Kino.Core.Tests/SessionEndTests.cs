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

    [Fact]
    public void Diagnostics_never_show_names_chat_text_or_secrets()
    {
        string line = Diag.Short(new
        {
            viewers = new[] { new { id = "v1", name = "Alice" } },
            ready = new { by = "Bob" },
            chat = new[] { new { from = "v1", text = "hello", gif = new { url = "https://i.giphy.com/a.gif", title = "Cat" } } },
            sub = new { fromName = "Carol", fileName = "movie.srt" },
            auth = new { token = "t", password = "p", claim = "c" },
        }, 1000);
        foreach (string secret in new[] { "Alice", "Bob", "hello", "Cat", "Carol", "movie.srt", "\"t\"", "\"p\"", "\"c\"" })
            Assert.DoesNotContain(secret, line);
        Assert.Contains("\"id\":\"v1\"", line);
    }

    [Fact]
    public void Diagnostics_replace_file_names_and_keep_the_newest_entries()
    {
        Assert.Equal("{\"item\":{\"kind\":\"local\",\"name\":\"…\",\"duration\":12}}",
            Diag.Short(new { item = new { kind = "local", name = "My holiday.mkv", duration = 12 } }));
        Diag.Clear();
        for (int i = 0; i < Diag.Max + 5; i++) Diag.Add("test", $"entry {i}");
        Assert.Equal(Diag.Max, Diag.Count);
        var text = Diag.Text(["header"]);
        Assert.StartsWith("# header", text);
        var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        Assert.DoesNotContain(lines, l => l.EndsWith(" entry 4", StringComparison.Ordinal)); // the oldest were dropped
        Assert.Contains(lines, l => l.EndsWith($" entry {Diag.Max + 4}", StringComparison.Ordinal));
        Diag.Clear();
    }
}
