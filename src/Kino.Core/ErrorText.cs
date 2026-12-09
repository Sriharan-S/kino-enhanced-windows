using Kino.Core.Protocol;

namespace Kino.Core;

/// <summary>
/// Plain-language text for a theatre's <c>error</c> in a screen (C-19.1; the web's <c>describeError</c> for these codes):
/// the theatre's words as a sentence, with the two codes people meet most made readable.
/// </summary>
public static class ErrorText
{
    /// <param name="code">The error code (<c>rate_limited</c>, <c>forbidden</c>, <c>bad_request</c>…).</param>
    /// <param name="message">The theatre's message, e.g. "slow down a little" or "you don't have permission: chat.gif".</param>
    public static string Describe(string? code, string? message)
    {
        string said = Sentence(message ?? "");
        switch (code)
        {
            case "rate_limited":
                // "slow down a little" (chat, reactions, name changes) → "Slow down a little."
                return said.Length > 0 ? said : "Too many attempts. Try again in a minute.";
            case "forbidden":
                // "you don't have permission: chat.gif" names a key; say what it is instead.
                const string prefix = "you don't have permission: ";
                if (message is { } m && m.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    string key = m[prefix.Length..].Trim();
                    var label = Permissions.Catalogue.FirstOrDefault(p => p.Key == key).Label;
                    return label is null ? "You don't have permission to do that." : $"You don't have permission to do that ({label}).";
                }
                return said.Length > 0 ? said : "You don't have permission to do that.";
            default:
                return said.Length > 0 ? said : code ?? "";
        }
    }

    /// <summary>"private screens need a password" → "Private screens need a password."</summary>
    public static string Sentence(string text)
    {
        string t = text.Trim();
        if (t.Length == 0) return t;
        t = char.ToUpperInvariant(t[0]) + t[1..];
        return t[^1] is '.' or '!' or '?' or ')' ? t : t + ".";
    }
}
