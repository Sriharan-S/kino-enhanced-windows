namespace Kino.Core;

/// <summary>What the lobby says when a screen ends for you (C-19.2): kicked, banned, closed, replaced or given up on.</summary>
public static class SessionEnd
{
    /// <param name="reason">
    /// <see cref="ScreenSession.Closed"/>'s reason: an error code ("closed", "kicked", "full"…), the theatre's close reason
    /// for a newer connection ("replaced by a newer connection"), or "couldn't reconnect (…)".
    /// </param>
    public static string Describe(string reason) => reason switch
    {
        _ when reason.StartsWith("couldn't reconnect", StringComparison.Ordinal) =>
            "The connection to the screen dropped and couldn't be restored within a minute.",
        _ when reason.Contains("replaced", StringComparison.OrdinalIgnoreCase) =>
            "You opened this screen again somewhere else with the same profile, so this window left it.",
        "closed" or "not_found" => "The screen has closed.",
        "kicked" => "You were removed from the screen.",
        "banned" => "You're banned from this screen.",
        "full" => "The screen is full.",
        "update_required" => "This version of Kino is too old for the theatre. Download the latest version.",
        _ => $"You left the screen ({reason}).",
    };
}
