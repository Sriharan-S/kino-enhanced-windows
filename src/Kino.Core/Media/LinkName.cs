using System.Text;

namespace Kino.Core.Media;

/// <summary>
/// The name a playlist item gets. A link is named by the server's <c>Content-Disposition</c> file name
/// (<c>filename*</c>, RFC 5987, first; then <c>filename</c>), else the link's last path segment, else its host. Every
/// name is cleaned (no control characters, white space collapsed, trimmed), at most <see cref="MaxLength"/> characters,
/// and never empty: the theatre refuses an empty or over-long name.
/// </summary>
public static class LinkName
{
    /// <summary>The longest name Kino gives a link (the theatre allows <see cref="TheatreMaxLength"/>).</summary>
    public const int MaxLength = 200;

    /// <summary>The theatre's own limit (<c>LIMITS.itemName</c>). Local file names keep up to this, so matching by name is unchanged.</summary>
    public const int TheatreMaxLength = 260;

    /// <summary>The theatre's longest link (<c>LIMITS.url</c>).</summary>
    public const int TheatreMaxUrl = 2048;

    /// <summary>The name for a link, from the server's file name if it gave one.</summary>
    public static string For(Uri uri, string? serverFileName = null) =>
        Clean(serverFileName) ?? FromPath(uri) ?? Clean(uri.Host) ?? "Link";

    /// <summary>The name for a link given as text (a URL that may not parse: then the text itself, cleaned).</summary>
    public static string For(string url, string? serverFileName = null) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) ? For(uri, serverFileName) : Clean(serverFileName) ?? Clean(url) ?? "Link";

    /// <summary>Any item name made safe to send: cleaned and cut to <see cref="MaxLength"/>, or <paramref name="fallback"/>.</summary>
    public static string Safe(string? name, string fallback, int maxLength = MaxLength) =>
        Clean(name, maxLength) ?? Clean(fallback, maxLength) ?? "Video";

    /// <summary>The last path segment, decoded, or null when there is none ("https://host/").</summary>
    private static string? FromPath(Uri uri)
    {
        string segment = uri.Segments.LastOrDefault()?.Trim('/') ?? "";
        string decoded;
        try { decoded = Uri.UnescapeDataString(segment); }
        catch (UriFormatException) { decoded = segment; }
        return Clean(decoded);
    }

    /// <summary>No control characters, runs of white space as one space, trimmed, at most <paramref name="maxLength"/>; null if nothing is left.</summary>
    public static string? Clean(string? name, int maxLength = MaxLength)
    {
        if (name is null) return null;
        var sb = new StringBuilder(Math.Min(name.Length, maxLength + 2));
        bool space = false;
        foreach (char c in name)
        {
            if (char.IsWhiteSpace(c)) { space = sb.Length > 0; continue; }
            if (char.IsControl(c) || c is '​' or '﻿') continue;
            if (space) sb.Append(' ');
            space = false;
            sb.Append(c);
            if (sb.Length >= maxLength) break;
        }
        if (sb.Length > maxLength) sb.Length = maxLength;
        if (sb.Length > 0 && char.IsHighSurrogate(sb[^1])) sb.Length--; // never half a character
        string s = sb.ToString().TrimEnd();
        return s.Length > 0 ? s : null;
    }

    /// <summary>
    /// The file name in a <c>Content-Disposition</c> header: <c>filename*=UTF-8''…</c> (RFC 5987, percent-encoded) first,
    /// then <c>filename="…"</c> (quoted, with <c>\"</c> escapes) or a bare <c>filename=…</c>. Any folder part is dropped.
    /// Null when there is none.
    /// </summary>
    public static string? FromContentDisposition(string? header)
    {
        if (string.IsNullOrWhiteSpace(header)) return null;
        string? plain = null, extended = null;
        foreach (var (key, value) in Parameters(header))
        {
            if (key.Equals("filename*", StringComparison.OrdinalIgnoreCase) && extended is null) extended = DecodeExtended(value);
            else if (key.Equals("filename", StringComparison.OrdinalIgnoreCase) && plain is null) plain = Latin1Repair(value);
        }
        string? name = extended is { Length: > 0 } ? extended : plain;
        if (string.IsNullOrWhiteSpace(name)) return null;
        int slash = name.LastIndexOfAny(['/', '\\']);
        if (slash >= 0) name = name[(slash + 1)..];
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }

    /// <summary>The header's <c>key=value</c> parameters, quoted values unquoted.</summary>
    private static IEnumerable<(string Key, string Value)> Parameters(string header)
    {
        int i = 0;
        while (i < header.Length)
        {
            int semi = header.IndexOf(';', i);
            if (semi < 0) yield break;
            i = semi + 1;
            while (i < header.Length && header[i] is ' ' or '\t') i++;
            int eq = header.IndexOf('=', i);
            if (eq < 0) yield break;
            string key = header[i..eq].Trim();
            i = eq + 1;
            while (i < header.Length && header[i] is ' ' or '\t') i++;
            var value = new StringBuilder();
            if (i < header.Length && header[i] == '"')
            {
                for (i++; i < header.Length && header[i] != '"'; i++)
                {
                    if (header[i] == '\\' && i + 1 < header.Length) i++;
                    value.Append(header[i]);
                }
                i++; // the closing quote
            }
            else
            {
                for (; i < header.Length && header[i] != ';'; i++) value.Append(header[i]);
            }
            if (key.Contains(';') || key.Length == 0) continue;
            yield return (key, value.ToString().Trim());
        }
    }

    /// <summary>RFC 5987: <c>charset'language'percent-encoded</c>. UTF-8 and ISO-8859-1; null when it can't be read.</summary>
    private static string? DecodeExtended(string value)
    {
        int first = value.IndexOf('\''), second = first < 0 ? -1 : value.IndexOf('\'', first + 1);
        if (second < 0) return null;
        string charset = value[..first].Trim();
        string encoded = value[(second + 1)..];
        Encoding encoding;
        if (charset.Equals("UTF-8", StringComparison.OrdinalIgnoreCase) || charset.Length == 0) encoding = new UTF8Encoding(false, true);
        else if (charset.Equals("ISO-8859-1", StringComparison.OrdinalIgnoreCase)) encoding = Encoding.Latin1;
        else return null;
        var bytes = new List<byte>(encoded.Length);
        for (int i = 0; i < encoded.Length; i++)
        {
            if (encoded[i] == '%' && i + 2 < encoded.Length && byte.TryParse(encoded.AsSpan(i + 1, 2), System.Globalization.NumberStyles.HexNumber, null, out byte b))
            {
                bytes.Add(b);
                i += 2;
            }
            else if (encoded[i] < 0x80) bytes.Add((byte)encoded[i]);
            else return null;
        }
        try { return encoding.GetString(bytes.ToArray()); }
        catch (DecoderFallbackException) { return null; }
    }

    /// <summary>
    /// Header values arrive as Latin-1, so a UTF-8 file name sent raw in <c>filename="…"</c> reads as mojibake ("Ã©" for
    /// "é"): read those bytes as UTF-8 again when they are valid UTF-8.
    /// </summary>
    private static string Latin1Repair(string value)
    {
        if (!value.Any(c => c >= 0x80) || value.Any(c => c > 0xFF)) return value;
        try { return new UTF8Encoding(false, true).GetString(Encoding.Latin1.GetBytes(value)); }
        catch (DecoderFallbackException) { return value; }
    }
}
