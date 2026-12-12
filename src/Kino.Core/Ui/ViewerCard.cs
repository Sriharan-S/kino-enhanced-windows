using System.Globalization;
using Kino.Core.Protocol;

namespace Kino.Core.Ui;

/// <summary>
/// One viewer in the side panel as a card (owner redesign 2026-12-12): line 1 the name and a "host" or "co-host" badge,
/// line 2 the ping as plain text ("42 ms", no dots), line 3 "Change name" on your own card (theatres with
/// <c>name.set</c>), and the platform icon on the right. Who else they are (custom roles, sync status, chat muted or
/// quietened here) is in the card's tooltip and its accessible name.
/// </summary>
public sealed record ViewerCard
{
    public required string Name { get; init; }

    /// <summary>"host", "co-host" or null.</summary>
    public string? Badge { get; init; }

    /// <summary>Line 2: "42 ms", "– ms", or "reconnecting…" while their connection is down.</summary>
    public required string Ping { get; init; }

    /// <summary>Line 3 on your own card only, where the theatre lets you change your name in a screen.</summary>
    public bool CanRename { get; init; }

    /// <summary>Muted in the screen's chat by a moderator (the marker after the name).</summary>
    public bool ChatMuted { get; init; }

    /// <summary>Dimmed while their connection is down.</summary>
    public bool Connected { get; init; } = true;

    /// <summary>The device as sent ("windows", "android", …), or null when the screen hides devices.</summary>
    public string? Device { get; init; }

    /// <summary>Everything else worth knowing, for the tooltip: roles, the sync status, what you quietened.</summary>
    public required string Details { get; init; }

    /// <summary>What a screen reader says for the card.</summary>
    public required string AccessibleName { get; init; }

    /// <param name="deviceName">"Windows", "Android", … for the device (the caller's names), or null.</param>
    /// <param name="quiet">"mute" or "hide": pop-ups muted or chat hidden on this PC.</param>
    public static ViewerCard For(ViewerInfo viewer, IReadOnlyList<Role> roles, bool isSelf, bool canRename = false,
        string? quiet = null, string? deviceName = null)
    {
        string name = viewer.Name + (isSelf ? " (you)" : "");
        string? badge = viewer.IsHost ? "host" : viewer.CoHost is not null || viewer.ActingHost ? "co-host" : null;
        string ping = !viewer.Connected ? "reconnecting…"
            : viewer.Rtt is double rtt && double.IsFinite(rtt) ? string.Create(CultureInfo.InvariantCulture, $"{rtt:0} ms")
            : "– ms";

        var details = new List<string>();
        if (viewer.ActingHost) details.Add("acting host");
        if (viewer.CoHost is int n) details.Add($"co-host #{n}");
        details.AddRange(roles.Where(r => !r.Builtin && viewer.Roles.Contains(r.Id)).OrderByDescending(r => r.Position).Select(r => r.Name));
        if (viewer.Connected) details.Add(StatusText(viewer.Status));
        if (viewer.Muted) details.Add("chat-muted");
        if (quiet == "mute") details.Add("pop-ups muted");
        if (quiet == "hide") details.Add("chat hidden");
        if (deviceName is { Length: > 0 } d) details.Add(d);

        var spoken = new List<string> { name };
        if (badge is not null) spoken.Add(badge);
        spoken.Add(viewer.Connected ? $"ping {ping}" : ping);
        spoken.AddRange(details);
        return new ViewerCard
        {
            Name = name,
            Badge = badge,
            Ping = ping,
            CanRename = isSelf && canRename,
            ChatMuted = viewer.Muted,
            Connected = viewer.Connected,
            Device = viewer.Device is { Length: > 0 } device ? device : null,
            Details = string.Join(" · ", details),
            AccessibleName = string.Join(", ", spoken),
        };
    }

    /// <summary>The sync status in words (spec §12).</summary>
    public static string StatusText(string? status) => status switch
    {
        "catching" => "catching up",
        "buffering" => "buffering",
        "mismatch" => "file differs",
        "waiting" => "waiting",
        "nofile" => "no file",
        _ => "in sync",
    };
}
