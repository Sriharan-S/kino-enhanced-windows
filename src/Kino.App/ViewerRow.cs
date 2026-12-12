using Kino.Core.Protocol;
using Kino.Core.Ui;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Kino;

internal static class RoleColours
{
    public const string Host = "#9879ef"; // the brand purple (the original Kino's first seed); red read as an error

    /// <summary>Choices offered in the role editor (null = no colour).</summary>
    public static readonly (string Label, string? Hex)[] Presets =
    [
        ("None", null), ("Red", "#d64545"), ("Orange", "#e8a33d"), ("Yellow", "#d9c23a"), ("Green", "#3dae5b"),
        ("Teal", "#2fa6a0"), ("Blue", "#3d8be8"), ("Purple", "#8f5bd6"), ("Pink", "#d65ba6"),
    ];

    public static Brush Brush(string? hex)
    {
        if (hex is not { Length: 7 } || hex[0] != '#') return new SolidColorBrush(Colors.Gray);
        byte C(int i) => Convert.ToByte(hex.Substring(i, 2), 16);
        return new SolidColorBrush(Color.FromArgb(255, C(1), C(3), C(5)));
    }
}

/// <summary>
/// One viewer's card in the side panel (x:Bind source; the content is <see cref="ViewerCard"/>, owner redesign 2026-12-12):
/// name and host / co-host badge, the ping, "Change name" on your own card, the platform icon on the right.
/// </summary>
public sealed class ViewerRow
{
    /// <param name="canRename">Your own card on a theatre with <c>name.set</c>: shows "Change name" (C-3.2).</param>
    public ViewerRow(ViewerInfo viewer, IReadOnlyList<Role> roles, bool isSelf, string? quiet = null, bool canRename = false)
    {
        Viewer = viewer;
        // The device as an icon, named for screen readers and in its tooltip (C-10.3, as the web). The theatre sends null
        // when the screen's "Show devices" is off; a device Kino has no icon for is named as text.
        if (viewer.Device is { Length: > 0 } device)
        {
            DeviceName = DeviceIcons.Name(device);
            if (DeviceIcons.For(device) is { } icon) DeviceGeometry = IconPath.Geometry(icon);
        }
        Card = ViewerCard.For(viewer, roles, isSelf, canRename, quiet, DeviceName.Length > 0 ? DeviceName : null);

        var custom = roles.Where(r => !r.Builtin && viewer.Roles.Contains(r.Id)).OrderByDescending(r => r.Position).ToList();
        string? colour = viewer.IsHost ? RoleColours.Host
            : viewer.CoHost is not null || viewer.ActingHost ? roles.FirstOrDefault(r => r.Id == Permissions.CoHostRole)?.Colour
            : custom.FirstOrDefault(r => r.Colour is not null)?.Colour;
        ColourBrush = RoleColours.Brush(colour);
    }

    public ViewerInfo Viewer { get; }
    public ViewerCard Card { get; }
    public string Name => Card.Name;
    public string Badge => Card.Badge ?? "";
    public string Ping => Card.Ping;
    public string Details => Card.Details;
    public string AccessibleName => Card.AccessibleName;
    public Brush ColourBrush { get; }

    /// <summary>"Windows", "Android", "Linux", "Web browser" (or the device as sent), or "" when not shown.</summary>
    public string DeviceName { get; } = "";

    /// <summary>The device's icon, or null (no device shown, or one without an icon).</summary>
    public Geometry? DeviceGeometry { get; }

    public Visibility DeviceVisibility => DeviceGeometry is null ? Visibility.Collapsed : Visibility.Visible;
    public Visibility DeviceTextVisibility => DeviceGeometry is null && DeviceName.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility BadgeVisibility => Card.Badge is null ? Visibility.Collapsed : Visibility.Visible;
    public Visibility RenameVisibility => Card.CanRename ? Visibility.Visible : Visibility.Collapsed;
    public Visibility MutedVisibility => Card.ChatMuted ? Visibility.Visible : Visibility.Collapsed;
    public double RowOpacity => Card.Connected ? 1.0 : 0.5;

    /// <summary>The list item's name for screen readers.</summary>
    public override string ToString() => AccessibleName;
}

/// <summary>Display model for one role in the roles page (x:Bind source).</summary>
public sealed class RoleRow(Role role)
{
    public Role Role { get; } = role;
    public string Name => Role.Name;

    public string Detail => Role.Id switch
    {
        Permissions.CoHostRole => "Built-in · every permission · set by the host",
        Permissions.ViewerRole => $"Built-in · everyone · {Role.Permissions.Length} permissions",
        _ => $"Rank {Role.Position} · {Role.Permissions.Length} permission{(Role.Permissions.Length == 1 ? "" : "s")}",
    };

    public Brush ColourBrush => RoleColours.Brush(Role.Colour);
}
