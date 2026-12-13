using Kino.Core.Protocol;

namespace Kino.Core.Ui;

/// <summary>
/// The host leaving without closing the screen (owner request 2026-12-13, 0.6.1), as the theatre handles it
/// (theatre/src/screen.ts): the first co-host present, in priority order, stands in for the host while they're away; with
/// no co-host present the screen closes <see cref="HostAbsentMinutes"/> minutes after the host (and every co-host) left
/// unless one comes back, and an empty screen closes after <see cref="EmptyMinutes"/>. Kino asks first, saying which.
/// </summary>
public static class HostLeave
{
    /// <summary>The theatre's HOST_ABSENT_TTL_MS (15 minutes).</summary>
    public const int HostAbsentMinutes = 15;

    /// <summary>The theatre's EMPTY_SCREEN_TTL_MS (5 minutes).</summary>
    public const int EmptyMinutes = 5;

    public const string Title = "Leave the screen?";
    public const string Yes = "Leave";

    /// <summary>
    /// The co-host who takes over: the first in <paramref name="coHosts"/> (priority order) who is in the screen
    /// (connected or within their reconnect grace, as the theatre counts them), never <paramref name="selfId"/>.
    /// </summary>
    public static CoHostInfo? TakesOver(IReadOnlyList<CoHostInfo> coHosts, IReadOnlyList<ViewerInfo> viewers, string? selfId)
    {
        var present = viewers.Where(v => v.Id != selfId).Select(v => v.Id).ToHashSet();
        return coHosts.FirstOrDefault(c => present.Contains(c.Id));
    }

    /// <summary>The confirmation's words.</summary>
    public static string Text(string? coHostName, bool othersPresent) =>
        coHostName is { Length: > 0 } name ? $"{name} will take over while you're away."
        : othersPresent ? $"It closes in {HostAbsentMinutes} minutes if you don't come back."
        : $"It closes in {EmptyMinutes} minutes if no one comes back.";
}
