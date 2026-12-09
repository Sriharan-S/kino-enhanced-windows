using Kino.Core.Identity;
using Kino.Core.Net;
using Kino.Core.Protocol;

namespace Kino.Core.Tests;

/// <summary>
/// End-to-end checks against a real theatre. Opt-in: set KINO_LIVE_THEATRE to its URL, e.g.
/// <c>$env:KINO_LIVE_THEATRE="https://kino-aurora.srie.workers.dev"</c> or <c>http://127.0.0.1:8787</c>.
/// Without it, they are reported as skipped ([LiveFact]).
/// </summary>
public class LiveTheatreTests
{
    private static readonly string? Url = Environment.GetEnvironmentVariable("KINO_LIVE_THEATRE");

    [LiveFact]
    public async Task Private_screen_rejects_wrong_password_and_accepts_right_one()
    {
        if (Url is null) return;
        var api = new TheatreApi(new Uri(Url));
        var host = DeviceIdentity.LoadOrCreate("test-live-host");
        var viewer = DeviceIdentity.LoadOrCreate("test-live-viewer");

        var (hostSession, created) = await ScreenSession.CreateAsync(api, host, new SimPlayer(),
            new CreateScreenRequest("Live test", "private", "letmein1", Hidden: true), "Host");
        await using var _ = hostSession;
        Assert.True(hostSession.IsHost);

        var network = new TheatreNetwork([new("live", "Live", Url)]);
        var (found, _) = await network.ResolveAsync(created.Code);
        Assert.NotNull(found);
        Assert.True(found.Screen.RequiresPassword);

        var lobby = await api.LobbyAsync();
        Assert.DoesNotContain(lobby!.Screens, s => s.Code == created.Code); // hidden private screens aren't listed

        var wrong = await Assert.ThrowsAsync<TheatreException>(() =>
            ScreenSession.JoinResolvedAsync(found.Api, viewer, new SimPlayer(), found.Screen, "Viewer", "nope"));
        Assert.Equal("wrong_password", wrong.Code);

        await using var joined = await ScreenSession.JoinResolvedAsync(found.Api, viewer, new SimPlayer(), found.Screen, "Viewer", "letmein1");
        Assert.False(joined.IsHost);
        Assert.Equal(2, joined.Viewers.Count);
    }

    [LiveFact]
    public async Task Co_host_takes_over_the_timeline_while_the_host_is_away()
    {
        if (Url is null) return;
        var api = new TheatreApi(new Uri(Url));
        var hostId = DeviceIdentity.LoadOrCreate("test-live-host");
        var coId = DeviceIdentity.LoadOrCreate("test-live-viewer");

        var (host, created) = await ScreenSession.CreateAsync(api, hostId, new SimPlayer(), new CreateScreenRequest("Handover test", "public"), "Host");
        var resolved = (await api.ResolveAsync(created.Code))!;
        await using var co = await ScreenSession.JoinResolvedAsync(api, coId, new SimPlayer(), resolved, "Co");
        Assert.False(co.IsTimelineAuthority);

        await WaitFor(co, () => co.Viewers.Count == 2);
        await host.SetCoHostAsync(co.Self!.Id, true);
        await WaitFor(co, () => co.Self?.CoHost == 1);
        Assert.True(co.Can(Permissions.ViewersKick)); // co-hosts get every permission
        Assert.False(co.IsTimelineAuthority);

        await host.DisposeAsync(); // host leaves
        await WaitFor(co, () => co.Self?.ActingHost == true);
        Assert.True(co.IsTimelineAuthority); // the acting host runs the controls now

        await using var back = await ScreenSession.JoinResolvedAsync(api, hostId, new SimPlayer(), resolved, "Host");
        Assert.True(back.IsHost);
        await WaitFor(co, () => co.Self?.ActingHost == false);
        Assert.False(co.IsTimelineAuthority);
        await back.CloseScreenAsync();
    }

    [LiveFact]
    public async Task A_resync_round_that_sees_the_RTT_jump_runs_a_full_burst_instead()
    {
        if (Url is null) return;
        var api = new TheatreApi(new Uri(Url));
        var (host, _) = await ScreenSession.CreateAsync(api, DeviceIdentity.LoadOrCreate("test-live-host"), new SimPlayer(),
            new CreateScreenRequest("RTT jump test", "public"), "Host");
        await using var _session = host;
        host.PingHeadStartForTestMs = 50; // a path at least 50 ms long, whatever the theatre (CI's is local, about 1 ms)
        host.Clock.SetCommittedRttForTest(1); // as if the last commit had measured 1 ms: the 50 ms path is a jump (C-11.4)
        await host.ResyncNowAsync();
        Assert.Equal(1, host.RttJumpBursts);
        Assert.True(host.Clock.RttMs > 1); // the full burst committed the real path
        await host.ResyncNowAsync(); // within 10 s: an ordinary round, committed
        Assert.Equal(1, host.RttJumpBursts);
    }

    [LiveFact]
    public async Task A_long_gap_between_ticks_runs_a_full_clock_burst()
    {
        if (Url is null) return;
        var api = new TheatreApi(new Uri(Url));
        var (host, _) = await ScreenSession.CreateAsync(api, DeviceIdentity.LoadOrCreate("test-live-host"), new SimPlayer(),
            new CreateScreenRequest("Gap test", "public"), "Host");
        await using var _session = host;
        host.SimulateTickGap(10_000); // as if the PC slept for 10 s (C-11.23)
        await WaitFor(host, () => host.GapBursts == 1);
        await Task.Delay(3000); // 8 pings, then the commit
        Assert.True(host.Clock.IsSynced);
        Assert.Equal(1, host.GapBursts);
    }

    [LiveFact]
    public async Task Network_drop_reconnects_silently_and_kick_does_not()
    {
        if (Url is null) return;
        var api = new TheatreApi(new Uri(Url));
        var (host, created) = await ScreenSession.CreateAsync(api, DeviceIdentity.LoadOrCreate("test-live-host"), new SimPlayer(),
            new CreateScreenRequest("Reconnect test", "private", "pw123456"), "Host");
        await using var _ = host;
        var resolved = (await api.ResolveAsync(created.Code))!;
        await using var viewer = await ScreenSession.JoinResolvedAsync(api, DeviceIdentity.LoadOrCreate("test-live-viewer"), new SimPlayer(), resolved, "Viewer", "pw123456");
        string id = viewer.Self!.Id;

        int reconnecting = 0, reconnected = 0;
        string? closed = null;
        viewer.Reconnecting += () => reconnecting++;
        viewer.Reconnected += () => reconnected++;
        viewer.Closed += r => closed = r;

        viewer.SimulateNetworkDrop();
        await WaitFor(host, () => reconnected == 1); // no password needed: the theatre remembers this viewer
        Assert.Equal(1, reconnecting);
        Assert.Null(closed);
        await WaitFor(host, () => host.Viewers.Any(v => v.Id == id && v.Connected));

        // Settings and code changes reach everyone.
        await host.UpdateSettingsAsync(name: "Renamed", maxViewers: 6);
        await WaitFor(viewer, () => viewer.Screen?.Name == "Renamed" && viewer.Screen.MaxViewers == 6);
        string oldCode = host.Code;
        await host.RegenerateCodeAsync();
        await WaitFor(host, () => host.Code != oldCode);
        Assert.Null(await api.ResolveAsync(oldCode));
        Assert.Equal(oldCode, viewer.Code); // only screen.invite holders get the new code (protocol §4.5)

        await host.KickAsync(id);
        await WaitFor(host, () => closed is not null);
        Assert.Equal("kicked", closed);
        Assert.Equal(1, reconnecting); // a kick is final: no reconnect attempt
        await host.CloseScreenAsync();
    }

    [LiveFact]
    public async Task Playlist_reaches_everyone_and_advances_on_the_theatre()
    {
        if (Url is null) return;
        var api = new TheatreApi(new Uri(Url));
        var (host, created) = await ScreenSession.CreateAsync(api, DeviceIdentity.LoadOrCreate("test-live-host"), new SimPlayer(),
            new CreateScreenRequest("Playlist test", "public"), "Host");
        await using var _ = host;
        await using var viewer = await ScreenSession.JoinResolvedAsync(api, DeviceIdentity.LoadOrCreate("test-live-viewer"), new SimPlayer(),
            (await api.ResolveAsync(created.Code))!, "Viewer");

        await host.AddToPlaylistAsync([ScreenSession.NewItem.Local("EP 1.mkv", 2), ScreenSession.NewItem.Local("EP 2.mkv", 600)]);
        await WaitFor(viewer, () => viewer.Playlist.Count == 2 && viewer.CurrentItem?.Name == "EP 1.mkv");

        await host.PlayItemAsync(viewer.Playlist[0].Id);
        await WaitFor(viewer, () => viewer.CurrentItem?.Name == "EP 2.mkv" && viewer.Engine.Anchor?.IsPlaying == true); // after ~2 s

        await viewer.SkipAsync(next: false); // viewers can't skip
        await host.CloseScreenAsync();
    }

    [LiveFact]
    public async Task Shared_subtitles_reach_viewers_intact()
    {
        if (Url is null) return;
        var api = new TheatreApi(new Uri(Url));
        var (host, created) = await ScreenSession.CreateAsync(api, DeviceIdentity.LoadOrCreate("test-live-host"), new SimPlayer(),
            new CreateScreenRequest("Subs test", "public"), "Host");
        await using var _ = host;
        await using var viewer = await ScreenSession.JoinResolvedAsync(api, DeviceIdentity.LoadOrCreate("test-live-viewer"), new SimPlayer(),
            (await api.ResolveAsync(created.Code))!, "Viewer");
        await host.AddToPlaylistAsync([ScreenSession.NewItem.Local("EP 1.mkv", 1400)]);
        await WaitFor(host, () => host.Playlist.Count == 1);

        string srt = "1\n00:00:01,000 --> 00:00:03,000\nHéllo, ünïcode ✓\n";
        string path = Path.Combine(Path.GetTempPath(), $"kino-{Guid.NewGuid():N}.en.srt");
        await File.WriteAllTextAsync(path, srt);
        try
        {
            var meta = await host.ShareSubtitleAsync(host.Playlist[0].Id, path);
            await WaitFor(viewer, () => viewer.Subs.Any(s => s.Id == meta.Id));
            byte[] got = await viewer.DownloadSubtitleAsync(viewer.Subs.Single());
            Assert.Equal(srt, System.Text.Encoding.UTF8.GetString(got));

            var denied = await Assert.ThrowsAsync<TheatreException>(() => viewer.ShareSubtitleAsync(host.Playlist[0].Id, path));
            Assert.Equal(403, denied.Status); // viewers lack subtitles.share by default
        }
        finally
        {
            File.Delete(path);
            await host.CloseScreenAsync();
        }
    }

    [LiveFact]
    public async Task Buffering_viewer_holds_the_screen_and_ready_checks_tally()
    {
        if (Url is null) return;
        var api = new TheatreApi(new Uri(Url));
        var (host, created) = await ScreenSession.CreateAsync(api, DeviceIdentity.LoadOrCreate("test-live-host"), new SimPlayer { Pos = 0 },
            new CreateScreenRequest("Hold test", "public"), "Host");
        await using var _ = host;
        var viewerPlayer = new SimPlayer();
        await using var viewer = await ScreenSession.JoinResolvedAsync(api, DeviceIdentity.LoadOrCreate("test-live-viewer"), viewerPlayer,
            (await api.ResolveAsync(created.Code))!, "Viewer");

        await host.SetBufferingPolicyAsync(waitForEveryone: true);
        await host.AddToPlaylistAsync([ScreenSession.NewItem.Local("Movie.mkv", 6000)]);
        await WaitFor(host, () => host.Playlist.Count == 1 && host.Screen?.BufferingPolicy == "wait");
        await host.PlayItemAsync(host.Playlist[0].Id);
        await WaitFor(host, () => host.Engine.Anchor?.IsPlaying == true);

        viewerPlayer.Buffering = true; // the viewer's engine sees it; after 2 s the session reports "buffering"
        await WaitFor(host, () => host.Hold is ["Viewer"]);
        Assert.False(host.Engine.Anchor!.IsPlaying);
        Assert.Equal("buffering", host.Viewers.Single(v => v.Name == "Viewer").Status);

        viewerPlayer.Buffering = false;
        await WaitFor(host, () => host.Hold is null && host.Engine.Anchor?.IsPlaying == true);

        await host.StartReadyCheckAsync();
        await WaitFor(viewer, () => viewer.Ready is { Done: false });
        await viewer.AnswerReadyAsync(viewer.Ready!.Id, ready: true);
        await WaitFor(host, () => host.Ready is { Done: true });
        Assert.Equal(2, host.Ready!.Answers.Count(a => a.Value));
        await host.CloseScreenAsync();
    }

    [LiveFact]
    public async Task A_drop_during_the_joins_clock_burst_reconnects_instead_of_going_quiet()
    {
        if (Url is null) return;
        var api = new TheatreApi(new Uri(Url));
        var (host, created) = await ScreenSession.CreateAsync(api, DeviceIdentity.LoadOrCreate("test-live-host"), new SimPlayer(),
            new CreateScreenRequest("Join drop test", "public"), "Host");
        await using var _host = host;
        var resolved = (await api.ResolveAsync(created.Code))!;

        // The connection drops right after the welcome, while the join's clock burst runs.
        ScreenSession.DropAfterWelcomeForTest.Value = s => s.SimulateNetworkDrop();
        ScreenSession viewer;
        try { viewer = await ScreenSession.JoinResolvedAsync(api, DeviceIdentity.LoadOrCreate("test-live-viewer"), new SimPlayer(), resolved, "Viewer"); }
        finally { ScreenSession.DropAfterWelcomeForTest.Value = null; }
        await using var _viewer = viewer;
        int reconnected = 0;
        viewer.Reconnected += () => Interlocked.Increment(ref reconnected);

        await WaitFor(viewer, () => Volatile.Read(ref reconnected) == 1); // it used to stay offline, looking joined
        await host.SeekAsync(150);
        await WaitFor(viewer, () => (viewer.Engine.Anchor?.Position ?? 0) >= 150); // and it hears the screen again
    }

    [LiveFact]
    public async Task A_refused_reconnect_reports_closed_once()
    {
        if (Url is null) return;
        var api = new TheatreApi(new Uri(Url));
        var (host, created) = await ScreenSession.CreateAsync(api, DeviceIdentity.LoadOrCreate("test-live-host"), new SimPlayer(),
            new CreateScreenRequest("Closed once test", "public"), "Host");
        await using var _host = host;
        var resolved = (await api.ResolveAsync(created.Code))!;
        await using var viewer = await ScreenSession.JoinResolvedAsync(api, DeviceIdentity.LoadOrCreate("test-live-viewer"), new SimPlayer(), resolved, "Viewer");
        await WaitFor(host, () => host.Viewers.Count == 2);
        var reasons = new System.Collections.Concurrent.ConcurrentQueue<string>();
        viewer.Closed += reasons.Enqueue;

        string id = viewer.Self!.Id;
        viewer.SimulateNetworkDrop(); // the viewer reconnects after 300 ms…
        await host.BanAsync(id);      // …and is refused: banned
        await WaitFor(viewer, () => !reasons.IsEmpty);
        await Task.Delay(2000); // a second report would come straight after the first
        Assert.Equal(["banned"], reasons.ToArray());
    }

    [LiveFact]
    public async Task Clock_bursts_run_one_at_a_time()
    {
        if (Url is null) return;
        var api = new TheatreApi(new Uri(Url));
        var (host, _) = await ScreenSession.CreateAsync(api, DeviceIdentity.LoadOrCreate("test-live-host"), new SimPlayer(),
            new CreateScreenRequest("Burst guard test", "public"), "Host");
        await using var _host = host;
        int before = host.BurstsRun;
        await Task.WhenAll(host.ResyncNowAsync(), host.ResyncNowAsync(), host.ResyncNowAsync());
        Assert.Equal(before + 1, host.BurstsRun); // the other two were dropped, not mixed into the same commit
    }

    [LiveFact]
    public async Task Leaving_switches_the_sync_engine_off()
    {
        if (Url is null) return;
        var api = new TheatreApi(new Uri(Url));
        var (host, _) = await ScreenSession.CreateAsync(api, DeviceIdentity.LoadOrCreate("test-live-host"), new SimPlayer(),
            new CreateScreenRequest("Engine off test", "public"), "Host");
        Assert.True(host.Engine.Enabled);
        await host.CloseScreenAsync();
        await host.DisposeAsync();
        Assert.False(host.Engine.Enabled); // the player is no longer driven by a screen it left
    }

    [LiveFact]
    public async Task A_new_name_reaches_everyone_and_survives_a_reconnect()
    {
        if (Url is null) return;
        var api = new TheatreApi(new Uri(Url));
        var (host, created) = await ScreenSession.CreateAsync(api, DeviceIdentity.LoadOrCreate("test-live-host"), new SimPlayer(),
            new CreateScreenRequest("Rename test", "public"), "Host");
        await using var _ = host;
        var resolved = (await api.ResolveAsync(created.Code))!;
        await using var viewer = await ScreenSession.JoinResolvedAsync(api, DeviceIdentity.LoadOrCreate("test-live-viewer"), new SimPlayer(), resolved, "Before");
        Assert.True(viewer.Supports(ProtocolInfo.Features.NameSet));

        Assert.True(await viewer.SetNameAsync("  After   now "));
        Assert.Equal("After now", viewer.DisplayName);
        await WaitFor(host, () => host.Viewers.Any(v => v.Name == "After now"));
        await WaitFor(host, () => host.Chat.Any(m => m.IsSystem && m.Text?.Contains("is now called") == true));

        // The reconnect's hello carries the new name, so it isn't set back.
        var back = new TaskCompletionSource();
        viewer.Reconnected += () => back.TrySetResult();
        viewer.SimulateNetworkDrop();
        await back.Task.WaitAsync(TimeSpan.FromSeconds(20));
        await WaitFor(viewer, () => viewer.Self?.Name == "After now");
        Assert.DoesNotContain(host.Viewers, v => v.Name == "Before");
        await host.CloseScreenAsync();
    }

    [LiveFact]
    public async Task Only_invite_holders_get_a_new_code_and_the_others_still_reconnect()
    {
        if (Url is null) return;
        var api = new TheatreApi(new Uri(Url));
        var (host, created) = await ScreenSession.CreateAsync(api, DeviceIdentity.LoadOrCreate("test-live-host"), new SimPlayer(),
            new CreateScreenRequest("Invite test", "public"), "Host");
        await using var _ = host;
        var resolved = (await api.ResolveAsync(created.Code))!;
        await using var viewer = await ScreenSession.JoinResolvedAsync(api, DeviceIdentity.LoadOrCreate("test-live-viewer"), new SimPlayer(), resolved, "Viewer");
        Assert.True(host.CanInvite);
        Assert.False(viewer.CanInvite); // the Viewer role has no screen.invite by default

        await host.RegenerateCodeAsync();
        await WaitFor(host, () => host.Code != created.Code);
        await Task.Delay(500);
        Assert.Equal(created.Code, viewer.Code); // never sent the new code (protocol §4.5)

        var back = new TaskCompletionSource();
        viewer.Reconnected += () => back.TrySetResult();
        viewer.SimulateNetworkDrop(); // reconnects with the retired code it has
        await back.Task.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(created.Code, viewer.Code);
        await host.CloseScreenAsync();
    }

    [LiveFact]
    public async Task The_lobby_shows_what_is_playing_when_the_host_turns_it_on()
    {
        if (Url is null) return;
        var api = new TheatreApi(new Uri(Url));
        var (host, created) = await ScreenSession.CreateAsync(api, DeviceIdentity.LoadOrCreate("test-live-host"), new SimPlayer(),
            new CreateScreenRequest("Now playing test", "public"), "Host");
        await using var _ = host;
        Assert.False(host.Screen?.ShowNowPlaying); // offered (lobby.nowPlaying), off by default
        await host.LoadLocalAsync("Film night.mkv", 120);
        await WaitFor(host, () => host.CurrentItem is not null);

        await host.UpdateSettingsAsync(showNowPlaying: true);
        await WaitFor(host, () => host.Screen?.ShowNowPlaying == true);
        string? shown = null;
        for (var until = DateTime.UtcNow.AddSeconds(10); DateTime.UtcNow < until && shown is null; await Task.Delay(250))
            shown = (await api.LobbyAsync())?.Screens.FirstOrDefault(s => s.Code == created.Code)?.NowPlaying;
        Assert.Equal("Film night.mkv", shown);
        await host.CloseScreenAsync();
    }

    [LiveFact]
    public async Task Open_now_plays_a_link_or_a_YouTube_video_right_after_the_current_item()
    {
        if (Url is null) return;
        var api = new TheatreApi(new Uri(Url));
        var (host, _) = await ScreenSession.CreateAsync(api, DeviceIdentity.LoadOrCreate("test-live-host"), new SimPlayer(),
            new CreateScreenRequest("Open now test", "public"), "Host");
        await using var _ = host;
        await host.AddToPlaylistAsync([ScreenSession.NewItem.Local("A.mkv", 100), ScreenSession.NewItem.Local("C.mkv", 100)]);
        await WaitFor(host, () => host.CurrentItem?.Name == "A.mkv");

        await host.LoadAsync(ScreenSession.NewItem.Link("https://cdn.example/b.mp4", "b.mp4")); // C-13.10
        await WaitFor(host, () => host.CurrentItem?.Kind == "url");
        Assert.Equal(["A.mkv", "b.mp4", "C.mkv"], host.Playlist.Select(i => i.Name));

        await host.LoadAsync(ScreenSession.NewItem.YouTube("dQw4w9WgXcQ", "A video"));
        await WaitFor(host, () => host.CurrentItem?.IsYouTube == true);
        Assert.Equal(2, host.Playlist.ToList().FindIndex(i => i.IsYouTube)); // after the link that was current
        await host.CloseScreenAsync();
    }

    [LiveFact]
    public async Task A_member_joins_a_private_screen_again_without_the_password()
    {
        if (Url is null) return;
        var api = new TheatreApi(new Uri(Url));
        var (host, created) = await ScreenSession.CreateAsync(api, DeviceIdentity.LoadOrCreate("test-live-host"), new SimPlayer(),
            new CreateScreenRequest("Member test", "private", "letmein1"), "Host");
        await using var _ = host;
        var resolved = (await api.ResolveAsync(created.Code))!;
        var viewerId = DeviceIdentity.LoadOrCreate("test-live-viewer");
        var first = await ScreenSession.JoinResolvedAsync(api, viewerId, new SimPlayer(), resolved, "Viewer", "letmein1");
        await first.DisposeAsync(); // left with "leave": no reconnect grace

        // A later join (as from the lobby) without the password: members are let back in (C-6.8).
        await using var again = await ScreenSession.JoinResolvedAsync(api, viewerId, new SimPlayer(), resolved, "Viewer", password: null);
        Assert.Equal(2, again.Viewers.Count);
        await host.CloseScreenAsync();
    }

    private static async Task WaitFor(ScreenSession s, Func<bool> condition)
    {
        // Generous: reconnect backoff plus round trips to a real theatre can take several seconds.
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("condition not met within 20 s");
            await Task.Delay(50);
        }
    }
}
