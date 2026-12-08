namespace Kino.Core.Chat;

/// <summary>
/// The colour and initial that mark a person in chat pop-ups, the same on every client (owner request 2026-12-08): a
/// fixed palette, picked by a 32-bit FNV-1a hash of the viewer id (web <c>src/core/chatColors.ts</c>).
/// </summary>
public static class ChatColors
{
    /// <summary>#RRGGBB, index 0 to 7.</summary>
    public static readonly string[] Palette = ["#CFBDFF", "#FFB1C8", "#FFB4A1", "#FFC774", "#C5E17A", "#7FDBB6", "#83CFFF", "#B9C8FF"];

    /// <summary>32-bit FNV-1a over the string's UTF-16 code units (viewer ids are ASCII hex).</summary>
    public static uint Fnv1a(string text)
    {
        uint h = 0x811C9DC5;
        foreach (char c in text)
        {
            h ^= c;
            unchecked { h *= 0x01000193; }
        }
        return h;
    }

    /// <summary>The person's palette index: 0 for messages without a viewer id.</summary>
    public static int IndexOf(string? viewerId) => string.IsNullOrEmpty(viewerId) ? 0 : (int)(Fnv1a(viewerId) % (uint)Palette.Length);

    /// <summary>The person's colour as (r, g, b).</summary>
    public static (byte R, byte G, byte B) Of(string? viewerId)
    {
        string hex = Palette[IndexOf(viewerId)];
        return (Convert.ToByte(hex[1..3], 16), Convert.ToByte(hex[3..5], 16), Convert.ToByte(hex[5..7], 16));
    }

    /// <summary>The first letter or digit of the name, upper-cased, or "?".</summary>
    public static string Initial(string? name)
    {
        var e = System.Globalization.StringInfo.GetTextElementEnumerator(name ?? "");
        while (e.MoveNext())
        {
            string t = e.GetTextElement();
            if (char.IsLetterOrDigit(t, 0)) return t.ToUpperInvariant();
        }
        return "?";
    }
}
