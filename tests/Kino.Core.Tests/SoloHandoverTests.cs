using Kino.Core.Protocol;

namespace Kino.Core.Tests;

/// <summary>0.7.1 (C-13.24): Make it a screen. What is sent, in which order, and the position and state carried.</summary>
public class SoloHandoverTests
{
    /// <summary>A new screen as the theatre runs it (anchor.ts): load, seek and play change the anchor; a fake clock.</summary>
    private sealed class FakeScreen : IHandoverScreen
    {
        public readonly List<string> Sent = [];
        public HashSet<string> Allowed = [Permissions.PlaylistAdd, Permissions.PlaylistAddExternal, Permissions.PlaybackSeek, Permissions.PlaybackToggle];
        public double Now = 1_000_000;
        public double LeadMs = 250; // the theatre's lead for one viewer at 200 ms
        public bool Answer = true;  // the theatre answers commands
        public Func<ScreenSession.NewItem, string>? Refuse;
        public string? Refused;
        private int _ids;

        public bool Can(string permission) => Allowed.Contains(permission);
        public Item? CurrentItem { get; private set; }
        public IReadOnlyList<Item> Playlist { get; private set; } = [];
        public Anchor? Anchor { get; private set; } = new(null, "paused", 0, 1, 1_000_000, 0);
        public double TheatreNowMs => Now;
        public double RttMs { get; set; } = 200;

        public Task LoadAsync(ScreenSession.NewItem item)
        {
            Sent.Add($"load {item.Kind} {item.Name} {item.Duration?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-"} {item.Url ?? "-"}");
            if (Refuse?.Invoke(item) is { } why) { Refused = why; return Task.CompletedTask; }
            if (!Answer) return Task.CompletedTask;
            var it = new Item($"i{++_ids}", item.Kind, item.Name, item.Duration, item.Url);
            Playlist = [.. Playlist, it];
            CurrentItem = it;
            Anchor = new(it.Id, "paused", 0, 1, Now, Anchor!.Seq + 1);
            return Task.CompletedTask;
        }

        public Task SeekAsync(double seconds)
        {
            Sent.Add(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"seek {seconds}"));
            if (Answer) Anchor = Anchor! with { Position = seconds, At = Anchor.IsPlaying ? Now + LeadMs : Now, Seq = Anchor.Seq + 1 };
            return Task.CompletedTask;
        }

        public Task PlayAsync()
        {
            Sent.Add("play");
            if (Answer && !Anchor!.IsPlaying) Anchor = Anchor with { State = "playing", At = Now + LeadMs, Seq = Anchor.Seq + 1 };
            return Task.CompletedTask;
        }

        /// <summary>Time passes only while the hand-over waits.</summary>
        public Task Delay(TimeSpan t, CancellationToken _)
        {
            Now += t.TotalMilliseconds;
            return Task.CompletedTask;
        }
    }

    private static Task<HandoverResult> Run(FakeScreen s, SoloSource source, SoloPosition at, List<string>? adopted = null) =>
        SoloHandover.RunAsync(s, source, () => at, item => adopted?.Add(item.Id), s.Delay, () => s.Refused);

    [Fact]
    public async Task AFilePlayingAtTenMinutesStartsTheScreenThereAndPlaying()
    {
        var s = new FakeScreen();
        var adopted = new List<string>();
        var r = await Run(s, SoloSource.File("Film (2024).mkv", 5400.1234), new SoloPosition(600, Playing: true), adopted);

        Assert.True(r.Ok);
        double to = 600 + SoloHandover.StartDelaySeconds(200); // 0.1 s on the way + a 0.25 s lead
        Assert.Equal(600.35, to, 3);
        Assert.Equal(["load local Film (2024).mkv 5400.123 -", "seek 600.35", "play"], s.Sent);
        Assert.Equal(["load", "seek 600.35", "play"], r.Sent);
        Assert.Equal(["i1"], adopted); // adopted once the item was current, before the seek
        Assert.Equal("i1", r.Item!.Id);
        Assert.True(r.Anchor!.IsPlaying);
        Assert.Equal(600.35, r.Anchor.Position, 3);
        Assert.True(s.Now >= r.Anchor.At); // the engine is released only once the scheduled start has come
    }

    [Fact]
    public async Task APausedFileStaysPausedAtItsPosition()
    {
        var s = new FakeScreen();
        var r = await Run(s, SoloSource.File("a.mkv", 100), new SoloPosition(600, Playing: false));
        Assert.True(r.Ok);
        Assert.Equal(["load local a.mkv 100 -", "seek 600"], s.Sent); // no lead added, no play
        Assert.False(r.Anchor!.IsPlaying);
        Assert.Equal(600, r.Anchor.Position);
    }

    [Fact]
    public async Task AtTheStartNoSeekIsSent()
    {
        var s = new FakeScreen();
        var r = await Run(s, SoloSource.File("a.mkv", 100), new SoloPosition(0.01, Playing: true));
        Assert.Equal(["load local a.mkv 100 -", "play"], s.Sent);
        Assert.True(r.Anchor!.IsPlaying);

        var paused = new FakeScreen();
        var r2 = await Run(paused, SoloSource.File("a.mkv", 100), new SoloPosition(0, Playing: false));
        Assert.True(r2.Ok);
        Assert.Equal(["load local a.mkv 100 -"], paused.Sent);
    }

    [Fact]
    public async Task ThePositionIsReadAfterTheItemIsCurrentNotBefore()
    {
        var s = new FakeScreen();
        double position = 600;
        var reads = new List<double>();
        var r = await SoloHandover.RunAsync(s, SoloSource.File("a.mkv", 7200), () =>
        {
            reads.Add(s.Now);
            return new SoloPosition(position + (s.Now - 1_000_000) / 1000, true); // it kept playing meanwhile
        }, _ => { }, s.Delay);
        Assert.True(r.Ok);
        Assert.Single(reads);
        double to = SoloHandover.SeekTarget(new SoloPosition(600 + (reads[0] - 1_000_000) / 1000, true), 200);
        Assert.Contains(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"seek {to}"), s.Sent);
    }

    [Theory]
    [InlineData(double.NaN, 0.35)]   // no round trip yet: the theatre's 200 ms
    [InlineData(40, 0.22)]           // 20 ms + the minimum lead 200 ms
    [InlineData(600, 0.75)]          // 300 ms + 450 ms
    [InlineData(2000, 1.8)]          // 1 s + the maximum lead 800 ms
    public void TheSeekIsAheadByTheTimeToTheScheduledStart(double rtt, double seconds) =>
        Assert.Equal(seconds, SoloHandover.StartDelaySeconds(rtt), 3);

    [Fact]
    public async Task ALinkCarriesItsAddressNameAndLength()
    {
        var s = new FakeScreen();
        var r = await Run(s, SoloSource.Link("https://example.com/v/film.mp4?x=1", "film.mp4", 3600), new SoloPosition(30, true));
        Assert.True(r.Ok);
        Assert.Equal("load url film.mp4 3600 https://example.com/v/film.mp4?x=1", s.Sent[0]);
        Assert.Equal("url", r.Item!.Kind);
    }

    [Fact]
    public async Task AYouTubeVideoIsAYouTubeItem()
    {
        var s = new FakeScreen();
        var r = await Run(s, SoloSource.YouTube("aqz-KE-bpKQ", "Big Buck Bunny", 634.5), new SoloPosition(120, true));
        Assert.True(r.Ok);
        Assert.Equal("load youtube Big Buck Bunny 634.5 https://www.youtube.com/watch?v=aqz-KE-bpKQ", s.Sent[0]);
        Assert.Equal(3, s.Sent.Count);
    }

    [Fact]
    public async Task ALinkTheTheatreWouldRefuseIsntSent()
    {
        var s = new FakeScreen();
        var r = await Run(s, SoloSource.Link("rtsp://camera/live", "live", null), new SoloPosition(5, true));
        Assert.False(r.Ok);
        Assert.Contains("http", r.Problem);
        Assert.Empty(s.Sent);
        var tooLong = await Run(s, SoloSource.Link("https://e.com/" + new string('a', 2100), "a", null), new SoloPosition(5, true));
        Assert.Contains("2048", tooLong.Problem);
    }

    [Fact]
    public async Task WithoutPermissionNothingIsSent()
    {
        var s = new FakeScreen { Allowed = [] };
        var r = await Run(s, SoloSource.File("a.mkv", 10), new SoloPosition(5, true));
        Assert.False(r.Ok);
        Assert.Equal("this screen doesn't let you add files", r.Problem);
        Assert.Empty(s.Sent);
    }

    [Fact]
    public async Task WithoutSeekOrToggleOnlyWhatIsAllowedIsSent()
    {
        var s = new FakeScreen { Allowed = [Permissions.PlaylistAdd] };
        var r = await Run(s, SoloSource.File("a.mkv", 10), new SoloPosition(5, true));
        Assert.True(r.Ok);
        Assert.Equal(["load local a.mkv 10 -"], s.Sent);
    }

    [Fact]
    public async Task ARefusalEndsItWithTheTheatresReason()
    {
        var s = new FakeScreen { Refuse = _ => "That screen is full." };
        var r = await Run(s, SoloSource.File("a.mkv", 10), new SoloPosition(5, true));
        Assert.False(r.Ok);
        Assert.Equal("That screen is full.", r.Problem);
        Assert.Single(s.Sent); // the load only
    }

    [Fact]
    public async Task NoAnswerFailsAfterTheTimeout()
    {
        var s = new FakeScreen { Answer = false };
        var r = await Run(s, SoloSource.File("a.mkv", 10), new SoloPosition(5, true));
        Assert.False(r.Ok);
        Assert.Equal("the theatre didn't start the screen with it", r.Problem);
        Assert.True(s.Now - 1_000_000 >= SoloHandover.ItemTimeout.TotalMilliseconds);
    }

    [Fact]
    public void TheEngineIsHeldOnlyWhenAsked()
    {
        // A screen created to hand over to waits for ReleasePlayback; others follow at once (ScreenSession.CreateAsync).
        var s = new ScreenSession(new NullPlayback());
        Assert.False(s.PlaybackHeld);
        s.ReleasePlayback();
        Assert.True(s.Engine.Enabled);
    }

    private sealed class NullPlayback : Kino.Core.Sync.IPlayback
    {
        public double? Position => null;
        public double? MediaDuration => null;
        public bool IsPaused => true;
        public bool IsBuffering => false;
        public void SetPaused(bool paused) { }
        public void Seek(double seconds) { }
        public void SetSpeed(double speed) { }
    }

    [Fact]
    public void TheLastScreenIsRemembered()
    {
        var prefs = new Kino.Core.Media.LocalPrefs();
        prefs.RememberCreated("  Movie   night  ", isPrivate: true, maxViewers: 40);
        Assert.Equal("Movie night", prefs.LastScreenName);
        Assert.True(prefs.LastScreenPrivate);
        Assert.Equal(25, prefs.LastMaxViewers);
        prefs.RememberCreated("", isPrivate: false, maxViewers: 1);
        Assert.Equal("Movie night", prefs.LastScreenName); // an empty name doesn't replace it
        Assert.Equal(2, prefs.LastMaxViewers);
    }
}
