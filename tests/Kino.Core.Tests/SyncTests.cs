using Kino.Core.Protocol;
using Kino.Core.Sync;

namespace Kino.Core.Tests;

public class RateControllerTests
{
    private static readonly SyncSettings S = SyncSettings.Default;

    /// <summary>Closed-loop simulation: drift changes by (rate − 1)·dt.</summary>
    private static (double Time, double MaxRateDev, double MaxStep, double Overshoot, double FinalDrift) Simulate(double drift0)
    {
        var c = new RateController(S);
        double d = drift0, t = 0, prev = 1, maxDev = 0, maxStep = 0, overshoot = 0;
        const double dt = 0.25;
        double? reached = null;

        while (t < 300)
        {
            double rate = c.Update(d, dt);
            maxDev = Math.Max(maxDev, Math.Abs(rate - 1));
            maxStep = Math.Max(maxStep, Math.Abs(rate - prev));
            prev = rate;
            d += (rate - 1) * dt;
            t += dt;
            if (Math.Sign(d) != Math.Sign(drift0)) overshoot = Math.Max(overshoot, Math.Abs(d));
            if (reached is null && !c.Correcting) reached = t;
            if (reached is not null && rate == 1.0) break;
        }
        return (reached ?? double.NaN, maxDev, maxStep, overshoot, d);
    }

    [Theory]
    [InlineData(0.3, 25)]
    [InlineData(-1.0, 40)]
    [InlineData(3.0, 85)]
    [InlineData(-3.0, 85)]
    public void Converges_smoothly_without_overshoot(double drift0, double maxSeconds)
    {
        var r = Simulate(drift0);
        Assert.True(r.Time <= maxSeconds, $"took {r.Time}s");
        Assert.True(r.MaxRateDev <= S.MaxDeviation + 1e-9, $"rate deviation {r.MaxRateDev}");
        Assert.True(r.MaxStep <= S.SlewPerSecond * 0.25 + 1e-9, $"rate step {r.MaxStep}");
        Assert.True(r.Overshoot < 0.02, $"overshoot {r.Overshoot}s");
        Assert.True(Math.Abs(r.FinalDrift) < S.ExitCorrection + 0.01, $"final drift {r.FinalDrift}");
    }

    [Fact]
    public void Ignores_drift_inside_the_green_zone()
    {
        var c = new RateController(S);
        for (int i = 0; i < 100; i++) Assert.Equal(1.0, c.Update(0.2, 0.25));
    }

    [Fact]
    public void Hysteresis_keeps_correcting_until_exit_threshold()
    {
        var c = new RateController(S);
        c.Update(0.3, 0.25);
        Assert.True(c.Correcting);
        c.Update(0.15, 0.25); // below enter, above exit
        Assert.True(c.Correcting);
        c.Update(0.05, 0.25);
        Assert.False(c.Correcting);
    }
}

public class ClockSyncTests
{
    [Fact]
    public void Estimates_offset_from_lowest_rtt_samples()
    {
        double local = 0;
        var clock = new ClockSync(() => local);
        const double trueOffset = 5_000;
        var rng = new Random(42);

        for (int i = 0; i < 8; i++)
        {
            double up = 20 + rng.NextDouble() * 5, down = 20 + rng.NextDouble() * 5;
            if (i % 3 == 0) up += 150; // congested, asymmetric samples should be discarded
            double t0 = local;
            double ts = t0 + up + trueOffset;
            double t1 = t0 + up + down;
            clock.AddSample(t0, ts, t1);
            local = t1 + 100;
        }

        Assert.True(clock.Commit());
        Assert.InRange(clock.Offset, trueOffset - 3, trueOffset + 3);
        Assert.InRange(clock.RttMs, 40, 50);
    }

    [Fact]
    public void Blends_small_changes_and_replaces_large_jumps()
    {
        var clock = new ClockSync(() => 0);
        clock.AddSample(0, 1000, 0); clock.Commit();
        clock.AddSample(0, 1050, 0); clock.Commit();
        Assert.Equal(1010, clock.Offset, 3); // 0.8·1000 + 0.2·1050
        clock.AddSample(0, 9000, 0); clock.Commit();
        Assert.Equal(9000, clock.Offset, 3);
    }
}

public class SyncEngineTests
{
    private static Anchor Playing(double position, double atMs, long seq = 1) => new("i1", "playing", position, 1, atMs, seq);

    [Fact]
    public void Viewer_behind_by_1_5s_catches_up_with_rate_only()
    {
        var h = new SimHarness();
        h.Player.Pos = 8.5; h.Player.Paused = false;
        h.Engine.ApplyAnchor(Playing(10, h.TheatreMs));

        h.Run(50); // ~45 s to reach the green zone from 1.5 s, plus easing back to 1.0×

        Assert.Equal(0, h.Player.Seeks);
        Assert.InRange(h.TrueDrift, -0.1, 0.1);
        Assert.All(h.Player.SpeedHistory, s => Assert.InRange(s, 0.95, 1.05));
        Assert.Equal(1.0, h.Player.Speed);
    }

    [Fact]
    public void Viewer_far_off_hard_seeks_then_converges()
    {
        var h = new SimHarness();
        h.Player.Pos = 30; h.Player.Paused = false; h.Player.SeekLatency = 0.4;
        h.Engine.ApplyAnchor(Playing(100, h.TheatreMs));

        h.Run(20);

        // The first seek assumes 0.3 s latency but the player takes 0.4 s, so it lands ~0.1 s behind:
        // inside the green zone, so no further correction. The engine learns the real latency for next time.
        Assert.Equal(1, h.Player.Seeks);
        Assert.InRange(h.TrueDrift, -SyncSettings.Default.EnterCorrection, SyncSettings.Default.EnterCorrection);
        Assert.InRange(h.Engine.SeekLatency, 0.35, 0.45);
    }

    [Fact]
    public void YouTube_drift_between_0_5_and_1_5_s_gets_one_seek_after_6_s()
    {
        var h = new SimHarness(SyncSettings.YouTube);
        h.Player.Pos = 19.1; h.Player.Paused = false; h.Player.SeekLatency = 0.5; // 0.9 s behind
        h.Engine.ApplyAnchor(Playing(20, h.TheatreMs));

        h.Run(5);
        Assert.Equal(0, h.Player.Seeks); // not yet
        h.Run(10);
        Assert.Equal(1, h.Player.Seeks);
        Assert.All(h.Player.SpeedHistory, s => Assert.Equal(1.0, s));
        h.Run(20);
        Assert.Equal(1, h.Player.Seeks); // once, not a loop
        Assert.InRange(h.TrueDrift, -SyncSettings.YouTube.EnterCorrection, SyncSettings.YouTube.EnterCorrection);
    }

    [Fact]
    public void YouTube_drift_under_0_5_s_is_left_alone()
    {
        var h = new SimHarness(SyncSettings.YouTube);
        h.Player.Pos = 19.6; h.Player.Paused = false;
        h.Engine.ApplyAnchor(Playing(20, h.TheatreMs));
        h.Run(30);
        Assert.Equal(0, h.Player.Seeks);
    }

    [Fact]
    public void Files_never_stuck_seek_a_drift_under_the_hard_seek()
    {
        Assert.Equal(TimeSpan.Zero, SyncSettings.Default.StuckSeek);
        var h = new SimHarness();
        h.Player.Pos = 19.1; h.Player.Paused = false;
        h.Engine.ApplyAnchor(Playing(20, h.TheatreMs));
        h.Run(30);
        Assert.Equal(0, h.Player.Seeks);
    }

    // ---- Buffering from libmpv's paused-for-cache, seeking and core-idle (spec §15.3, C-12.9) ----------------

    [Theory]
    [InlineData(false, false, false, false, false, false)] // playing
    [InlineData(true, false, false, false, false, true)]   // waiting for the cache
    [InlineData(false, true, false, false, false, true)]   // seeking
    [InlineData(false, true, true, true, false, true)]     // a seek while paused still counts
    [InlineData(false, false, true, false, false, true)]   // should play, core idle: restarting after a seek or load
    [InlineData(false, false, true, true, false, false)]   // paused: core-idle, but not buffering
    [InlineData(false, false, true, false, true, false)]   // at the end (keep-open): not buffering
    public void Buffering_comes_from_cache_seeking_and_an_idle_core_while_playing(
        bool cache, bool seeking, bool coreIdle, bool paused, bool eof, bool buffering) =>
        Assert.Equal(buffering, Kino.Core.Media.PlayerState.IsBuffering(cache, seeking, coreIdle, paused, eof));

    [Fact]
    public void With_libmpvs_flags_a_far_off_viewer_still_seeks_once_and_converges()
    {
        var h = new SimHarness();
        h.Player.MpvFlags = true;
        h.Player.Pos = 30; h.Player.Paused = false; h.Player.SeekLatency = 0.4;
        h.Engine.ApplyAnchor(Playing(100, h.TheatreMs));

        h.Run(20);

        Assert.Equal(1, h.Player.Seeks);
        Assert.Contains(h.Log, l => l.S.Zone == SyncZone.Buffering); // while the seek lands
        Assert.InRange(h.TrueDrift, -SyncSettings.Default.EnterCorrection, SyncSettings.Default.EnterCorrection);
        Assert.InRange(h.Engine.SeekLatency, 0.35, 0.45);
        Assert.NotEqual(SyncZone.Buffering, h.Engine.Status.Zone);
    }

    [Fact]
    public void With_libmpvs_flags_a_paused_player_is_held_not_taken_for_buffering()
    {
        var h = new SimHarness();
        h.Player.MpvFlags = true;
        h.Player.Pos = 12; h.Player.Paused = false;
        h.Engine.ApplyAnchor(new Anchor("i1", "paused", 42.5, 1, h.TheatreMs, 1));

        h.Run(3);

        Assert.True(h.Player.Paused);
        Assert.Equal(42.5, h.Player.Pos, 3);
        Assert.Equal(SyncZone.Paused, h.Engine.Status.Zone); // core-idle while paused isn't buffering
    }

    [Fact]
    public void With_libmpvs_flags_a_late_joiner_starts_from_paused_and_catches_up()
    {
        var h = new SimHarness();
        h.Player.MpvFlags = true;
        h.Player.Pos = 0; h.Player.Paused = true;
        h.Engine.ApplyAnchor(Playing(30, h.TheatreMs));

        h.Run(15);

        Assert.False(h.Player.Paused);
        Assert.InRange(h.TrueDrift, -SyncSettings.Default.EnterCorrection, SyncSettings.Default.EnterCorrection);
        Assert.Contains(h.Engine.Status.Zone, new[] { SyncZone.InSync, SyncZone.Correcting });
    }

    [Fact]
    public void Paused_anchor_pauses_exactly_at_position()
    {
        var h = new SimHarness();
        h.Player.Pos = 12; h.Player.Paused = false;
        h.Engine.ApplyAnchor(new Anchor("i1", "paused", 42.5, 1, h.TheatreMs, 1));

        h.Run(2);

        Assert.True(h.Player.Paused);
        Assert.Equal(42.5, h.Player.Pos, 3);
    }

    [Fact]
    public void Scheduled_start_begins_on_time()
    {
        var h = new SimHarness();
        h.Player.Pos = 0; h.Player.Paused = true;
        double startAt = h.TheatreMs + 600;
        h.Engine.ApplyAnchor(Playing(0, startAt));

        h.Run(0.5);
        Assert.True(h.Player.Paused);
        h.Run(5);

        Assert.False(h.Player.Paused);
        Assert.InRange(h.TrueDrift, -0.03, 0.03);
    }

    [Fact]
    public void A_small_drift_is_eased_back_with_speed_not_a_seek()
    {
        // The host too: everyone follows one timeline, and only a big drift is worth a jump.
        var h = new SimHarness();
        h.Player.Pos = 20.6; h.Player.Paused = false;
        h.Engine.ApplyAnchor(Playing(20, h.TheatreMs));

        h.Run(60);

        Assert.Equal(0, h.Player.Seeks);
        Assert.NotEmpty(h.Player.SpeedHistory);
        Assert.All(h.Player.SpeedHistory, sp => Assert.InRange(sp, 0.95, 1.05));
        Assert.InRange(h.TrueDrift, -0.1, 0.1);
    }

    [Fact]
    public void A_player_that_jumps_to_0_by_itself_is_put_back_and_nothing_else_moves()
    {
        var h = new SimHarness();
        h.Player.Pos = 40; h.Player.Paused = false;
        h.Engine.ApplyAnchor(Playing(40, h.TheatreMs));
        h.Run(3);

        h.Player.Pos = 0; // the file reloaded
        h.Run(3);

        Assert.InRange(h.TrueDrift, -0.25, 0.25);
        Assert.Equal(40, h.Engine.Anchor!.Position); // the shared timeline is untouched
    }

    // ---- Regressions from the first live test against a deployed theatre ------------------------------------

    [Fact]
    public void New_anchor_is_applied_on_arrival_not_on_the_next_tick()
    {
        // The theatre's minimum lead (200 ms) is shorter than a tick (250 ms), so waiting for Tick can miss the
        // scheduled-start window entirely.
        var h = new SimHarness();
        h.Player.Pos = 10; h.Player.Paused = false;
        h.Engine.ApplyAnchor(Playing(10, h.TheatreMs));
        h.Run(2);

        h.Engine.ApplyAnchor(Playing(50, h.TheatreMs + 200, seq: 2));

        Assert.True(h.Player.Paused);          // holding for the scheduled start...
        Assert.Equal(50, h.Player.Pos, 3);     // ...already at the new position
        h.Run(2);
        Assert.InRange(h.TrueDrift, -0.03, 0.03);
    }

    [Fact]
    public void Obeys_a_seek_that_arrives_after_its_start_time()
    {
        var h = new SimHarness();
        h.Player.Pos = 104; h.Player.Paused = false;
        h.Engine.ApplyAnchor(Playing(104, h.TheatreMs));
        h.Run(2);

        h.Engine.ApplyAnchor(Playing(165.6, h.TheatreMs - 100, seq: 2)); // start time already passed
        h.Run(4);

        Assert.InRange(h.TrueDrift, -0.25, 0.25);
    }

    [Fact]
    public void Viewer_follows_back_to_back_seeks_without_waiting_for_the_throttle()
    {
        var h = new SimHarness();
        h.Player.Pos = 104; h.Player.Paused = false;
        h.Engine.ApplyAnchor(Playing(104, h.TheatreMs));
        h.Run(2);

        h.Engine.ApplyAnchor(Playing(165.6, h.TheatreMs - 50, seq: 2));
        h.Run(1.5);
        h.Engine.ApplyAnchor(Playing(106.2, h.TheatreMs - 50, seq: 3));
        h.Run(2);

        Assert.InRange(h.TrueDrift, -0.25, 0.25);
        Assert.All(h.Player.SpeedHistory, s => Assert.InRange(s, 0.99, 1.01)); // never "rate-corrects" a 60 s gap
    }

    [Fact]
    public void Viewer_far_off_does_not_rate_correct_while_hard_seeks_are_throttled()
    {
        var h = new SimHarness();
        h.Player.Pos = 10; h.Player.Paused = false;
        h.Engine.ApplyAnchor(Playing(10, h.TheatreMs));
        h.Run(3);

        // Two local jumps (no new anchor), the second inside the 5 s hard-seek throttle window.
        h.Player.Seek(h.Player.Pos + 60);
        h.Run(2);                              // engine hard-seeks back after the settle period
        Assert.Equal(2, h.Player.Seeks);
        h.Player.Seek(h.Player.Pos + 60);
        h.Run(8);

        Assert.InRange(h.TrueDrift, -0.25, 0.25);
        Assert.All(h.Player.SpeedHistory, s => Assert.InRange(s, 0.998, 1.002)); // waits; doesn't bend speed

    }

    [Fact]
    public void Stale_anchors_are_ignored()
    {
        var h = new SimHarness();
        h.Engine.ApplyAnchor(Playing(10, 0, seq: 5));
        h.Engine.ApplyAnchor(Playing(99, 0, seq: 4));
        Assert.Equal(10, h.Engine.Anchor!.Position);
    }

    [Fact]
    public void Personal_offset_shifts_target()
    {
        var h = new SimHarness();
        h.Engine.PersonalOffsetMs = 500;
        h.Player.Pos = 10; h.Player.Paused = false;
        h.Engine.ApplyAnchor(Playing(10, h.TheatreMs));

        h.Run(40);

        Assert.InRange(h.TrueDrift, 0.4, 0.6);
    }
}

public class AnchorTests
{
    [Fact]
    public void Expected_position()
    {
        var a = new Anchor("i1", "playing", 10, 1, 1000, 1);
        Assert.Equal(10, a.ExpectedAt(500));    // scheduled, not started
        Assert.Equal(12, a.ExpectedAt(3000), 6);
        Assert.Equal(10, (a with { State = "paused" }).ExpectedAt(9000));
    }
}

public class RttJumpTests
{
    [Theory]
    [InlineData(80, 50, true)]
    [InlineData(74, 50, false)]           // under 1.5 ×
    [InlineData(19, 10, false)]           // 1.9 × but only 9 ms more: noise
    [InlineData(31, 10, true)]
    [InlineData(80, double.NaN, false)]   // nothing committed yet
    public void A_jump_is_over_one_and_a_half_times_and_at_least_20_ms_more(double round, double committed, bool jumped) =>
        Assert.Equal(jumped, ClockSync.RttJumped(round, committed));

    [Fact]
    public void The_pending_round_shows_its_RTT_and_can_be_dropped()
    {
        var clock = new ClockSync(() => 0);
        foreach (double rtt in new[] { 90.0, 30, 70, 40 }) clock.AddSample(0, 0, rtt);
        Assert.Equal(40, clock.PendingRttMs); // median of the best 3: 30, 40, 70
        clock.DiscardSamples();
        Assert.True(double.IsNaN(clock.PendingRttMs));
        Assert.False(clock.Commit());
    }
}

public class TickGapTests
{
    [Theory]
    [InlineData(250, 0.25)]
    [InlineData(1000, 1.0)]
    [InlineData(10_000, 1.0)] // a sleep: one capped step, not ten seconds of correction at once
    [InlineData(-5, 0.0)]    // the clock went backwards
    public void Engine_step_is_capped_at_one_second(double elapsedMs, double step) =>
        Assert.Equal(step, ScreenSession.EngineStep(elapsedMs), 6);

    [Fact]
    public void A_gap_is_the_same_as_on_the_web() => Assert.Equal(3000, ScreenSession.GapMs);
}

