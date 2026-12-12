using System.Text.Json;
using System.Text.Json.Serialization;

namespace Kino.Core.Protocol;

/// <summary>Kino protocol v1 wire types. Spec: kino-enhanced/protocol/README.md.</summary>
public static class ProtocolInfo
{
    public const int Version = 1;

    /// <summary>Additive theatre features (<c>features</c> in <c>/info</c> and <c>welcome</c>): used only when listed.</summary>
    public static class Features
    {
        /// <summary>Change your display name while in a screen (C-3.2).</summary>
        public const string NameSet = "name.set";

        /// <summary>The "show what's playing in the lobby" screen setting (C-4.8).</summary>
        public const string LobbyNowPlaying = "lobby.nowPlaying";

        /// <summary>Only <c>screen.invite</c> holders get the current code (C-6.11, protocol §4.5).</summary>
        public const string InvitePermission = "invite.permission";

        /// <summary><c>react</c> takes any single emoji, not just the legacy eight (2026-12-12): the emoji picker shows.</summary>
        public const string ReactEmoji = "react.emoji";
    }

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}

public sealed record Anchor(string? ItemId, string State, double Position, double Rate, double At, long Seq)
{
    public bool IsPlaying => State == "playing";

    /// <summary>Expected media position (s) at theatre time <paramref name="nowMs"/>.</summary>
    public double ExpectedAt(double nowMs) =>
        !IsPlaying || nowMs <= At ? Position : Position + Rate * (nowMs - At) / 1000.0;
}

public sealed record Item(string Id, string Kind, string Name, double? Duration, string? Url)
{
    public bool IsLocal => Kind == "local";
    public bool IsYouTube => Kind == "youtube";
}

public sealed record ViewerInfo(string Id, string Name, string? Device, bool IsHost, double? Rtt, bool Buffering)
{
    /// <summary>Custom role ids.</summary>
    public string[] Roles { get; init; } = [];

    /// <summary>1-based co-host priority, or null.</summary>
    public int? CoHost { get; init; }

    /// <summary>Standing in for the absent host.</summary>
    public bool ActingHost { get; init; }

    public bool Muted { get; init; }

    /// <summary>Per-viewer overrides: deny beats allow beats roles.</summary>
    public string[] Allow { get; init; } = [];
    public string[] Deny { get; init; } = [];

    /// <summary>Effective permissions, computed by the theatre.</summary>
    public string[] Permissions { get; init; } = [];

    /// <summary>False while their connection has dropped and they are in the reconnect grace period.</summary>
    public bool Connected { get; init; } = true;

    /// <summary>"sync", "catching", "buffering", "mismatch", "waiting" or "nofile" (spec §12).</summary>
    public string Status { get; init; } = "sync";

    public bool Can(string permission) => Permissions.Contains(permission);

    /// <summary>Defines the timeline: the host, or the acting host while the host is away.</summary>
    public bool IsTimelineAuthority => IsHost || ActingHost;
}

public sealed record Role(string Id, string Name, string? Colour, int Position, string[] Permissions, bool Builtin);

public sealed record ScreenInfo(string Code, string Name, string Visibility, int MaxViewers, bool ShowDevices)
{
    public bool Hidden { get; init; }
    public bool AutoAdvance { get; init; } = true;

    /// <summary>"keep" playing while someone buffers, or "wait" for everyone (spec §14.10).</summary>
    public string BufferingPolicy { get; init; } = "keep";

    /// <summary>The lobby shows the current item's title (public screens; C-4.8). Null on theatres without
    /// <c>lobby.nowPlaying</c>: the setting isn't offered there.</summary>
    public bool? ShowNowPlaying { get; init; }

    public bool IsPrivate => Visibility == "private";
}

public sealed record Welcome(ViewerInfo Self, ScreenInfo Screen, ViewerInfo[] Viewers, Item? Item, Anchor Anchor, double ServerTime)
{
    public Role[] Roles { get; init; } = [];
    public CoHostInfo[] CoHosts { get; init; } = [];
    public Item[] Playlist { get; init; } = [];
    public ChatMessage[] Chat { get; init; } = [];
    public SubMeta[] Subs { get; init; } = [];
    public ReadyCheck? Ready { get; init; }
    public string[]? Hold { get; init; }

    /// <summary>Additive features of this theatre (<see cref="ProtocolInfo.Features"/>); empty on older theatres.</summary>
    public string[] Features { get; init; } = [];
}

/// <summary>A ready check (spec §14.14). Answers are by viewer id.</summary>
public sealed record ReadyCheck(long Id, string By, double Deadline, Dictionary<string, bool> Answers, bool Done);

/// <summary>A shared subtitle file for one playlist item (contents are fetched over HTTP).</summary>
public sealed record SubMeta(string Id, string ItemId, string Name, string Format, long Size, string From, string FromName);

public sealed record Gif(string Url, int? Width, int? Height, string? Title);

/// <summary>A chat line: kind is "text", "gif" or "system" (joins, leaves, roles, handover, now playing).</summary>
public sealed record ChatMessage(long Id, double At, string Kind, string? From, string? Name, string? Text, Gif? Gif)
{
    public bool IsSystem => Kind == "system";
}

public sealed record Reaction(string From, string Name, string Emoji);

/// <summary>A co-host in priority order, present or not.</summary>
public sealed record CoHostInfo(string Id, string Name);

public sealed record Pong(double T0, double Ts);

public sealed record ServerError(string Code, string Message);

// ---- HTTP API ---------------------------------------------------------------------------

public sealed record TheatreInfo(string Id, string Name, int Protocol, int MinProtocol, string Status, double Time)
{
    /// <summary>Additive features (<see cref="ProtocolInfo.Features"/>); empty on older theatres.</summary>
    public string[] Features { get; init; } = [];
}

public sealed record CreateScreenRequest(string Name, string Visibility, string? Password = null, bool? Hidden = null, int? MaxViewers = null);

public sealed record CreateScreenResponse(string Theatre, string Code, string ScreenId, string Claim);

public sealed record ResolveResponse(string Code, string ScreenId, string Name, string Visibility, bool RequiresPassword);

public sealed record LobbyScreen(string Code, string Name, string Visibility, int Viewers, int MaxViewers, string? Host)
{
    /// <summary>The current item's title while the host shows it (public screens only, C-4.8); null or absent otherwise.</summary>
    public string? NowPlaying { get; init; }
}

public sealed record LobbyResponse(TheatreRef Theatre, LobbyScreen[] Screens);

public sealed record TheatreRef(string Id, string Name);

/// <summary>A decoded theatre → client message. Unknown types are kept (and ignored) for forward compatibility.</summary>
public abstract record ServerMessage
{
    public sealed record WelcomeMsg(Welcome Data) : ServerMessage;
    public sealed record PongMsg(Pong Data) : ServerMessage;
    public sealed record AnchorMsg(Anchor Data) : ServerMessage;
    public sealed record ItemMsg(Item? Data) : ServerMessage;
    public sealed record ViewersMsg(ViewerInfo[] Data) : ServerMessage;
    public sealed record RolesMsg(Role[] Data) : ServerMessage;
    public sealed record CoHostsMsg(CoHostInfo[] Data) : ServerMessage;
    public sealed record ScreenMsg(ScreenInfo Data) : ServerMessage;
    public sealed record PlaylistMsg(Item[] Data) : ServerMessage;
    public sealed record ChatMsg(ChatMessage Data) : ServerMessage;
    public sealed record ReactMsg(Reaction Data) : ServerMessage;
    public sealed record SubsMsg(SubMeta[] Data) : ServerMessage;
    public sealed record ReadyMsg(ReadyCheck? Data) : ServerMessage;
    public sealed record HoldMsg(string[]? Data) : ServerMessage;
    public sealed record ErrorMsg(ServerError Data) : ServerMessage;
    public sealed record Unknown(string Type) : ServerMessage;

    public static ServerMessage Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        string type = root.GetProperty("type").GetString() ?? "";
        var data = root.TryGetProperty("data", out var d) ? d : default;
        var o = ProtocolInfo.Json;

        return type switch
        {
            "welcome" => new WelcomeMsg(data.Deserialize<Welcome>(o)!),
            "pong" => new PongMsg(data.Deserialize<Pong>(o)!),
            "anchor" => new AnchorMsg(data.Deserialize<Anchor>(o)!),
            "item" => new ItemMsg(data.ValueKind == JsonValueKind.Null ? null : data.Deserialize<Item>(o)),
            "viewers" => new ViewersMsg(data.Deserialize<ViewerInfo[]>(o)!),
            "roles" => new RolesMsg(data.Deserialize<Role[]>(o)!),
            "cohosts" => new CoHostsMsg(data.Deserialize<CoHostInfo[]>(o)!),
            "screen" => new ScreenMsg(data.Deserialize<ScreenInfo>(o)!),
            "playlist" => new PlaylistMsg(data.Deserialize<Item[]>(o)!),
            "chat" => new ChatMsg(data.Deserialize<ChatMessage>(o)!),
            "react" => new ReactMsg(data.Deserialize<Reaction>(o)!),
            "subs" => new SubsMsg(data.Deserialize<SubMeta[]>(o)!),
            "ready" => new ReadyMsg(data.ValueKind == JsonValueKind.Null ? null : data.Deserialize<ReadyCheck>(o)),
            "hold" => new HoldMsg(data.ValueKind == JsonValueKind.Null ? null : data.Deserialize<string[]>(o)),
            "error" => new ErrorMsg(data.Deserialize<ServerError>(o)!),
            _ => new Unknown(type),
        };
    }
}
