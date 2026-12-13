using Kino.Core.Protocol;

namespace Kino.Core.Chat;

/// <summary>
/// The chat list's grouping (owner request 2026-12-13): someone's messages in a row, each within
/// <see cref="GroupGapMs"/> of the one before, share one header (their initial in their colour, their name and the
/// time), so a conversation reads as blocks instead of a name on every line. A system notice (joins, leaves, renames)
/// is a compact line of its own and ends a group; so does a new day.
/// </summary>
public static class ChatGroups
{
    /// <summary>Messages further apart than this start a new group.</summary>
    public const double GroupGapMs = 5 * 60_000;

    /// <summary><paramref name="message"/> continues <paramref name="previous"/>'s group (no header of its own).</summary>
    public static bool Continues(ChatMessage? previous, ChatMessage message, TimeZoneInfo? zone = null)
    {
        if (previous is null || previous.IsSystem || message.IsSystem) return false;
        if (previous.From is null || previous.From != message.From) return false;
        if (message.At - previous.At > GroupGapMs || message.At < previous.At) return false;
        zone ??= TimeZoneInfo.Local;
        DateTime Day(double at) => TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds((long)at), zone).Date;
        return Day(previous.At) == Day(message.At);
    }
}
