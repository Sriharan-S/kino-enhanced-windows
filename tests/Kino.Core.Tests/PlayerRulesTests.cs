using Kino.Core.Chat;
using Kino.Core.Media;
using Kino.Core.Protocol;
using Kino.Core.Ui;

namespace Kino.Core.Tests;

/// <summary>The owner's requests of 2026-12-13: volume and boost, the time label, fullscreen hot zones, subtitles, HDR, updates, chat, playlist rows.</summary>
public class PlayerRulesTests
{
    // ---- Volume and boost ------------------------------------------------------------------------

    [Fact]
    public void Dragging_past_100_warns_until_boost_is_accepted()
    {
        Assert.Equal(new VolumeChange(100, Warn: true), VolumeRules.Slider(130, boostAccepted: false));
        Assert.Equal(new VolumeChange(130, false), VolumeRules.Slider(130, boostAccepted: true));
        Assert.Equal(new VolumeChange(80, false), VolumeRules.Slider(80, boostAccepted: false));
        Assert.Equal(new VolumeChange(100, false), VolumeRules.Slider(100, boostAccepted: false)); // 100 itself is fine
        Assert.Equal(new VolumeChange(200, false), VolumeRules.Slider(250, boostAccepted: true));
        Assert.Equal(new VolumeChange(0, false), VolumeRules.Slider(-5, boostAccepted: false));
    }

    [Fact]
    public void The_wheel_and_arrows_step_5_and_stop_at_100_without_boost()
    {
        Assert.Equal(90, VolumeRules.Nudge(85, 1, false));
        Assert.Equal(80, VolumeRules.Nudge(85, -1, false));
        Assert.Equal(90, VolumeRules.Nudge(87, 1, false)); // back onto the 5% grid
        Assert.Equal(100, VolumeRules.Nudge(95, 3, false));
        Assert.Equal(100, VolumeRules.Nudge(100, 1, false)); // the stop
        Assert.Equal(105, VolumeRules.Nudge(100, 1, true));
        Assert.Equal(200, VolumeRules.Nudge(195, 4, true));
        Assert.Equal(0, VolumeRules.Nudge(5, -3, false));
        Assert.Equal(145, VolumeRules.Nudge(150, -1, false)); // already boosted (accepted earlier): down works
    }

    [Fact]
    public void Wheel_deltas_add_up_to_notches()
    {
        int acc = 0;
        Assert.Equal(1, VolumeRules.WheelSteps(ref acc, 120));
        Assert.Equal(0, VolumeRules.WheelSteps(ref acc, 60)); // half a notch from a touchpad
        Assert.Equal(1, VolumeRules.WheelSteps(ref acc, 60));
        Assert.Equal(-2, VolumeRules.WheelSteps(ref acc, -240));
        Assert.Equal(0, acc);
    }

    [Fact]
    public void Kino_never_starts_boosted()
    {
        Assert.Equal(100, VolumeRules.AtStart(160));
        Assert.Equal(70, VolumeRules.AtStart(70));
        Assert.Equal(100, VolumeRules.AtStart(double.NaN));
    }

    [Fact]
    public void The_indicator_and_icon_show_the_boost()
    {
        Assert.Equal("Volume 85%", VolumeRules.Indicator(85, false));
        Assert.Equal("Volume 150% (boost)", VolumeRules.Indicator(150, false));
        Assert.Equal("Muted", VolumeRules.Indicator(150, true));
        Assert.Equal("Volume 100%", VolumeRules.Indicator(100, false));
        Assert.Equal("VolumeBoost", VolumeRules.Icon(150, false));
        Assert.Equal("VolumeHigh", VolumeRules.Icon(100, false));
        Assert.Equal("VolumeLow", VolumeRules.Icon(30, false));
        Assert.Equal("VolumeMuted", VolumeRules.Icon(0, false));
        Assert.Equal("VolumeMuted", VolumeRules.Icon(80, true));
    }

    // ---- Elapsed or remaining --------------------------------------------------------------------

    [Fact]
    public void The_time_label_shows_elapsed_or_remaining()
    {
        Assert.Equal("00:01:05", TimeText.Left(65.4, 5025, remaining: false));
        Assert.Equal("\u221201:22:40", TimeText.Left(65, 5025, remaining: true));
        Assert.Equal("\u221200:00:00", TimeText.Remaining(5025, 5025));
        Assert.Equal("\u221200:00:01", TimeText.Remaining(5024.2, 5025)); // a part second left still shows as one
        Assert.Equal("00:00:10", TimeText.Remaining(10, double.NaN)); // unknown length: elapsed
        Assert.Equal("Time remaining", TimeText.LeftName(true));
    }

    // ---- Fullscreen hot zones --------------------------------------------------------------------

    [Fact]
    public void Hot_zones_are_the_bars_heights_at_the_edges()
    {
        Assert.True(FullscreenBars.InHotZone(500, 10, 1920, 1080, top: 48, bottom: 90));
        Assert.True(FullscreenBars.InHotZone(500, 1000, 1920, 1080, 48, 90));
        Assert.False(FullscreenBars.InHotZone(500, 500, 1920, 1080, 48, 90));
        Assert.False(FullscreenBars.InHotZone(500, 60, 1920, 1080, 48, 90));
        Assert.False(FullscreenBars.InHotZone(-1, 10, 1920, 1080, 48, 90));
    }

    private static readonly PointerSample Still = new(true, false, false), MovedOverVideo = new(true, true, false), InZone = new(true, true, true);

    [Fact]
    public void Moving_over_the_picture_never_brings_the_bars_back()
    {
        var bars = new FullscreenBars();
        bars.Enter(0);
        Assert.Equal(BarsChange.None, bars.Tick(Still, 2000, playing: true, holding: false));
        Assert.Equal(BarsChange.Hide, bars.Tick(Still, 3200, true, false));
        Assert.Equal(BarsChange.None, bars.Tick(MovedOverVideo, 4000, true, false));
        Assert.False(bars.BarsShown);
        Assert.False(bars.CursorHidden); // the pointer shows while it moves
        Assert.Equal(BarsChange.Show, bars.Tick(InZone, 4200, true, false)); // into a bar's band: both bars
        Assert.True(bars.BarsShown);
    }

    [Fact]
    public void The_bars_stay_while_the_pointer_is_on_them_then_3_s()
    {
        var bars = new FullscreenBars();
        bars.Enter(0);
        for (long t = 200; t <= 10_000; t += 200) Assert.Equal(BarsChange.None, bars.Tick(new(true, false, true), t, true, false));
        Assert.Equal(BarsChange.None, bars.Tick(MovedOverVideo, 10_200, true, false)); // left the bar
        Assert.Equal(BarsChange.None, bars.Tick(Still, 13_000, true, false));
        Assert.Equal(BarsChange.Hide, bars.Tick(Still, 13_400, true, false));
    }

    [Fact]
    public void Keys_clicks_pause_and_flyouts_keep_their_rules()
    {
        var bars = new FullscreenBars();
        bars.Enter(0);
        bars.Tick(Still, 3500, true, false);
        Assert.False(bars.BarsShown);
        Assert.True(bars.Wake(4000)); // a key or a click
        Assert.True(bars.BarsShown);
        Assert.False(bars.Wake(4100));
        Assert.Equal(BarsChange.None, bars.Tick(Still, 9000, true, holding: true)); // a flyout is open
        Assert.False(bars.CursorHidden);
        Assert.Equal(BarsChange.None, bars.Tick(Still, 20_000, playing: false, holding: false)); // paused: they stay
        Assert.True(bars.BarsShown);
        Assert.False(bars.CursorHidden);
    }

    [Fact]
    public void The_pointer_hides_when_idle_over_the_picture()
    {
        var bars = new FullscreenBars();
        bars.Enter(0);
        bars.Tick(MovedOverVideo, 1000, true, false);
        Assert.False(bars.CursorHidden);
        bars.Tick(Still, 4100, true, false);
        Assert.True(bars.CursorHidden);
        bars.Tick(MovedOverVideo, 4300, true, false);
        Assert.False(bars.CursorHidden);
        bars.Tick(new(false, false, false), 9000, true, false); // a locked desktop: nothing known, nothing moved
        Assert.True(bars.CursorHidden);
    }

    // ---- Subtitle options ------------------------------------------------------------------------

    [Fact]
    public void Only_the_subtitle_options_that_apply_are_enabled()
    {
        var off = SubtitleOptions.For(youTube: false, showing: false, picture: false);
        Assert.True(off.Source);
        Assert.False(off.Timing || off.Text || off.Size || off.Position);
        Assert.Equal(SubtitleOptions.NoneReason, off.Reason);

        var picture = SubtitleOptions.For(false, true, true);
        Assert.True(picture.Size && picture.Position && picture.Timing);
        Assert.False(picture.Text);
        Assert.Equal(SubtitleOptions.PictureReason, picture.Reason);

        var text = SubtitleOptions.For(false, true, false);
        Assert.True(text.Text && text.Size && text.Position && text.Timing);
        Assert.Null(text.Reason);

        var yt = SubtitleOptions.For(true, true, false);
        Assert.False(yt.Source || yt.Timing || yt.Text || yt.Size || yt.Position);
    }

    [Fact]
    public void Picture_subtitles_are_sized_with_sub_scale()
    {
        var style = new SubtitleStyle { Size = 69 };
        Assert.Contains(("sub-scale", "1.5"), style.MpvProperties(0, picture: true));
        Assert.Contains(("sub-scale", "1"), style.MpvProperties(0, picture: false));
        Assert.Contains(("sub-scale", "1"), new SubtitleStyle().MpvProperties(0, picture: true));
        Assert.Contains(("sub-pos", "100"), style.MpvProperties(0, picture: true));
    }

    // ---- HDR -------------------------------------------------------------------------------------

    [Fact]
    public void Hdr_is_told_from_libmpv_properties()
    {
        Assert.Equal(DynamicRange.Hdr10, Hdr.Detect("pq", "bt.2020", null));
        Assert.Equal(DynamicRange.Hlg, Hdr.Detect("hlg", "bt.2020", null));
        Assert.Equal(DynamicRange.DolbyVision, Hdr.Detect("pq", "bt.2020", "8"));
        Assert.Equal(DynamicRange.DolbyVision, Hdr.Detect("bt.1886", "bt.709", "5"));
        Assert.Equal(DynamicRange.Sdr, Hdr.Detect("bt.1886", "bt.709", null));
        Assert.Equal(DynamicRange.Sdr, Hdr.Detect("srgb", "bt.709", ""));
        Assert.Equal(DynamicRange.Unknown, Hdr.Detect(null, null, null));
        Assert.Equal(DynamicRange.Unknown, Hdr.Detect("auto", "auto", null));
        Assert.Equal("HDR10", Hdr.Name(DynamicRange.Hdr10));
        Assert.Equal("Dolby Vision", Hdr.Name(DynamicRange.DolbyVision));
        Assert.Equal("SDR", Hdr.Name(DynamicRange.Sdr));
        Assert.Null(Hdr.Name(DynamicRange.Unknown));
    }

    [Fact]
    public void The_hdr_switch_needs_an_hdr_video_on_an_hdr_display()
    {
        Assert.True(Hdr.ShowSwitch(DynamicRange.Hdr10, displayHdr: true));
        Assert.False(Hdr.ShowSwitch(DynamicRange.Hdr10, displayHdr: false));
        Assert.False(Hdr.ShowSwitch(DynamicRange.Sdr, displayHdr: true));
        Assert.True(Hdr.ShowSwitch(DynamicRange.DolbyVision, true));
        Assert.Equal("auto", Hdr.ColourspaceHint(true));
        Assert.Equal("no", Hdr.ColourspaceHint(false));
        Assert.True(Hdr.IsHdrColourSpace(12));
        Assert.False(Hdr.IsHdrColourSpace(0)); // RGB_FULL_G22_NONE_P709: SDR desktop
        Assert.Contains("isn't in HDR mode", Hdr.Explain(DynamicRange.Hlg, false, true));
        Assert.Equal("", Hdr.Explain(DynamicRange.Sdr, true, true));
    }

    // ---- Update pop-ups --------------------------------------------------------------------------

    [Fact]
    public void The_update_pop_up_shows_only_on_the_home_page()
    {
        Assert.True(UpdatePrompt.CanPopUp(onHome: true, inScreen: false, playing: false, busy: false));
        Assert.False(UpdatePrompt.CanPopUp(false, false, false, false)); // the video page
        Assert.False(UpdatePrompt.CanPopUp(true, true, false, false)); // in a screen
        Assert.False(UpdatePrompt.CanPopUp(true, false, true, false)); // a film plays alone behind the home page
        Assert.False(UpdatePrompt.CanPopUp(true, false, false, true)); // another dialog
        Assert.True(UpdatePrompt.Withdraw(offerOpen: true, manual: false, onHome: false, inScreen: false));
        Assert.False(UpdatePrompt.Withdraw(true, manual: true, onHome: false, inScreen: false)); // asked for: stays
        Assert.False(UpdatePrompt.Withdraw(true, false, onHome: true, inScreen: false));
    }

    // ---- Chat groups -----------------------------------------------------------------------------

    private static ChatMessage Msg(string? from, double at, string kind = "text") => new(1, at, kind, from, from, "hi", null);

    [Fact]
    public void Messages_group_by_sender_and_time()
    {
        var utc = TimeZoneInfo.Utc;
        double t = new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        Assert.False(ChatGroups.Continues(null, Msg("a", t), utc));
        Assert.True(ChatGroups.Continues(Msg("a", t), Msg("a", t + 60_000), utc));
        Assert.False(ChatGroups.Continues(Msg("a", t), Msg("b", t + 1000), utc));
        Assert.False(ChatGroups.Continues(Msg("a", t), Msg("a", t + 6 * 60_000), utc));
        Assert.False(ChatGroups.Continues(Msg("a", t, "system"), Msg("a", t + 1000), utc));
        Assert.False(ChatGroups.Continues(Msg("a", t), Msg("a", t + 1000, "system"), utc));
        double late = new DateTimeOffset(2026, 12, 13, 23, 59, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        Assert.False(ChatGroups.Continues(Msg("a", late), Msg("a", late + 120_000), utc)); // a new day
    }

    // ---- Playlist rows ---------------------------------------------------------------------------

    [Fact]
    public void A_playlist_row_says_the_kind_length_and_your_copy()
    {
        var local = new Item("1", "local", "Film.mkv", 7082, null);
        Assert.Equal(new PlaylistLine(ItemKind.File, "1:58:02", "Pick your copy", true), PlaylistLine.For(local, null));
        Assert.Equal(new PlaylistLine(ItemKind.File, "1:58:02", "Your copy", false), PlaylistLine.For(local, new LocalFile(@"C:\v\Film.mkv", 7082)));
        Assert.Equal("Your copy: Other.mkv", PlaylistLine.For(local, new LocalFile(@"C:\v\Other.mkv", 7082)).State);
        var differs = PlaylistLine.For(local, new LocalFile(@"C:\v\Film.mkv", 6000));
        Assert.True(differs.Warn);
        Assert.Equal("Length differs: yours 1:40:00", differs.State);

        var link = new Item("2", "url", "Clip", 65, "https://cdn.test/clip.mp4");
        Assert.Equal(new PlaylistLine(ItemKind.Link, "1:05", "Shared link", false), PlaylistLine.For(link, null));
        Assert.Equal("Your link: mine.mp4", PlaylistLine.For(link, null, new LocalPrefs.OwnLink("https://x.test/mine.mp4", "mine.mp4")).State);
        var yt = PlaylistLine.For(new Item("3", "youtube", "Trailer", null, "dQw4w9WgXcQ"), null);
        Assert.Equal(ItemKind.YouTube, yt.Kind);
        Assert.Equal("YouTube video, YouTube", yt.Spoken);
    }
}
