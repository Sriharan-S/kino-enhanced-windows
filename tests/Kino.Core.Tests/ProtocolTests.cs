using Kino.Core.Identity;
using Kino.Core.Protocol;

namespace Kino.Core.Tests;

public class ProtocolTests
{
    /// <summary>
    /// Contract tests: the canonical examples from the kino-enhanced repo (<c>protocol/examples/server</c> and
    /// <c>client</c>). Looks for KINO_PROTOCOL_DIR (CI sets it), else a sibling checkout (../kino or ../kino-enhanced).
    /// </summary>
    internal static string? ExamplesDir(string side = "server") => ProtocolSubDir(Path.Combine("examples", side));

    /// <summary>
    /// A folder of the main repo's <c>protocol</c> folder (e.g. <c>sync-vectors</c>): under KINO_PROTOCOL_DIR when set
    /// (named: a missing folder fails, never skips), else under a sibling checkout's that has it, else null.
    /// </summary>
    internal static string? ProtocolSubDir(string sub)
    {
        var env = Environment.GetEnvironmentVariable("KINO_PROTOCOL_DIR");
        if (!string.IsNullOrEmpty(env)) return Path.Combine(env, sub);

        if (RepoRoot() is not { Parent: { } parent }) return null;
        foreach (var name in new[] { "kino", "kino-enhanced" })
        {
            var p = Path.Combine(parent.FullName, name, "protocol", sub);
            if (Directory.Exists(p)) return p;
        }
        return null;
    }

    internal static DirectoryInfo? RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Kino.slnx"))) dir = dir.Parent;
        return dir;
    }

    /// <summary>The examples folder, or a failure that says where it was looked for (never a silent pass).</summary>
    private static string[] Examples(string side)
    {
        var dir = ExamplesDir(side);
        Assert.True(dir is not null && Directory.Exists(dir),
            $"The protocol's {side} examples weren't found ({dir ?? "no KINO_PROTOCOL_DIR and no sibling kino checkout"}).");
        var files = Directory.GetFiles(dir!, "*.json");
        Assert.NotEmpty(files);
        return files;
    }

    [ContractFact]
    public void Parses_all_canonical_server_examples()
    {
        foreach (var f in Examples("server"))
        {
            var msg = ServerMessage.Parse(File.ReadAllText(f));
            Assert.IsNotType<ServerMessage.Unknown>(msg);
        }
    }

    /// <summary>
    /// Fields Windows doesn't use yet still parse (2026-12-13: an item's <c>tracks</c>, feature tracks.control, and the
    /// screen's <c>youtubeQuality</c>, feature youtube.quality): the messages that carry them keep everything else.
    /// </summary>
    [ContractFact]
    public void Newer_fields_are_ignored_and_the_rest_still_parses()
    {
        var dir = ExamplesDir("server");
        Assert.NotNull(dir);
        var playlist = Assert.IsType<ServerMessage.PlaylistMsg>(ServerMessage.Parse(File.ReadAllText(Path.Combine(dir!, "playlist.json"))));
        Assert.NotEmpty(playlist.Data);
        Assert.All(playlist.Data, i => Assert.False(string.IsNullOrEmpty(i.Id)));
        var screen = Assert.IsType<ServerMessage.ScreenMsg>(ServerMessage.Parse(File.ReadAllText(Path.Combine(dir!, "screen.json"))));
        Assert.False(string.IsNullOrEmpty(screen.Data.Name));
        Assert.IsType<ServerMessage.WelcomeMsg>(ServerMessage.Parse(File.ReadAllText(Path.Combine(dir!, "welcome.json"))));
    }

    /// <summary>Client messages Windows doesn't send, and why (as the web's contract test lists them).</summary>
    private static readonly Dictionary<string, string> NotSent = new()
    {
        ["buffering"] = "the older form of status; Windows sends status: buffering",
        ["reanchor"] = "the theatre ignores it since one timeline (C-11.15); nobody re-anchors",
        ["item.tracks"] = "tracks for everyone (feature tracks.control, 2026-12-13) isn't in Kino for Windows yet",
    };

    /// <summary>
    /// Every client message in the spec is one Windows sends (found in ScreenSession.cs as <c>SendAsync("type"</c>), or
    /// is listed above as not sent; and every client example is a JSON envelope with a type and an object of data.
    /// </summary>
    [ContractFact]
    public void Sends_every_client_message_in_the_spec()
    {
        var root = RepoRoot();
        Assert.NotNull(root);
        string source = File.ReadAllText(Path.Combine(root.FullName, "src", "Kino.Core", "ScreenSession.cs"));
        var sent = System.Text.RegularExpressions.Regex.Matches(source, @"SendAsync\(\s*""([a-z.]+)""")
            .Select(m => m.Groups[1].Value).ToHashSet();

        var types = new List<string>();
        foreach (var f in Examples("client"))
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(f));
            string type = doc.RootElement.GetProperty("type").GetString()!;
            Assert.Equal(Path.GetFileNameWithoutExtension(f), type);
            if (doc.RootElement.TryGetProperty("data", out var data))
                Assert.Equal(System.Text.Json.JsonValueKind.Object, data.ValueKind);
            types.Add(type);
        }
        string[] missing = [.. types.Where(t => !sent.Contains(t) && !NotSent.ContainsKey(t))];
        string[] sentAnyway = [.. NotSent.Keys.Where(sent.Contains)]; // listed as not sent, but it is
        string[] unknown = [.. sent.Where(t => !types.Contains(t))];  // sent, but not in the spec
        Assert.Equal([], missing);
        Assert.Equal([], sentAnyway);
        Assert.Equal([], unknown);
    }

    [Fact]
    public void Welcome_fields_round_trip()
    {
        const string json = """
            {"type":"welcome","data":{"self":{"id":"a","name":"Al","device":"windows","isHost":true,"rtt":null,"buffering":false},
             "screen":{"code":"7K3QXM","name":"M","visibility":"public","maxViewers":10,"showDevices":true},
             "viewers":[],"item":null,"anchor":{"itemId":null,"state":"paused","position":0,"rate":1,"at":5,"seq":0},"serverTime":9}}
            """;
        var w = Assert.IsType<ServerMessage.WelcomeMsg>(ServerMessage.Parse(json)).Data;
        Assert.True(w.Self.IsHost);
        Assert.Equal("7K3QXM", w.Screen.Code);
        Assert.False(w.Anchor.IsPlaying);
    }

    [Fact]
    public void Features_and_now_playing_parse_and_default_on_older_theatres()
    {
        const string json = """
            {"type":"welcome","data":{"self":{"id":"a","name":"Al","device":"windows","isHost":true,"rtt":null,"buffering":false},
             "screen":{"code":"7K3QXM","name":"M","visibility":"public","maxViewers":10,"showDevices":true,"showNowPlaying":false},
             "viewers":[],"item":null,"anchor":{"itemId":null,"state":"paused","position":0,"rate":1,"at":5,"seq":0},"serverTime":9,
             "features":["name.set","lobby.nowPlaying","invite.permission"]}}
            """;
        var w = Assert.IsType<ServerMessage.WelcomeMsg>(ServerMessage.Parse(json)).Data;
        Assert.Contains(ProtocolInfo.Features.NameSet, w.Features);
        Assert.Contains(ProtocolInfo.Features.InvitePermission, w.Features);
        Assert.False(w.Screen.ShowNowPlaying);

        // An older theatre: no features, no showNowPlaying (the setting isn't offered).
        var old = Assert.IsType<ServerMessage.WelcomeMsg>(ServerMessage.Parse("""
            {"type":"welcome","data":{"self":{"id":"a","name":"Al","device":"windows","isHost":true,"rtt":null,"buffering":false},
             "screen":{"code":"7K3QXM","name":"M","visibility":"public","maxViewers":10,"showDevices":true},
             "viewers":[],"item":null,"anchor":{"itemId":null,"state":"paused","position":0,"rate":1,"at":5,"seq":0},"serverTime":9}}
            """)).Data;
        Assert.Empty(old.Features);
        Assert.Null(old.Screen.ShowNowPlaying);

        var info = System.Text.Json.JsonSerializer.Deserialize<TheatreInfo>(
            """{"id":"a","name":"A","protocol":1,"minProtocol":1,"status":"ok","time":1,"features":["name.set"]}""", ProtocolInfo.Json)!;
        Assert.Equal(["name.set"], info.Features);
    }

    [Theory]
    [InlineData("  Al   Smith ", "Al Smith")]
    [InlineData("a\tb\nc", "abc")] // control characters go first, as on the theatre
    [InlineData("x\u0007y", "xy")]
    [InlineData("   ", null)]
    [InlineData("0123456789012345678901234567890123456789", "01234567890123456789012345678901")]
    public void Names_are_cleaned_as_the_theatre_does(string raw, string? expected) =>
        Assert.Equal(expected, ScreenSession.CleanName(raw));

    [Fact]
    public void Viewer_roles_and_permissions_parse()
    {
        const string json = """
            {"type":"viewers","data":[{"id":"0f9e8d7c6b5a","name":"Bob","device":null,"isHost":false,"rtt":120,"buffering":false,
              "roles":["r1"],"coHost":2,"actingHost":true,"muted":true,"allow":["playback.skip"],"deny":["chat.gif"],
              "permissions":["playback.toggle","chat.send"]}]}
            """;
        var v = Assert.IsType<ServerMessage.ViewersMsg>(ServerMessage.Parse(json)).Data.Single();
        Assert.Equal(["r1"], v.Roles);
        Assert.Equal(2, v.CoHost);
        Assert.True(v.ActingHost && v.Muted && v.IsTimelineAuthority);
        Assert.True(v.Can(Permissions.PlaybackToggle));
        Assert.False(v.Can(Permissions.PlaybackSeek));
        Assert.Equal(["chat.gif"], v.Deny);
    }

    [Fact]
    public void Viewers_from_an_older_theatre_still_parse()
    {
        var v = Assert.IsType<ServerMessage.ViewersMsg>(ServerMessage.Parse(
            """{"type":"viewers","data":[{"id":"a","name":"A","device":"web","isHost":true,"rtt":null,"buffering":false}]}""")).Data.Single();
        Assert.Empty(v.Permissions);
        Assert.Null(v.CoHost);
    }

    [Fact]
    public void Rank_matches_the_theatre()
    {
        Role[] roles =
        [
            new("cohost", "Co-host", null, 900, [], true),
            new("viewer", "Viewer", null, 0, [], true),
            new("r1", "DJ", null, 5, [], false),
            new("r2", "Mod", null, 10, [], false),
        ];
        ViewerInfo V(bool host = false, int? coHost = null, bool acting = false, params string[] r) =>
            new("x", "x", null, host, null, false) { CoHost = coHost, ActingHost = acting, Roles = r };

        Assert.Equal(1000, Permissions.RankOf(V(host: true), roles));
        Assert.Equal(900, Permissions.RankOf(V(coHost: 1), roles));
        Assert.Equal(900, Permissions.RankOf(V(acting: true), roles));
        Assert.Equal(10, Permissions.RankOf(V(r: ["r1", "r2"]), roles));
        Assert.Equal(0, Permissions.RankOf(V(r: ["gone"]), roles));
    }

    [Fact]
    public void New_roles_stop_at_the_theatres_cap_of_20_custom_roles()
    {
        Role[] builtin = [new("cohost", "Co-host", null, 900, [], true), new("viewer", "Viewer", null, 0, [], true)];
        var custom = Enumerable.Range(1, 19).Select(i => new Role($"r{i}", $"R{i}", null, i, [], false)).ToList();
        Assert.True(Permissions.CanAddRole([.. builtin, .. custom])); // 19: one more fits (built-in roles don't count)
        custom.Add(new Role("r20", "R20", null, 20, [], false));
        Assert.False(Permissions.CanAddRole([.. builtin, .. custom]));
        Assert.Equal(20, Permissions.MaxCustomRoles);
    }

    [Fact]
    public void Unknown_types_are_tolerated()
    {
        Assert.IsType<ServerMessage.Unknown>(ServerMessage.Parse("""{"type":"future.thing","data":{"x":1}}"""));
    }

    [Fact]
    public void Tokens_are_stable_per_screen_and_differ_across_screens()
    {
        var id = DeviceIdentity.FromSecret(new byte[32]);
        Assert.Equal(id.TokenFor("screen-a"), id.TokenFor("screen-a"));
        Assert.NotEqual(id.TokenFor("screen-a"), id.TokenFor("screen-b"));
        Assert.Matches("^[0-9a-f]{64}$", id.TokenFor("screen-a"));
    }

    [Fact]
    public void Token_matches_theatre_side_hmac()
    {
        // Same derivation as protocol §3 / theatre smoke test: hex(HMAC-SHA256(secret, screenId)).
        var secret = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
        var expected = Convert.ToHexStringLower(System.Security.Cryptography.HMACSHA256.HashData(secret, "abc"u8.ToArray()));
        Assert.Equal(expected, DeviceIdentity.FromSecret(secret).TokenFor("abc"));
    }
}

/// <summary>
/// Needs the main repo's protocol examples. On a developer's PC without them it is skipped (not passed); in CI (the
/// <c>CI</c> variable, set by GitHub Actions) or with KINO_PROTOCOL_DIR set it always runs, so a missing folder fails.
/// </summary>
public sealed class ContractFactAttribute : FactAttribute
{
    public ContractFactAttribute()
    {
        bool required = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI"))
                        || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("KINO_PROTOCOL_DIR"));
        if (!required && ProtocolTests.ExamplesDir() is null)
            Skip = "The protocol examples weren't found: check out kino-enhanced next to this repo, or set KINO_PROTOCOL_DIR.";
    }
}
