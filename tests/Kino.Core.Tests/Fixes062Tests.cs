using Kino.Core.Chat;
using Kino.Core.Media;
using Kino.Core.Ui;

namespace Kino.Core.Tests;

/// <summary>
/// 0.6.2, from the owner's 0.6.1 logs: the Audio and Subtitles lists, the reaction layer, the log, the video window's
/// moves, the display's HDR reads, and the player's jump check.
/// </summary>
public class Fixes062Tests
{
    private static MediaTrack Audio(int id, bool selected, string? lang = null, string? title = null) =>
        new(id, "audio", title, lang, "aac", 2, selected, false, false);

    // ---- Audio and Subtitles: ticked from what plays, a pick of the one playing does nothing ----------------

    [Fact]
    public void TheAudioTrackTickedIsTheOnePlaying()
    {
        Assert.Equal(1, TrackChoices.AudioIndex([Audio(1, false), Audio(2, true), Audio(3, false)]));
        Assert.Equal(-1, TrackChoices.AudioIndex([Audio(1, false), Audio(2, false)])); // none plays: nothing ticked
        Assert.Equal(-1, TrackChoices.AudioIndex([]));
    }

    [Fact]
    public void APickOfTheTrackAlreadyPlayingDoesNothing()
    {
        Assert.False(TrackChoices.ShouldApply(1, current: 1, count: 3)); // the 0.6.1 re-apply on every opening
        Assert.True(TrackChoices.ShouldApply(2, current: 1, count: 3));
        Assert.True(TrackChoices.ShouldApply(0, current: -1, count: 3)); // nothing ticked yet: any pick acts
        Assert.False(TrackChoices.ShouldApply(-1, current: 1, count: 3));
        Assert.False(TrackChoices.ShouldApply(3, current: 1, count: 3)); // not an option (a list being rebuilt)
    }

    private abstract record Choice;
    private sealed record Off : Choice;
    private sealed record Embedded(int Id) : Choice;
    private sealed record Own(string Path) : Choice;

    [Fact]
    public void TheSubtitleTickedIsThisPcsChoiceElseWhatThePlayerShowsElseOff()
    {
        Choice[] options = [new Off(), new Embedded(1), new Embedded(2), new Own("a.srt")];
        static bool Shows(Choice c, int id) => c is Embedded e && e.Id == id;

        // A choice made here wins, matched by value (the list is made of new records each time).
        Assert.Equal(3, TrackChoices.Current(options, new Own("a.srt"), c => Shows(c, 2)));
        Assert.Equal(0, TrackChoices.Current(options, new Off(), c => Shows(c, 2)));
        // No choice yet: what libmpv shows by itself (a default track).
        Assert.Equal(2, TrackChoices.Current<Choice>(options, null, c => Shows(c, 2)));
        // A choice no longer offered (a shared file removed): what plays, else Off.
        Assert.Equal(1, TrackChoices.Current(options, new Own("gone.srt"), c => Shows(c, 1)));
        Assert.Equal(0, TrackChoices.Current(options, new Own("gone.srt"), _ => false));
        Assert.Equal(-1, TrackChoices.Current<Choice>([], null, _ => false));
    }

    [Fact]
    public void TheListIsBuiltAgainOnlyWhenItsOptionsChangeAndTheTickFollowsWhatPlays()
    {
        string two = TrackChoices.Signature(["1 English", "2 Commentary"]);
        string three = TrackChoices.Signature(["1 English", "2 Commentary", "3 French"]);
        Assert.Equal(ListUpdate.Rebuild, TrackChoices.Update(null, -1, two, 0));     // the first opening
        Assert.Equal(ListUpdate.Nothing, TrackChoices.Update(two, 0, two, 0));       // opened again: nothing (0.6.1 rebuilt)
        Assert.Equal(ListUpdate.Tick, TrackChoices.Update(two, 0, two, 1));          // the track playing changed
        Assert.Equal(ListUpdate.Rebuild, TrackChoices.Update(two, 0, three, 0));     // a track came
        Assert.NotEqual(TrackChoices.Signature(["a", "b"]), TrackChoices.Signature(["a b"]));
    }

    [Fact]
    public void ATrackIsLoggedByNumberAndLanguageNeverItsTitle()
    {
        Assert.Equal("audio track 2 (jpn)", TrackChoices.LogName(Audio(2, true, "jpn", "Director Alex Smith's commentary")));
        Assert.Equal("audio track 1", TrackChoices.LogName(Audio(1, true)));
    }

    // ---- Reactions: one layer, at most six, the oldest element removed --------------------------------------

    [Fact]
    public void ASeventhReactionRemovesTheOldestElement()
    {
        Assert.Equal(0, ReactionLayer.ToRemove(0));
        Assert.Equal(0, ReactionLayer.ToRemove(5));
        Assert.Equal(1, ReactionLayer.ToRemove(6));
        Assert.Equal(3, ReactionLayer.ToRemove(8)); // never more than six once the new one is in
    }

    [Fact]
    public void ReactionsShowAlongTheBottomLeftOfTheChatPopUps()
    {
        const double width = 1000;
        for (double r = 0; r < 1; r += 0.1)
        {
            double x = ReactionLayer.Left(width, 0, r);
            Assert.InRange(x, 0, width - ReactionLayer.BoxWidth);
            Assert.InRange(x + ReactionLayer.BoxWidth / 2, width * 0.08 - 0.001, width * 0.78 + 0.001); // 8–78 % across
            // With pop-ups 300 wide on the right, the reaction's centre stays left of them.
            double withPops = ReactionLayer.Left(width, 300, r);
            Assert.True(withPops + ReactionLayer.BoxWidth / 2 <= width - 16 - 300 - 8 + 0.001);
        }
        Assert.Equal(0, ReactionLayer.Left(80, 0, 0.5)); // a tiny video: inside it
        Assert.Equal(1080 - 12 - 96 - ReactionLayer.BoxHeight, ReactionLayer.Top(1080, 96)); // above the fullscreen bar
        Assert.Equal(0, ReactionLayer.Top(100, 96));
    }

    // ---- The log --------------------------------------------------------------------------------------------

    [Fact]
    public void WhatThePersonDidReachesTheDiskAtOnce()
    {
        Assert.True(Log.FlushesAtOnce(LogLevel.Info, "ui"));
        Assert.True(Log.FlushesAtOnce(LogLevel.Info, "use"));
        Assert.True(Log.FlushesAtOnce(LogLevel.Warn, "player"));
        Assert.True(Log.FlushesAtOnce(LogLevel.Fatal, "app"));
        Assert.False(Log.FlushesAtOnce(LogLevel.Info, "player")); // libmpv's chatter waits for the next second
        Assert.False(Log.FlushesAtOnce(LogLevel.Debug, "mpv"));
    }

    [Fact]
    public void AMenuChoiceIsLoggedWithoutPeoplesOrRolesNames()
    {
        Assert.Equal("Yes, make … the host (you become co-host #1)",
            LogText.Redact("Yes, make Alex Smith the host (you become co-host #1)", ["Alex Smith", null, ""]));
        Assert.Equal("…", LogText.Redact("Moderators", ["Moderators", "Mod"])); // the longest name first
        Assert.Equal("Make co-host", LogText.Redact("Make co-host", []));
        Assert.Equal(61, LogText.Redact(new string('x', 100), []).Length); // 60 and an ellipsis
    }

    // ---- The video window: moved only when something changed ----------------------------------------------

    [Fact]
    public void TheVideoWindowIsMovedOnlyWhenItsPlaceSizeOrOrderChanged()
    {
        var at = (0, 52, 1920, 980);
        Assert.False(VideoPlacement.NeedsMove(at, at, onTop: true, show: false)); // bars shown or hidden: nothing moved
        Assert.True(VideoPlacement.NeedsMove(null, at, onTop: true, show: false)); // the first time
        Assert.True(VideoPlacement.NeedsMove((0, 52, 1900, 980), at, onTop: true, show: false));
        Assert.True(VideoPlacement.NeedsMove(at, at, onTop: false, show: false)); // XAML's window got above it
        Assert.True(VideoPlacement.NeedsMove(at, at, onTop: true, show: true));
    }

    [Fact]
    public void TheVideoWindowsZOrderIsLeftAloneUnlessItMustChange()
    {
        uint onTop = VideoPlacement.Flags(onTop: true, show: false);
        Assert.NotEqual(0u, onTop & VideoPlacement.SwpNoZOrder);
        Assert.NotEqual(0u, onTop & VideoPlacement.SwpNoCopyBits);
        Assert.NotEqual(0u, onTop & VideoPlacement.SwpNoActivate);
        Assert.Equal(0u, onTop & VideoPlacement.SwpShowWindow);
        uint below = VideoPlacement.Flags(onTop: false, show: true);
        Assert.Equal(0u, below & VideoPlacement.SwpNoZOrder); // brought back on top
        Assert.NotEqual(0u, below & VideoPlacement.SwpShowWindow);
        Assert.NotEqual(0u, below & VideoPlacement.SwpNoCopyBits);
    }

    // ---- HDR: one display read at a time, none lost --------------------------------------------------------

    [Fact]
    public void DisplayReadsRunOneAtATimeAndARequestMeanwhileReadsOnceMore()
    {
        var checks = new HdrChecks();
        Assert.True(checks.Request());   // start a read
        Assert.False(checks.Request());  // asked while it runs: not a second read now…
        Assert.False(checks.Request());  // (however many times)
        Assert.True(checks.Done());      // …but once more after it
        Assert.False(checks.Done());     // then idle
        Assert.True(checks.Request());   // a later request starts one again
        Assert.False(checks.Done());
        Assert.False(checks.Done());     // an extra Done is harmless
    }

    [Fact]
    public async Task DisplayReadsFromManyThreadsNeverOverlap()
    {
        var checks = new HdrChecks();
        int running = 0, overlaps = 0, reads = 0;
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
        {
            for (int i = 0; i < 2000; i++)
            {
                if (!checks.Request()) continue;
                do
                {
                    if (Interlocked.Increment(ref running) > 1) Interlocked.Increment(ref overlaps);
                    Interlocked.Increment(ref reads);
                    Interlocked.Decrement(ref running);
                }
                while (checks.Done());
            }
        })));
        Assert.Equal(0, overlaps);
        Assert.True(reads > 0);
        Assert.True(checks.Request()); // idle at the end
    }

    // ---- The player's jump check ---------------------------------------------------------------------------

    [Fact]
    public void PressingPlayAfterALongPauseIsNotAJump()
    {
        var jumps = new JumpWatch();
        jumps.SetPaused(false, 0);
        Assert.Null(jumps.Sample(10.0, 0, commanded: false));
        Assert.Null(jumps.Sample(10.5, 0.5, commanded: false));
        jumps.SetPaused(true, 0.5);
        Assert.Null(jumps.Sample(10.5, 30, commanded: false)); // paused for half a minute
        jumps.SetPaused(false, 120);                           // Play, much later (0.6.1 logged a JUMP here)
        Assert.Null(jumps.Sample(10.7, 120.2, commanded: false));
        Assert.Null(jumps.Sample(11.2, 120.7, commanded: false));
    }

    [Fact]
    public void AWaitForDataOrANewFileIsNotAJump()
    {
        var jumps = new JumpWatch();
        jumps.SetPaused(false, 0);
        Assert.Null(jumps.Sample(50, 0, commanded: false));
        jumps.SetPaused(true, 0.1);   // waiting for data (paused-for-cache counts as paused)
        jumps.SetPaused(false, 8.1);  // data arrived 8 s later
        Assert.Null(jumps.Sample(50.3, 8.4, commanded: false));
        jumps.Reset();                // another file
        Assert.Null(jumps.Sample(0.1, 30, commanded: false));
        Assert.Null(jumps.Sample(0.6, 30.5, commanded: false));
    }

    [Fact]
    public void AJumpTheKinoDidntAskForIsStillSeen()
    {
        var jumps = new JumpWatch();
        jumps.SetPaused(false, 0);
        Assert.Null(jumps.Sample(600, 0, commanded: false));
        Assert.Equal(600, jumps.Sample(0.2, 0.25, commanded: false)); // 0:00 by itself
        Assert.Null(jumps.Sample(300, 0.5, commanded: true));          // a seek Kino asked for
        jumps.SetPaused(true, 1);
        Assert.Equal(300, jumps.Sample(310, 2, commanded: false));     // moved while paused
    }
}
