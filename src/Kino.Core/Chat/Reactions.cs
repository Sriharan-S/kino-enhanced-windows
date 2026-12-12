using System.Globalization;
using System.Reflection;
using System.Text;

namespace Kino.Core.Chat;

/// <summary>How often and when this profile last reacted with one emoji (stored on this PC only).</summary>
public sealed record ReactionUse(int Count, DateTimeOffset LastUsed);

/// <summary>
/// Reactions (§18.3, feature <c>react.emoji</c> since 2026-12-12): the quick bar is the eight reactions this profile uses
/// most, by count with the most recent first on a tie, filled up with the legacy eight; the emoji picker offers the rest.
/// </summary>
public static class Reactions
{
    /// <summary>The eight every theatre accepts, also before <c>react.emoji</c>.</summary>
    public static readonly string[] Legacy = ["👍", "❤️", "😂", "😮", "😢", "🔥", "👏", "🎉"];

    /// <summary>Buttons on the quick bar.</summary>
    public const int QuickSlots = 8;

    /// <summary>Emoji remembered per profile; the least used (then the oldest) are forgotten beyond this.</summary>
    public const int MaxRemembered = 64;

    /// <summary>
    /// The quick bar: up to <paramref name="slots"/> emoji, most used first (a tie goes to the one used last), then the
    /// legacy eight in their order. <paramref name="anyEmoji"/> false (a theatre without <c>react.emoji</c>): only the
    /// legacy eight, still most used first.
    /// </summary>
    public static IReadOnlyList<string> Quick(IReadOnlyDictionary<string, ReactionUse>? uses, bool anyEmoji, int slots = QuickSlots)
    {
        var picks = (uses ?? new Dictionary<string, ReactionUse>())
            .Where(u => u.Value.Count > 0 && (anyEmoji || Legacy.Contains(u.Key)))
            .OrderByDescending(u => u.Value.Count)
            .ThenByDescending(u => u.Value.LastUsed)
            .ThenBy(u => u.Key, StringComparer.Ordinal)
            .Select(u => u.Key)
            .Take(slots)
            .ToList();
        foreach (string e in Legacy)
        {
            if (picks.Count >= slots) break;
            if (!picks.Contains(e)) picks.Add(e);
        }
        return picks;
    }

    /// <summary>Counts one use of <paramref name="emoji"/> now, forgetting the least used beyond <see cref="MaxRemembered"/>.</summary>
    public static void Record(IDictionary<string, ReactionUse> uses, string emoji, DateTimeOffset now)
    {
        if (string.IsNullOrEmpty(emoji)) return;
        uses[emoji] = uses.TryGetValue(emoji, out var u) ? new ReactionUse(u.Count + 1, now) : new ReactionUse(1, now);
        while (uses.Count > MaxRemembered)
        {
            string drop = uses.Where(x => x.Key != emoji).OrderBy(x => x.Value.Count).ThenBy(x => x.Value.LastUsed).First().Key;
            uses.Remove(drop);
        }
    }

    /// <summary>
    /// Text that is one emoji (typed with Windows' emoji panel, Win + .): one grapheme cluster that isn't a letter, a
    /// digit, punctuation or space. The theatre checks it exactly; this only keeps obvious text from being sent.
    /// </summary>
    public static bool IsOneEmoji(string? text)
    {
        string t = (text ?? "").Trim();
        if (t.Length == 0 || t.Length > 32 || new StringInfo(t).LengthInTextElements != 1) return false;
        if (t.All(char.IsAscii)) return false; // "+", "7", "a": text, not an emoji
        if (t.Contains('\u20E3') || t.Contains('\uFE0F')) return true; // a keycap (1️⃣) or emoji presentation (ℹ️, ‼️)
        bool symbol = false;
        foreach (var r in t.EnumerateRunes())
        {
            if (Rune.IsLetter(r) || Rune.IsWhiteSpace(r)) return false;
            symbol |= Rune.GetUnicodeCategory(r) is UnicodeCategory.OtherSymbol or UnicodeCategory.MathSymbol; // emoji, flags, ◾
        }
        return symbol;
    }
}

/// <summary>One emoji in the picker: the emoji, its CLDR name and its group.</summary>
public sealed record EmojiEntry(string Emoji, string Name, string Group);

/// <summary>
/// The emoji picker's list (self-contained: <c>Chat/emoji.txt</c>, made by <c>tools/make-emoji.mjs</c> from Unicode's
/// emoji-test.txt): fully-qualified emoji up to Emoji 14.0 (what Segoe UI Emoji draws on current Windows), no skin-tone
/// variants, in Unicode's order and groups.
/// </summary>
public sealed class EmojiCatalog
{
    public IReadOnlyList<EmojiEntry> All { get; }
    public IReadOnlyList<string> Groups { get; }

    public EmojiCatalog(IEnumerable<EmojiEntry> entries)
    {
        All = entries.ToList();
        Groups = All.Select(e => e.Group).Distinct().ToList();
    }

    private static EmojiCatalog? _builtIn;

    /// <summary>The catalogue built into Kino.</summary>
    public static EmojiCatalog BuiltIn => _builtIn ??= Load();

    private static EmojiCatalog Load()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Kino.Core.Chat.emoji.txt")
            ?? throw new InvalidOperationException("The emoji list is missing from Kino.Core.");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }

    /// <summary>Lines "# group name" start a group; every other line is "emoji&lt;tab&gt;name".</summary>
    public static EmojiCatalog Parse(string text)
    {
        var entries = new List<EmojiEntry>();
        string group = "";
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            if (line.Length == 0) continue;
            if (line.StartsWith("# ", StringComparison.Ordinal)) { group = line[2..]; continue; }
            int tab = line.IndexOf('\t');
            if (tab <= 0) continue;
            entries.Add(new EmojiEntry(line[..tab], line[(tab + 1)..], group));
        }
        return new EmojiCatalog(entries);
    }

    public IEnumerable<EmojiEntry> InGroup(string group) => All.Where(e => e.Group == group);

    /// <summary>
    /// Emoji whose name has a word starting with every word of <paramref name="query"/> ("thumbs up", "heart", "cat
    /// fa"), in the list's order; an emoji typed or pasted into the search finds itself.
    /// </summary>
    public IEnumerable<EmojiEntry> Search(string? query)
    {
        string q = (query ?? "").Trim();
        if (q.Length == 0) return All;
        var terms = q.ToLowerInvariant().Split([' ', '-', '_'], StringSplitOptions.RemoveEmptyEntries);
        return All.Where(e => e.Emoji == q || terms.All(t => Words(e.Name).Any(w => w.StartsWith(t, StringComparison.Ordinal))));
    }

    private static IEnumerable<string> Words(string name) =>
        name.ToLowerInvariant().Split([' ', '-', ':', ',', '’', '\'', '(', ')', '.'], StringSplitOptions.RemoveEmptyEntries);
}
