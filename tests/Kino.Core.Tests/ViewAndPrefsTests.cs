using Kino.Core.Media;

namespace Kino.Core.Tests;

public class ViewMathTests
{
    [Theory]
    [InlineData(1.0, 0.0)]
    [InlineData(2.0, 1.0)]
    [InlineData(0.5, -1.0)]
    [InlineData(4.0, 2.0)]
    [InlineData(9.0, 2.0)] // clamped to 400%
    public void Zoom_is_log2_scaled_and_clamped(double zoom, double mpv) => Assert.Equal(mpv, ViewMath.MpvZoom(zoom), 6);

    [Fact]
    public void Fit_width_and_height_become_letterbox_or_crop()
    {
        const double wide = 2.39, tv = 16.0 / 9, square = 1.0;
        Assert.Equal((true, 0.0), ViewMath.FitProperties(FitMode.FitWidth, wide, tv));   // already as wide: letterbox
        Assert.Equal((true, 1.0), ViewMath.FitProperties(FitMode.FitWidth, square, tv)); // narrower: crop top/bottom
        Assert.Equal((true, 1.0), ViewMath.FitProperties(FitMode.FitHeight, wide, tv));  // wider: crop the sides
        Assert.Equal((true, 0.0), ViewMath.FitProperties(FitMode.FitHeight, square, tv));
        Assert.Equal((false, 0.0), ViewMath.FitProperties(FitMode.Stretch, wide, tv));
        Assert.Equal((true, 1.0), ViewMath.FitProperties(FitMode.Fill, wide, tv));
        Assert.Equal((true, 0.0), ViewMath.FitProperties(FitMode.Fit, wide, tv));
    }

    [Fact]
    public void Settings_are_clamped()
    {
        var v = new ViewSettings { Zoom = 10, PanX = 3, Aspect = "7:5", SyncOffsetMs = -5000 }.Clamped();
        Assert.Equal(4.0, v.Zoom);
        Assert.Equal(1.0, v.PanX);
        Assert.Equal("original", v.Aspect);
        Assert.Equal(-2000, v.SyncOffsetMs);
        Assert.Equal("no", ViewMath.MpvAspect("original")); // 0.6.2: "-1" is deprecated in libmpv
        Assert.Equal("2.35:1", ViewMath.MpvAspect("2.35:1"));
    }
}

public class LocalPrefsTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Resume_skips_the_start_and_forgets_finished_files()
    {
        var p = new LocalPrefs();
        p.SetResume("a", 5, 1000, T0);
        Assert.Null(p.ResumeAt("a"));          // too close to the start
        p.SetResume("a", 400, 1000, T0);
        Assert.Equal(400, p.ResumeAt("a"));
        p.SetResume("a", 990, 1000, T0);       // within 15 s of the end: finished
        Assert.Null(p.ResumeAt("a"));
        p.SetResume("b", 400, null, T0);       // unknown length still resumes
        Assert.Equal(400, p.ResumeAt("b"));
    }

    [Fact]
    public void Resume_ignores_the_first_seconds_without_forgetting_where_it_was()
    {
        var p = new LocalPrefs();
        p.SetResume("a", 400, 1000, T0);
        p.SetResume("a", 4, 1000, T0); // restarted (Home, or a screen starting it at 0): the old place stays
        Assert.Equal(400, p.ResumeAt("a"));
        p.SetResume("a", 12, 1000, T0);
        Assert.Equal(12, p.ResumeAt("a"));
    }

    [Fact]
    public void In_a_screen_resume_is_offered_near_the_start_to_someone_who_may_seek()
    {
        var p = new LocalPrefs();
        p.SetResume("film", 1234.5, 5000, T0);
        Assert.Equal(1234.5, p.ResumeOffer("film", screenPosition: 0, canSeek: true, dismissedKey: null));
        Assert.Equal(1234.5, p.ResumeOffer("film", 9.9, true, null));
        Assert.Null(p.ResumeOffer("film", 10, true, null));        // the screen is past the start
        Assert.Null(p.ResumeOffer("film", 0, canSeek: false, null)); // can't seek for everyone
        Assert.Null(p.ResumeOffer("film", 0, true, "film"));       // answered already
        Assert.Null(p.ResumeOffer("other", 0, true, null));        // never watched here
        Assert.Null(p.ResumeOffer(null, 0, true, null));
    }

    [Fact]
    public void Resume_keeps_only_the_newest_entries()
    {
        var p = new LocalPrefs();
        for (int i = 0; i < LocalPrefs.MaxResumeEntries + 20; i++) p.SetResume($"f{i}", 100, 1000, T0.AddMinutes(i));
        Assert.Equal(LocalPrefs.MaxResumeEntries, p.Resume.Count);
        Assert.Null(p.ResumeAt("f0"));
        Assert.Equal(100, p.ResumeAt($"f{LocalPrefs.MaxResumeEntries + 19}"));
    }

    [Fact]
    public void Per_file_overrides_win_over_defaults_and_round_trip()
    {
        var p = new LocalPrefs { Defaults = new ViewSettings { Zoom = 1.5 } };
        p.PerFile["x"] = new ViewSettings { Fit = FitMode.Fill };
        Assert.Equal(1.5, p.ViewFor("y").Zoom);
        Assert.Equal(FitMode.Fill, p.ViewFor("x").Fit);
        Assert.True(p.HasOverride("x"));

        string file = Path.Combine(Path.GetTempPath(), $"kino-prefs-{Guid.NewGuid():N}.json");
        try
        {
            p.SetResume("x", 123.4, 600, T0);
            p.BoostAccepted = true;
            p.DisplayName = "Alice";
            p.Save(file);
            var back = LocalPrefs.Load(file);
            Assert.Equal(FitMode.Fill, back.ViewFor("x").Fit);
            Assert.Equal(123.4, back.ResumeAt("x"));
            Assert.True(back.BoostAccepted);
            Assert.Equal("Alice", back.DisplayName);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void Joined_screens_are_remembered_newest_first_and_capped()
    {
        var p = new LocalPrefs();
        Assert.False(p.IsMember("a"));
        for (int i = 0; i < LocalPrefs.MaxJoinedScreens + 5; i++) p.RememberMember($"s{i}");
        p.RememberMember("s3"); // joined again: moves to the front
        Assert.Equal(LocalPrefs.MaxJoinedScreens, p.JoinedScreens.Count);
        Assert.Equal("s3", p.JoinedScreens[0]);
        Assert.False(p.IsMember("s4")); // the oldest fell off
        Assert.True(p.IsMember($"s{LocalPrefs.MaxJoinedScreens + 4}"));
    }

    [Fact]
    public void Sync_details_follow_the_release_until_chosen_then_stay_chosen()
    {
        var p = new LocalPrefs();
        Assert.Equal(ReleaseDefaults.ShowSyncDetails, p.SyncDetailsShown); // C-20.8
        Assert.Equal(!ReleaseDefaults.Production, ReleaseDefaults.ShowSyncDetails);
        p.ShowSyncDetails = !ReleaseDefaults.ShowSyncDetails;
        string file = Path.Combine(Path.GetTempPath(), $"kino-prefs-{Guid.NewGuid():N}.json");
        try
        {
            p.Save(file);
            Assert.Equal(!ReleaseDefaults.ShowSyncDetails, LocalPrefs.Load(file).SyncDetailsShown);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void Chat_mute_and_hide_are_kept_per_screen_and_undone()
    {
        var p = new LocalPrefs();
        p.SetQuiet("s1", "bob", "mute");
        p.SetQuiet("s1", "eve", "hide");
        Assert.True(p.Silenced("s1", "bob"));
        Assert.False(p.Hidden("s1", "bob"));
        Assert.True(p.Silenced("s1", "eve") && p.Hidden("s1", "eve"));
        Assert.Null(p.QuietOf("s2", "eve"));
        Assert.Null(p.QuietOf("s1", null));

        string file = Path.Combine(Path.GetTempPath(), $"kino-prefs-{Guid.NewGuid():N}.json");
        try
        {
            p.Save(file);
            Assert.Equal("hide", LocalPrefs.Load(file).QuietOf("s1", "eve"));
        }
        finally { File.Delete(file); }

        p.SetQuiet("s1", "bob", null);
        p.SetQuiet("s1", "eve", null);
        Assert.Empty(p.ChatQuiet);
        Assert.Throws<ArgumentOutOfRangeException>(() => p.SetQuiet("s1", "x", "block"));
    }

    [Fact]
    public void Chat_quiet_keeps_the_most_recent_screens_and_shows_hidden_again()
    {
        var p = new LocalPrefs();
        var t = DateTimeOffset.UnixEpoch;
        for (int i = 0; i < LocalPrefs.MaxQuietScreens; i++) p.SetQuiet($"s{i}", "bob", "mute", t.AddMinutes(i));
        p.SetQuiet("s0", "bob", "hide", t.AddDays(1)); // s0 used again: now the newest
        p.SetQuiet("new1", "bob", "mute", t.AddDays(2));
        p.SetQuiet("new2", "bob", "mute", t.AddDays(3));
        Assert.Equal(LocalPrefs.MaxQuietScreens, p.ChatQuiet.Count);
        Assert.Equal("hide", p.QuietOf("s0", "bob"));
        Assert.Equal("mute", p.QuietOf("new1", "bob"));
        Assert.Equal("mute", p.QuietOf("new2", "bob"));
        Assert.Null(p.QuietOf("s1", "bob")); // the two oldest went
        Assert.Null(p.QuietOf("s2", "bob"));

        p.SetQuiet("s0", "eve", "mute", t.AddDays(4));
        p.ShowAllHidden("s0");
        Assert.Null(p.QuietOf("s0", "bob"));
        Assert.Equal("mute", p.QuietOf("s0", "eve"));

        p.ChatQuiet["broken"] = null!; // a null in a hand-edited prefs file
        Assert.Null(p.QuietOf("broken", "bob"));
        p.SetQuiet("broken", "bob", "hide");
        Assert.True(p.Hidden("broken", "bob"));
    }

    [Theory]
    [InlineData("  Alice  ", "Alice")]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    [InlineData("abcdefghijklmnopqrstuvwxyz0123456789", "abcdefghijklmnopqrstuvwxyz012345")]
    public void Names_are_trimmed_and_at_most_32_characters(string? input, string? expected) =>
        Assert.Equal(expected, LocalPrefs.CleanName(input));
}
