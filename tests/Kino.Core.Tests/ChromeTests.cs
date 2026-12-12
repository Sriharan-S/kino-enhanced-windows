using Kino.Core.Chat;
using Kino.Core.Media;
using Kino.Core.Protocol;
using Kino.Core.Ui;

namespace Kino.Core.Tests;

public class ChromeTests
{
    // ---- Window title ----------------------------------------------------------------------------

    [Fact]
    public void The_window_is_named_after_what_plays()
    {
        Assert.Equal("Kino", WindowTitle.For(null));
        Assert.Equal("Kino", WindowTitle.For("  "));
        Assert.Equal("Spider-Man 2 (2004).mkv – Kino", WindowTitle.For("Spider-Man 2 (2004).mkv"));
        Assert.Equal("Kino", WindowTitle.For(null, "default"));
        Assert.Equal("Kino — test", WindowTitle.For(null, "test"));
        Assert.Equal("Film.mkv – Kino — test", WindowTitle.For(" Film.mkv ", "test"));
    }

    // ---- Room pill -------------------------------------------------------------------------------

    [Fact]
    public void The_room_pill_shows_the_ping_in_whole_milliseconds()
    {
        Assert.Equal("42 ms", RoomPill.Ping(41.6));
        Assert.Equal("– ms", RoomPill.Ping(double.NaN));
        Assert.Equal("– ms", RoomPill.Ping(double.PositiveInfinity));
    }

    [Fact]
    public void The_room_pill_reads_screen_theatre_and_ping()
    {
        Assert.Equal("Screen Movie night on Aurora, ping 42 ms", RoomPill.AccessibleName("Movie night", "Aurora", 42, false));
        Assert.Equal("Screen Movie night on Aurora, reconnecting", RoomPill.AccessibleName("Movie night", "Aurora", 42, true));
        Assert.Equal("Screen Movie night, ping – ms", RoomPill.AccessibleName("Movie night", "", double.NaN, false));
    }

    [Fact]
    public void The_code_is_in_the_pill_tooltip_only_for_invite_holders()
    {
        Assert.StartsWith("Screen code 7K3QXM · you are the host", RoomPill.ToolTip("the host", "7K3QXM"));
        Assert.DoesNotContain("code", RoomPill.ToolTip("a viewer", null));
        Assert.DoesNotContain("code", RoomPill.ToolTip("a viewer", ""));
    }

    // ---- Clicks on the video ---------------------------------------------------------------------

    [Fact]
    public void A_click_on_the_video_never_plays_or_pauses()
    {
        Assert.Equal(VideoClick.Nothing, VideoClicks.Single(fullscreen: false, barsShown: true));
        Assert.Equal(VideoClick.Nothing, VideoClicks.Single(fullscreen: true, barsShown: true));
        Assert.Equal(VideoClick.ShowBars, VideoClicks.Single(fullscreen: true, barsShown: false));
    }

    // ---- Viewer cards ----------------------------------------------------------------------------

    private static readonly Role[] Roles =
    [
        new("cohost", "Co-host", "#e8a33d", 900, [], true),
        new("viewer", "Viewer", null, 0, [], true),
        new("r1", "DJ", "#3d8be8", 1, [], false),
    ];

    [Fact]
    public void A_viewer_card_has_the_name_the_badge_and_the_ping()
    {
        var host = ViewerCard.For(new ViewerInfo("a", "Alice", "windows", true, 38.4, false), Roles, isSelf: false, deviceName: "Windows");
        Assert.Equal("Alice", host.Name);
        Assert.Equal("host", host.Badge);
        Assert.Equal("38 ms", host.Ping);
        Assert.Equal("windows", host.Device);
        Assert.False(host.CanRename);
        Assert.Equal("Alice, host, ping 38 ms, in sync, Windows", host.AccessibleName);

        var co = ViewerCard.For(new ViewerInfo("b", "Bob", null, false, null, false) { CoHost = 1, Roles = ["r1"] }, Roles, isSelf: false);
        Assert.Equal("co-host", co.Badge);
        Assert.Equal("– ms", co.Ping);
        Assert.Null(co.Device);
        Assert.Equal("co-host #1 · DJ · in sync", co.Details);

        var plain = ViewerCard.For(new ViewerInfo("c", "Cleo", "web", false, 120, false) { Status = "catching" }, Roles, isSelf: false);
        Assert.Null(plain.Badge);
        Assert.Contains("catching up", plain.Details);
    }

    [Fact]
    public void Your_own_card_offers_change_name_only_where_the_theatre_has_it()
    {
        var me = new ViewerInfo("a", "Alice", "windows", false, 20, false);
        Assert.True(ViewerCard.For(me, Roles, isSelf: true, canRename: true).CanRename);
        Assert.Equal("Alice (you)", ViewerCard.For(me, Roles, isSelf: true).Name);
        Assert.False(ViewerCard.For(me, Roles, isSelf: true, canRename: false).CanRename);
        Assert.False(ViewerCard.For(me, Roles, isSelf: false, canRename: true).CanRename);
    }

    [Fact]
    public void A_dropped_viewer_says_reconnecting_and_quiet_and_muted_are_named()
    {
        var away = ViewerCard.For(new ViewerInfo("a", "Al", null, false, 50, false) { Connected = false, Muted = true }, Roles, false, quiet: "mute");
        Assert.Equal("reconnecting…", away.Ping);
        Assert.False(away.Connected);
        Assert.True(away.ChatMuted);
        Assert.Equal("chat-muted · pop-ups muted", away.Details);
        Assert.Equal("Al, reconnecting…, chat-muted, pop-ups muted", away.AccessibleName);
    }

    // ---- Motion ----------------------------------------------------------------------------------

    [Fact]
    public void Transitions_are_short_and_off_with_windows_animations_off()
    {
        Assert.Equal(TimeSpan.FromMilliseconds(200), Motion.Duration(Motion.NormalMs, animations: true));
        Assert.Equal(TimeSpan.Zero, Motion.Duration(Motion.NormalMs, animations: false));
        Assert.Equal(TimeSpan.FromMilliseconds(250), Motion.Duration(5000, animations: true)); // never longer than 250 ms
        Assert.InRange(Motion.FastMs, 150, 250);
        Assert.InRange(Motion.NormalMs, 150, 250);
    }

    [Theory]
    [InlineData(0.1, 0.9, 0.2, 1)]
    [InlineData(0.7, 0, 1, 0.5)]
    [InlineData(0.8, 0, 0.2, 1)]
    public void Easing_runs_from_0_to_1_without_going_back(double x1, double y1, double x2, double y2)
    {
        var c = new CubicBezier(x1, y1, x2, y2);
        Assert.Equal(0, c.Ease(0));
        Assert.Equal(1, c.Ease(1));
        double last = 0;
        for (int i = 1; i <= 100; i++)
        {
            double v = c.Ease(i / 100.0);
            Assert.True(v >= last - 1e-9, $"eased value fell at {i}%");
            last = v;
        }
    }

    [Fact]
    public void Decelerate_is_mostly_there_early_and_accelerate_starts_slowly()
    {
        Assert.True(Motion.Decelerate.Ease(0.3) > 0.7);
        Assert.True(Motion.Accelerate.Ease(0.3) < 0.2);
        Assert.Equal(0.5, new CubicBezier(0.25, 0.25, 0.75, 0.75).Ease(0.5), 3); // linear
    }

    [Fact]
    public void The_side_panel_width_follows_the_curve_in_whole_dips()
    {
        var d = TimeSpan.FromMilliseconds(200);
        Assert.Equal(0, Motion.PanelWidth(0, 290, TimeSpan.Zero, d));
        Assert.Equal(290, Motion.PanelWidth(0, 290, d, d));
        Assert.Equal(290, Motion.PanelWidth(0, 290, TimeSpan.FromSeconds(1), d));
        double mid = Motion.PanelWidth(0, 290, TimeSpan.FromMilliseconds(100), d);
        Assert.True(mid > 145 && mid < 290 && mid == Math.Round(mid)); // decelerating: past half way at half time
        double closing = Motion.PanelWidth(290, 0, TimeSpan.FromMilliseconds(100), d);
        Assert.True(closing > 145); // accelerating out: still mostly open at half time
        Assert.Equal(1, Motion.Progress(TimeSpan.Zero, TimeSpan.Zero, Motion.Standard)); // no animation: at the end
    }

    // ---- Reactions -------------------------------------------------------------------------------

    private static readonly DateTimeOffset T0 = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void With_no_history_the_quick_bar_is_the_legacy_eight()
    {
        Assert.Equal(Reactions.Legacy, Reactions.Quick(null, anyEmoji: true));
        Assert.Equal(Reactions.Legacy, Reactions.Quick(new Dictionary<string, ReactionUse>(), anyEmoji: false));
    }

    [Fact]
    public void The_quick_bar_is_the_most_used_with_recency_breaking_ties()
    {
        var uses = new Dictionary<string, ReactionUse>();
        for (int i = 0; i < 3; i++) Reactions.Record(uses, "🍿", T0.AddMinutes(i));
        Reactions.Record(uses, "🤯", T0.AddMinutes(10));
        Reactions.Record(uses, "🤯", T0.AddMinutes(11));
        Reactions.Record(uses, "😂", T0.AddMinutes(5));
        Reactions.Record(uses, "😂", T0.AddMinutes(20)); // ties 🤯 at 2, used later
        Reactions.Record(uses, "🦆", T0.AddMinutes(1));

        var quick = Reactions.Quick(uses, anyEmoji: true);
        Assert.Equal(["🍿", "😂", "🤯", "🦆", "👍", "❤️", "😮", "😢"], quick); // then the legacy ones not yet there
        Assert.Equal(new ReactionUse(3, T0.AddMinutes(2)), uses["🍿"]);
    }

    [Fact]
    public void Without_react_emoji_only_the_legacy_eight_are_offered_most_used_first()
    {
        var uses = new Dictionary<string, ReactionUse> { ["🍿"] = new(9, T0), ["🔥"] = new(2, T0), ["🎉"] = new(1, T0) };
        var quick = Reactions.Quick(uses, anyEmoji: false);
        Assert.Equal(8, quick.Count);
        Assert.Equal(["🔥", "🎉"], quick.Take(2));
        Assert.DoesNotContain("🍿", quick);
        Assert.True(quick.All(Reactions.Legacy.Contains));
    }

    [Fact]
    public void The_quick_bar_has_eight_slots_and_old_rare_picks_are_forgotten()
    {
        var uses = new Dictionary<string, ReactionUse>();
        var all = EmojiCatalog.BuiltIn.All.Take(Reactions.MaxRemembered + 10).ToList();
        for (int i = 0; i < all.Count; i++) Reactions.Record(uses, all[i].Emoji, T0.AddSeconds(i));
        Assert.Equal(Reactions.MaxRemembered, uses.Count);
        Assert.Contains(all[^1].Emoji, uses.Keys); // the one just used is never the one dropped
        Assert.DoesNotContain(all[0].Emoji, uses.Keys); // the oldest of the least used went first
        Assert.Equal(8, Reactions.Quick(uses, anyEmoji: true).Count);
    }

    [Fact]
    public void A_prefs_round_trip_keeps_the_reaction_counts()
    {
        string file = Path.Combine(Path.GetTempPath(), $"kino-prefs-{Guid.NewGuid():N}.json");
        try
        {
            var prefs = new LocalPrefs();
            Reactions.Record(prefs.ReactionUses, "🍿", T0);
            prefs.Save(file);
            Assert.Equal(new ReactionUse(1, T0), LocalPrefs.Load(file).ReactionUses["🍿"]);
        }
        finally { File.Delete(file); }
    }

    [Theory]
    [InlineData("👍", true)]
    [InlineData("❤️", true)]
    [InlineData("👩‍👩‍👧", true)] // a ZWJ family
    [InlineData("👍🏽", true)]   // with a skin tone
    [InlineData("🇮🇳", true)]   // a flag
    [InlineData("1️⃣", true)]    // a keycap
    [InlineData(" 🍿 ", true)]
    [InlineData("👍👍", false)]
    [InlineData("a", false)]
    [InlineData("é", false)]
    [InlineData("7", false)]
    [InlineData("+", false)]
    [InlineData("ℹ️", true)]
    [InlineData("◾", true)]
    [InlineData("hi", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_one_emoji_counts_as_a_reaction(string? text, bool ok) => Assert.Equal(ok, Reactions.IsOneEmoji(text));

    [Fact]
    public void The_emoji_list_is_built_in_grouped_and_searchable()
    {
        var c = EmojiCatalog.BuiltIn;
        Assert.True(c.All.Count > 1500);
        Assert.Equal("Smileys & Emotion", c.Groups[0]);
        Assert.Contains("Flags", c.Groups);
        Assert.DoesNotContain("Component", c.Groups);
        Assert.All(Reactions.Legacy, e => Assert.Contains(c.All, x => x.Emoji == e)); // the legacy eight are in it
        Assert.DoesNotContain(c.All, x => x.Emoji.Contains("\U0001F3FD")); // no skin-tone variants
        Assert.Contains(c.Search("thumbs up"), x => x.Emoji == "👍");
        Assert.Contains(c.Search("pop"), x => x.Emoji == "🍿");
        Assert.Contains(c.Search("🍿"), x => x.Emoji == "🍿");
        Assert.Empty(c.Search("zzzz qqqq"));
        Assert.Equal(c.All.Count, c.Search(" ").Count());
        Assert.All(c.All, x => Assert.True(Reactions.IsOneEmoji(x.Emoji), x.Name));
    }

    [Fact]
    public void Any_emoji_received_is_kept_as_sent()
    {
        var r = Assert.IsType<ServerMessage.ReactMsg>(ServerMessage.Parse("""{"type":"react","data":{"from":"a","name":"Al","emoji":"🍿"}}""")).Data;
        Assert.Equal("🍿", r.Emoji); // never looked up in the legacy eight
        Assert.Equal("react.emoji", ProtocolInfo.Features.ReactEmoji);
        Assert.Equal(Reactions.Legacy, ScreenSession.Reactions);
    }

    [Fact]
    public void The_emoji_list_format_is_groups_then_tab_separated_lines()
    {
        var c = EmojiCatalog.Parse("# Smileys\n😀\tgrinning face\r\n\n# Flags\n🏁\tchequered flag\nbad line\n");
        Assert.Equal(["Smileys", "Flags"], c.Groups);
        Assert.Equal(new EmojiEntry("🏁", "chequered flag", "Flags"), c.InGroup("Flags").Single());
    }
}
