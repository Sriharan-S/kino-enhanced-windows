using System.Text.Json;
using Kino.Core.Media;
using Kino.Core.Protocol;

namespace Kino.Core.Tests;

/// <summary>Tracks for everyone (C-8.11, C-12.17, C-12.19): the wire shapes, matching, the policy (apply, rev, lock) and the panels' texts.</summary>
public class TracksForEveryoneTests
{
    private static readonly TrackRef[] Audio =
    [
        new(1, "jpn", "Japanese", "aac", 2),
        new(2, "eng", "English", "eac3", 6),
        new(3, "eng", "Commentary", "aac", 2),
    ];

    private static readonly TrackRef[] Subs =
    [
        new(1, "eng", "Full", "subrip", Forced: false),
        new(2, "eng", "Signs & Songs", "ass", Forced: true),
        new(3, "spa", null, "subrip", Forced: false),
    ];

    private static TrackPart Part(TrackRef? def, TrackRef[]? allowed = null, long rev = 1, string by = "Alice", bool offDefault = false, bool offAllowed = false) =>
        new(offDefault ? TrackOption.Off : def is null ? null : TrackOption.Of(def),
            allowed is null && !offAllowed ? null : [.. (allowed ?? []).Select(TrackOption.Of), .. offAllowed ? new[] { TrackOption.Off } : []],
            rev, by);

    // ---- Wire --------------------------------------------------------------------------------------

    [Fact]
    public void Item_tracks_parse_with_off_and_null_parts()
    {
        const string json = """
            {"type":"playlist","data":[{"id":"i1","kind":"local","name":"EP 01.mkv","duration":1420.5,
              "tracks":{"audio":{"default":{"index":2,"lang":"jpn","title":"Japanese","codec":"aac","channels":2},"allowed":null,"rev":3,"by":"Alice"},
                        "subtitle":{"default":"off","allowed":[{"index":1,"lang":"eng","forced":false},"off"],"rev":4,"by":"Alice"}}},
              {"id":"i2","kind":"url","name":"x","duration":null,"url":"https://e.com/x.mp4"}]}
            """;
        var pl = Assert.IsType<ServerMessage.PlaylistMsg>(ServerMessage.Parse(json));
        var t = pl.Data[0].Tracks!;
        Assert.Equal(new TrackRef(2, "jpn", "Japanese", "aac", 2), t.Audio!.Default!.Track);
        Assert.Null(t.Audio.Allowed);
        Assert.Equal(3, t.Audio.Rev);
        Assert.True(t.Subtitle!.Default!.IsOff);
        Assert.Equal(2, t.Subtitle.Allowed!.Length);
        Assert.True(t.Subtitle.Allowed[1].IsOff);
        Assert.False(t.Subtitle.Allowed[0].Track!.Forced);
        Assert.Null(pl.Data[1].Tracks);
    }

    [Fact]
    public void Item_tracks_message_leaves_out_unchanged_parts_and_sends_null_to_clear()
    {
        var set = ScreenSession.ItemTracksData("i1", new ScreenSession.TracksPartUpdate(TrackOption.Of(new TrackRef(2, "jpn", Codec: "aac", Channels: 2)), null), null);
        string json = JsonSerializer.Serialize(new { type = "item.tracks", data = (object)set }, ProtocolInfo.Json);
        Assert.Equal("""{"type":"item.tracks","data":{"id":"i1","audio":{"default":{"index":2,"lang":"jpn","codec":"aac","channels":2},"allowed":null}}}""", json);

        var clear = ScreenSession.ItemTracksData("i1", null, ScreenSession.TracksPartUpdate.Clear);
        Assert.Equal("""{"id":"i1","subtitle":null}""", clear.ToJsonString());

        var off = ScreenSession.ItemTracksData("i1", null, new ScreenSession.TracksPartUpdate(TrackOption.Off, [TrackOption.Of(new TrackRef(1, "eng", Forced: false)), TrackOption.Off]));
        Assert.Equal("""{"id":"i1","subtitle":{"default":"off","allowed":[{"index":1,"lang":"eng","forced":false},"off"]}}""", off.ToJsonString());
    }

    [Fact]
    public void Screen_youtube_quality_reads_numbers_and_auto_and_is_null_on_older_theatres()
    {
        ScreenInfo Screen(string extra) => Assert.IsType<ServerMessage.ScreenMsg>(ServerMessage.Parse(
            "{\"type\":\"screen\",\"data\":{\"code\":\"A\",\"name\":\"S\",\"visibility\":\"public\",\"maxViewers\":8,\"showDevices\":true" + extra + "}}")).Data;
        Assert.Equal(new YouTubeQualityValue(720), Screen(""","youtubeQuality":720""").YoutubeQuality);
        Assert.True(Screen(""","youtubeQuality":"auto" """).YoutubeQuality!.Value.IsAuto);
        Assert.Null(Screen("").YoutubeQuality);
        Assert.Equal(1080, Screen(""","youtubeQuality":"best" """).YoutubeQuality!.Value.Height); // unknown: the default
        Assert.Equal("""{"youtubeQuality":"auto"}""", JsonSerializer.Serialize(new { youtubeQuality = (YouTubeQualityValue?)YouTubeQualityValue.Auto }, ProtocolInfo.Json));
        Assert.Equal("""{"youtubeQuality":1440}""", JsonSerializer.Serialize(new { youtubeQuality = (YouTubeQualityValue?)new YouTubeQualityValue(1440) }, ProtocolInfo.Json));
        Assert.Equal("{}", JsonSerializer.Serialize(new { youtubeQuality = (YouTubeQualityValue?)null }, ProtocolInfo.Json));
    }

    [Fact]
    public void Permission_is_in_the_catalogue_after_subtitles_and_unknown_ones_are_kept_on_save()
    {
        var keys = Permissions.Catalogue.Select(c => c.Key).ToList();
        Assert.Equal(20, keys.Count);
        Assert.Equal(Permissions.TracksControl, keys[8]);
        Assert.Equal("Choose tracks for everyone", Permissions.Catalogue[8].Label);
        Assert.Equal(["chat.send", "future.thing"], Permissions.KeepUnknown(["chat.send"], ["chat.gif", "future.thing"]));
        Assert.Equal(["tracks.control"], Permissions.KeepUnknown(["tracks.control"], ["tracks.control"]));
    }

    // ---- Matching and describing ------------------------------------------------------------------

    [Fact]
    public void Describe_follows_the_wire_rules()
    {
        var t = TrackMatch.Describe(2, TrackKind.Audio, "und", new string('x', 120), "e-ac-3", 6, true);
        Assert.Null(t.Lang);
        Assert.Equal(100, t.Title!.Length);
        Assert.Equal("e-ac-3", t.Codec);
        Assert.Equal(6, t.Channels);
        Assert.Null(t.Forced); // audio
        var s = TrackMatch.Describe(1, TrackKind.Subtitle, "pt-BR", "  Full  ", "hdmv_pgs_subtitle", 2, true);
        Assert.Equal("pt-BR", s.Lang);
        Assert.Equal("Full", s.Title);
        Assert.Null(s.Channels); // subtitles
        Assert.True(s.Forced);
        var yt = TrackMatch.Describe(1, TrackKind.Audio, "en-US", "English (United States) original", "opus", 2, null, codecAndChannels: false);
        Assert.Equal(new TrackRef(1, "en-US", "English (United States) original"), yt);
        Assert.Null(TrackMatch.Describe(1, TrackKind.Audio, "not a tag!", null, "bad codec", null, null).Lang);
    }

    [Fact]
    public void Matching_finds_the_same_track_in_another_copy()
    {
        Assert.Equal(TrackPick.Track(2), TrackMatch.Match(TrackOption.Of(new TrackRef(1, "en", "English", "eac3", 6)), Audio));
        Assert.Equal(TrackPick.Track(3), TrackMatch.Match(TrackOption.Of(new TrackRef(1, "eng", "commentary")), Audio));
        Assert.Equal(TrackPick.Off, TrackMatch.Match(TrackOption.Off, Subs));
        Assert.Null(TrackMatch.Match(TrackOption.Of(new TrackRef(1, "kor")), Audio));
    }

    // ---- Policy: applying ----------------------------------------------------------------------------

    [Fact]
    public void A_default_is_applied_when_the_item_loads_instead_of_the_automatic_choice()
    {
        var p = new TrackPolicy();
        var d = p.OnItemLoaded("i1", TrackKind.Audio, Part(new TrackRef(2, "eng", "English")), Audio, TrackPick.Track(1), exempt: false);
        Assert.Equal(TrackPick.Track(2), d.Select);
        Assert.Null(d.Notice); // no notice on load
        Assert.Equal(1, p.AppliedRev("i1", TrackKind.Audio));
    }

    [Fact]
    public void Without_a_part_nothing_is_selected_and_the_own_pick_stands()
    {
        var p = new TrackPolicy();
        p.RecordOwnPick("i1", TrackKind.Audio, TrackPick.Track(3));
        var d = p.OnItemLoaded("i1", TrackKind.Audio, null, Audio, TrackPick.Track(1), false);
        Assert.Null(d.Select);
        Assert.Equal(TrackPick.Track(3), p.OwnPick("i1", TrackKind.Audio));
    }

    [Fact]
    public void An_own_pick_under_the_same_rev_is_kept_when_the_item_loads_again()
    {
        var p = new TrackPolicy();
        var part = Part(new TrackRef(2, "eng", "English"), rev: 5);
        p.OnItemLoaded("i1", TrackKind.Audio, part, Audio, TrackPick.Track(1), false);
        p.RecordOwnPick("i1", TrackKind.Audio, TrackPick.Track(3)); // under rev 5
        var again = p.OnItemLoaded("i1", TrackKind.Audio, part, Audio, TrackPick.Track(1), false); // a reload (quality, reconnect)
        Assert.Null(again.Select); // the app puts the own pick back
        // A pick made before the part existed (no rev) doesn't survive a load with the part.
        var q = new TrackPolicy();
        q.RecordOwnPick("i1", TrackKind.Audio, TrackPick.Track(3));
        Assert.Equal(TrackPick.Track(2), q.OnItemLoaded("i1", TrackKind.Audio, part, Audio, TrackPick.Track(1), false).Select);
    }

    [Fact]
    public void An_own_pick_outside_a_lock_is_not_kept()
    {
        var p = new TrackPolicy();
        var part = Part(new TrackRef(2, "eng", "English"), allowed: [new TrackRef(2, "eng", "English"), new TrackRef(1, "jpn")], rev: 5);
        p.OnItemLoaded("i1", TrackKind.Audio, part, Audio, TrackPick.Track(1), false);
        p.RecordOwnPick("i1", TrackKind.Audio, TrackPick.Track(3));
        Assert.Equal(TrackPick.Track(2), p.OnItemLoaded("i1", TrackKind.Audio, part, Audio, TrackPick.Track(3), false).Select);
    }

    [Fact]
    public void A_higher_rev_overrides_the_viewers_pick_with_a_notice_naming_the_setter()
    {
        var p = new TrackPolicy();
        p.OnItemLoaded("i1", TrackKind.Audio, Part(new TrackRef(2, "eng", "English"), rev: 3), Audio, TrackPick.Track(1), false);
        p.RecordOwnPick("i1", TrackKind.Audio, TrackPick.Track(1));
        Assert.Null(p.OnUpdate("i1", TrackKind.Audio, Part(new TrackRef(2, "eng", "English"), rev: 3), Audio, TrackPick.Track(1), false)); // same rev: nothing
        var d = p.OnUpdate("i1", TrackKind.Audio, Part(new TrackRef(2, "eng", "English"), rev: 7, by: "Bob"), Audio, TrackPick.Track(1), false)!;
        Assert.Equal(TrackPick.Track(2), d.Select);
        Assert.Equal("Bob chose the audio track for everyone: English · ENG · eac3 · 6 ch", d.Notice);
        Assert.Null(p.OwnPick("i1", TrackKind.Audio));
        Assert.Equal(7, p.AppliedRev("i1", TrackKind.Audio));
    }

    [Fact]
    public void The_setters_own_change_applies_without_a_notice()
    {
        var p = new TrackPolicy();
        var d = p.OnUpdate("i1", TrackKind.Subtitle, Part(null, rev: 2, offDefault: true), Subs, TrackPick.Track(1), exempt: true, ownChange: true)!;
        Assert.Equal(TrackPick.Off, d.Select);
        Assert.Null(d.Notice);
    }

    [Fact]
    public void Subtitles_off_for_everyone_says_off()
    {
        var p = new TrackPolicy();
        var d = p.OnUpdate("i1", TrackKind.Subtitle, Part(null, rev: 2, offDefault: true), Subs, TrackPick.Track(1), false)!;
        Assert.Equal("Alice chose the subtitles for everyone: Off", d.Notice);
    }

    [Fact]
    public void No_match_keeps_the_automatic_choice_and_says_so()
    {
        var p = new TrackPolicy();
        var d = p.OnUpdate("i1", TrackKind.Audio, Part(new TrackRef(4, "kor", "Korean"), rev: 2), Audio, TrackPick.Track(1), false)!;
        Assert.Null(d.Select);
        const string text = "Your copy doesn't have the audio track chosen for everyone (Korean · KOR), so Kino kept its own choice.";
        Assert.Equal(text, d.Notice);
        Assert.Equal(text, d.Note);
        Assert.Equal(text, p.Note("i1", TrackKind.Audio));
    }

    [Fact]
    public void A_lock_alone_keeps_an_allowed_track_and_moves_the_others_to_the_first_allowed()
    {
        var part = Part(null, allowed: [new TrackRef(3, "eng", "Commentary"), new TrackRef(2, "eng", "English")], rev: 4, by: "Carol");
        var keep = new TrackPolicy().OnUpdate("i1", TrackKind.Audio, part, Audio, TrackPick.Track(2), false)!;
        Assert.Null(keep.Select);
        Assert.Null(keep.Notice);
        var move = new TrackPolicy().OnUpdate("i1", TrackKind.Audio, part, Audio, TrackPick.Track(1), false)!;
        Assert.Equal(TrackPick.Track(3), move.Select);
        Assert.Equal("Carol limited the audio tracks; switched to Commentary · ENG · aac · 2 ch", move.Notice);
    }

    [Fact]
    public void Holders_of_the_permission_are_not_held_by_a_lock()
    {
        var part = Part(null, allowed: [new TrackRef(3, "eng", "Commentary")], rev: 4);
        var d = new TrackPolicy().OnUpdate("i1", TrackKind.Audio, part, Audio, TrackPick.Track(1), exempt: true)!;
        Assert.Null(d.Select);
        var panel = TrackPolicy.Panel(part, Audio, exempt: true);
        Assert.Null(panel.Allowed);
        Assert.Contains("Locked for viewers", panel.Lines);
    }

    [Fact]
    public void A_lock_with_nothing_in_this_copy_does_not_apply_and_says_so()
    {
        var part = Part(null, allowed: [new TrackRef(1, "kor")], rev: 4);
        var d = new TrackPolicy().OnUpdate("i1", TrackKind.Audio, part, Audio, TrackPick.Track(1), false)!;
        Assert.Null(d.Select);
        Assert.Equal("None of the audio tracks allowed for everyone are in your copy, so you can pick any.", d.Note);
        Assert.Null(TrackPolicy.Panel(part, Audio, false).Allowed);
    }

    [Fact]
    public void A_subtitle_lock_with_off_allows_off_and_rules_out_other_files()
    {
        var part = Part(null, allowed: [new TrackRef(1, "eng", "Full")], rev: 2, offAllowed: true);
        var set = TrackMatch.Allowed(part, Subs)!;
        Assert.True(set.Allows(TrackPick.Off));
        Assert.True(set.Allows(TrackPick.Track(1)));
        Assert.False(set.Allows(TrackPick.Track(2)));
        Assert.False(set.Allows(TrackPick.Other)); // your own file or a shared one
        var d = new TrackPolicy().OnUpdate("i1", TrackKind.Subtitle, part, Subs, TrackPick.Other, false)!;
        Assert.Equal(TrackPick.Track(1), d.Select); // the first allowed entry
    }

    [Fact]
    public void A_cleared_part_frees_the_viewer_and_keeps_the_track()
    {
        var p = new TrackPolicy();
        p.OnUpdate("i1", TrackKind.Audio, Part(new TrackRef(2, "eng"), rev: 2), Audio, TrackPick.Track(1), false);
        var d = p.OnUpdate("i1", TrackKind.Audio, null, Audio, TrackPick.Track(2), false)!;
        Assert.Null(d.Select);
        Assert.Null(p.AppliedRev("i1", TrackKind.Audio));
        Assert.Null(p.OnUpdate("i1", TrackKind.Audio, null, Audio, TrackPick.Track(2), false)); // already free
        // Set again later (the screen's counter only grows): applies again.
        Assert.Equal(TrackPick.Track(2), p.OnUpdate("i1", TrackKind.Audio, Part(new TrackRef(2, "eng"), rev: 9), Audio, TrackPick.Track(1), false)!.Select);
    }

    [Fact]
    public void A_resend_of_the_same_choice_puts_everyone_back()
    {
        var p = new TrackPolicy();
        p.OnUpdate("i1", TrackKind.Audio, Part(new TrackRef(2, "eng"), rev: 2), Audio, TrackPick.Track(1), false);
        p.RecordOwnPick("i1", TrackKind.Audio, TrackPick.Track(3));
        Assert.Equal(TrackPick.Track(2), p.OnUpdate("i1", TrackKind.Audio, Part(new TrackRef(2, "eng"), rev: 3), Audio, TrackPick.Track(3), false)!.Select);
    }

    [Fact]
    public void Items_are_kept_apart_and_a_change_for_another_item_waits_for_its_load()
    {
        var p = new TrackPolicy();
        p.OnUpdate("i1", TrackKind.Audio, Part(new TrackRef(2, "eng"), rev: 2), Audio, TrackPick.Track(1), false);
        Assert.Null(p.AppliedRev("i2", TrackKind.Audio));
        Assert.Equal(TrackPick.Track(2), p.OnItemLoaded("i2", TrackKind.Audio, Part(new TrackRef(2, "eng"), rev: 6), Audio, TrackPick.Track(1), false).Select);
        p.Reset();
        Assert.Null(p.AppliedRev("i1", TrackKind.Audio));
    }

    [Fact]
    public void Panel_texts_name_the_setter_and_the_tracks()
    {
        var part = Part(new TrackRef(1, "eng", "Full"), allowed: [new TrackRef(1, "eng", "Full"), new TrackRef(2, "eng", "Signs & Songs")], rev: 2, by: "Dana", offAllowed: true);
        var panel = TrackPolicy.Panel(part, Subs, exempt: false);
        Assert.Equal(["For everyone: Full · ENG · subrip (chosen by Dana)", "Viewers may choose: Full · ENG · subrip, Signs & Songs · ENG · ass · Forced, Off"], panel.Lines);
        Assert.Equal("Locked by Dana", panel.LockedTip);
        Assert.Equal([1, 2], panel.Allowed!.Indexes.ToArray());
        Assert.Empty(TrackPolicy.Panel(null, Subs, false).Lines);
    }
}
