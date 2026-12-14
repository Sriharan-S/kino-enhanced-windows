using System.Runtime.InteropServices;
using Kino.Core.Media;
using Kino.Core.Protocol;

namespace Kino.Core.Tests;

/// <summary>
/// Native YouTube (C-14.14 to C-14.17, C-16.10): yt-dlp's JSON (saved fixtures in Fixtures/youtube, made from yt-dlp
/// 2026.12.12's answer for a public video with every link, signature and address replaced), the stream choice per quality,
/// the address handed to libmpv, the quality texts, the fallback rules and the yt-dlp helpers.
/// </summary>
public class YouTubeNativeTests
{
    private static YtInfo Fixture(string name)
    {
        var root = ProtocolTests.RepoRoot();
        Assert.NotNull(root);
        return YtInfo.Parse(File.ReadAllText(Path.Combine(root.FullName, "tests", "Kino.Core.Tests", "Fixtures", "youtube", name + ".json")));
    }

    // ---- Parsing -----------------------------------------------------------------------------------

    [Fact]
    public void Parses_formats_headers_and_heights()
    {
        var info = Fixture("single-language");
        Assert.Equal("TESTVIDEO01", info.Id);
        Assert.Equal(635, info.Duration);
        Assert.False(info.IsLive);
        Assert.Equal([2160, 1440, 1080, 720, 480, 360, 240, 144], info.Heights);
        Assert.StartsWith("Mozilla/5.0", info.Headers["User-Agent"]);
        Assert.DoesNotContain(info.Formats, f => f.Playable && f.Ext == "mhtml"); // storyboards
    }

    [Fact]
    public void One_language_is_one_audio_track_named_by_its_language()
    {
        var info = Fixture("single-language");
        var a = Assert.Single(info.AudioLanguages);
        Assert.Equal("en", a.Lang);
        Assert.Equal("English", a.Name);
        Assert.True(a.Original);
        Assert.Equal("258", a.Format.Id); // yt-dlp's ba: the last audio-only format
    }

    [Fact]
    public void Dubbed_audio_lists_the_original_first_with_youtubes_names()
    {
        var info = Fixture("multi-language");
        Assert.Equal(["en-US", "es", "hi"], info.AudioLanguages.Select(a => a.Lang));
        Assert.Equal("English (United States) original", info.AudioLanguages[0].Name);
        Assert.True(info.AudioLanguages[0].Original);
        Assert.Equal("Spanish", info.AudioLanguages[1].Name);
        Assert.False(info.AudioLanguages[1].Original);
    }

    [Fact]
    public void Captions_are_the_uploaders_then_automatic_ones_in_the_videos_language_only()
    {
        var single = Fixture("single-language");
        var c = Assert.Single(single.Captions);
        Assert.Equal(new YtCaption("en", "English (auto-generated)", true, c.Url, "vtt"), c);
        Assert.Contains("fmt=vtt", c.Url);

        var multi = Fixture("multi-language");
        Assert.Equal(["English", "Spanish (Latin America)", "English (auto-generated)"], multi.Captions.Select(x => x.Title));
        Assert.Equal(["en", "es-419", "en"], multi.Captions.Select(x => x.Lang));
        Assert.DoesNotContain(multi.Captions, x => x.Url.Contains("live_chat"));
    }

    [Fact]
    public void Chapters_are_read_in_order_for_libmpv()
    {
        var info = Fixture("single-language");
        Assert.Equal([(0.0, "Opening"), (95.5, "Rabbit")], info.Chapters);
        Assert.Equal(";FFMETADATA1\n[CHAPTER]\nTIMEBASE=1/1000\nSTART=0\nEND=95500\ntitle=Opening\n[CHAPTER]\nTIMEBASE=1/1000\nSTART=95500\nEND=635000\ntitle=Rabbit\n", info.ChaptersFile());
        Assert.Null(Fixture("multi-language").ChaptersFile());
        var odd = info with { Chapters = [(0, "A = B; #1 \\ x\ny")] };
        Assert.Contains(@"title=A \= B\; \#1 \\ x y" + "\n", odd.ChaptersFile());
        Assert.EndsWith(@",chapters-file=%8%C:\c.txt", YtStreams.LoadOptions(info, 1, null, @"C:\c.txt"));
    }

    [Fact]
    public void Live_streams_and_bad_answers_are_recognised()
    {
        Assert.True(Fixture("live").IsLive);
        Assert.Equal("yt-dlp's answer couldn't be read", Assert.Throws<YtException>(() => YtInfo.Parse("not json")).Reason);
        Assert.Equal("yt-dlp found no video formats", Assert.Throws<YtException>(() => YtInfo.Parse("""{"_type":"playlist","entries":[]}""")).Reason);
    }

    // ---- Format choice -----------------------------------------------------------------------------

    [Theory]
    [InlineData(1080, "399", 1080)]
    [InlineData(720, "398", 720)]
    [InlineData(2160, "401", 2160)]
    [InlineData(4320, "401", 2160)]
    [InlineData(144, "394", 144)]
    [InlineData(1000, "398", 720)]
    public void Best_video_at_most_the_cap_with_the_best_audio(int cap, string video, int height)
    {
        var choice = YtStreams.Choose(Fixture("single-language"), cap);
        Assert.Equal(YtChoiceKind.BestUnderCap, choice.Kind);
        Assert.Equal(video, choice.Video.Id);
        Assert.Equal(height, choice.Video.Height);
        Assert.Equal("258", choice.Audio!.Id);
    }

    [Fact]
    public void Nothing_that_small_plays_the_smallest()
    {
        var choice = YtStreams.Choose(Fixture("single-language"), 100);
        Assert.Equal(YtChoiceKind.Smallest, choice.Kind);
        Assert.Equal(144, choice.Video.Height);
        Assert.NotNull(choice.Audio);
    }

    [Fact]
    public void Muxed_only_videos_play_their_muxed_format_and_drm_is_never_chosen()
    {
        var info = Fixture("only-muxed");
        var c = YtStreams.Choose(info, 1080);
        Assert.Equal("18", c.Video.Id); // 22drm is DRM
        Assert.Null(c.Audio);
        Assert.Equal(c.Video.Url, YtStreams.Edl(info, c).Address); // no EDL for one stream
        Assert.Equal("17", YtStreams.Choose(info, 144).Video.Id);
    }

    [Fact]
    public void Audio_language_choice_picks_that_languages_best_format()
    {
        var info = Fixture("multi-language");
        Assert.Equal("es", YtStreams.Choose(info, 1080, "es").Audio!.Language);
        Assert.Equal("en-US", YtStreams.Choose(info, 1080).Audio!.Language);
        Assert.Equal("en-US", YtStreams.Choose(info, 1080, "xx").Audio!.Language); // unknown: the original
    }

    [Fact]
    public void The_address_puts_every_language_in_one_timeline_and_opens_only_the_chosen_one()
    {
        var info = Fixture("multi-language");
        var (address, aid) = YtStreams.Edl(info, YtStreams.Choose(info, 720, "es"));
        Assert.StartsWith("edl://!new_stream;!no_clip;!no_chapters;%", address);
        Assert.Equal(2, aid);
        var streams = address["edl://".Length..].Split("!new_stream;").Where(s => s.Length > 0).ToList();
        Assert.Equal(4, streams.Count); // video + three languages
        Assert.Contains("!delay_open,media_type=audio,codec=aac;!track_meta,lang=%5%en-US,title=%32%English (United States) original;", streams[1]);
        Assert.Contains(",length=635", streams[1]);
        Assert.DoesNotContain("!delay_open", streams[2]); // the chosen one (Spanish) opens at once
        Assert.Contains("lang=%2%es,title=%7%Spanish", streams[2]);
        // Each address is escaped by its length, so its ; , and % stay inside it.
        var v = YtStreams.Choose(info, 720).Video.Url;
        Assert.Contains($"%{System.Text.Encoding.UTF8.GetByteCount(v)}%{v}", streams[0]);
    }

    [Fact]
    public void Load_options_carry_the_user_agent_safe_headers_the_audio_track_and_the_start()
    {
        var info = Fixture("single-language");
        string o = YtStreams.LoadOptions(info, 1, 12.5);
        Assert.StartsWith("aid=1,sid=no,user-agent=%", o);
        Assert.Contains("http-header-fields=%24%Sec-Fetch-Mode: navigate", o);
        Assert.DoesNotContain("Accept:", o); // its value has commas
        Assert.EndsWith(",start=12.5", o);
        Assert.StartsWith("aid=auto,sid=no", YtStreams.LoadOptions(info, null));
    }

    [Fact]
    public void Codec_names_for_streams_opened_later()
    {
        Assert.Equal("aac", YtStreams.MpvCodec("mp4a.40.2"));
        Assert.Equal("opus", YtStreams.MpvCodec("opus"));
        Assert.Equal("eac3", YtStreams.MpvCodec("ec-3"));
        Assert.Equal("av1", YtStreams.MpvCodec("av01.0.08M.08"));
        Assert.Equal("vp9", YtStreams.MpvCodec("vp09.00.40.08"));
        Assert.Equal("h264", YtStreams.MpvCodec("avc1.64002A"));
        Assert.Null(YtStreams.MpvCodec("iamf.001.001.Opus"));
        Assert.Null(YtStreams.MpvCodec("none"));
    }

    [Fact]
    public void Logs_show_streams_as_host_and_path_only()
    {
        var info = Fixture("multi-language");
        var (address, _) = YtStreams.Edl(info, YtStreams.Choose(info, 1080));
        string text = YtStreams.LogText(address);
        Assert.Equal("edl (https://rr1---sn-test.googlevideo.com/videoplayback)", text);
        string line = LogText.Scrub("[ffmpeg] https: HTTP error 403 https://rr1---sn-test.googlevideo.com/videoplayback?ip=203.0.113.5&sig=X&lsig=Y&n=Z done");
        Assert.DoesNotContain("203.0.113.5", line);
        Assert.DoesNotContain("lsig", line);
        Assert.Contains("https://rr1---sn-test.googlevideo.com/videoplayback?…", line);
        Assert.DoesNotContain("signature", LogText.Scrub("GET https://www.youtube.com/api/timedtext?v=x&signature=abc&lang=en"));
    }

    // ---- Quality -----------------------------------------------------------------------------------

    [Fact]
    public void The_cap_comes_from_the_viewer_then_the_screen_then_1080()
    {
        Assert.Equal((1080, QualitySource.Screen), YouTubeQuality.Cap(null, null, 1440));
        Assert.Equal((720, QualitySource.Screen), YouTubeQuality.Cap("screen", new YouTubeQualityValue(720), 1440));
        Assert.Equal((1440, QualitySource.ScreenAuto), YouTubeQuality.Cap("screen", YouTubeQualityValue.Auto, 1440));
        Assert.Equal((2160, QualitySource.ScreenAuto), YouTubeQuality.Cap("screen", YouTubeQualityValue.Auto, 1600)); // rounded up
        Assert.Equal((480, QualitySource.Own), YouTubeQuality.Cap("480", new YouTubeQualityValue(2160), 1440));
        Assert.Equal((1080, QualitySource.OwnAuto), YouTubeQuality.Cap("auto", new YouTubeQualityValue(144), 1080));
        Assert.Equal((1080, QualitySource.Screen), YouTubeQuality.Cap("rubbish", null, 0));
        Assert.Equal(4320, YouTubeQuality.RoundUp(5000));
        Assert.Equal(1080, YouTubeQuality.RoundUp(0));
        Assert.Equal(720, YouTubeQuality.RoundUp(721 - 1));
    }

    [Fact]
    public void Quality_texts_say_where_the_height_comes_from()
    {
        Assert.Equal("Quality: 1080p (screen default)", YouTubeQuality.Status(1080, 1080, QualitySource.Screen, 2160));
        Assert.Equal("Quality: 720p (your choice)", YouTubeQuality.Status(720, 720, QualitySource.Own, 2160));
        Assert.Equal("Quality: 720p (the highest this video has)", YouTubeQuality.Status(720, 1080, QualitySource.Screen, 720));
        Assert.Equal("Quality: Auto (1440p)", YouTubeQuality.Status(1440, 1440, QualitySource.OwnAuto, 2160));
        Assert.Equal("Quality: 240p (the lowest this video has)", YouTubeQuality.Status(240, 144, QualitySource.Own, 1080));
        Assert.Equal("2160p (4K)", YouTubeQuality.HeightLabel(2160));
        Assert.Equal("4320p (8K)", YouTubeQuality.HeightLabel(4320));
    }

    [Fact]
    public void Picture_panel_and_settings_lists()
    {
        var o = YouTubeQuality.Options(new YouTubeQualityValue(1080), [720, 2160, 1080, 720]);
        Assert.Equal(["Screen default (1080p)", "Auto (this device decides)", "2160p (4K)", "1080p", "720p"], o.Select(x => x.Label));
        Assert.Equal(["screen", "auto", "2160", "1080", "720"], o.Select(x => x.Pref));
        Assert.Equal("Screen default (Auto)", YouTubeQuality.Options(YouTubeQualityValue.Auto, []).First().Label);
        Assert.Equal("Screen default (1080p)", YouTubeQuality.Options(null, []).First().Label);
        Assert.Equal(["Auto", "144p", "240p", "360p", "480p", "720p", "1080p", "1440p", "2160p (4K)", "4320p (8K)"], YouTubeQuality.SettingOptions.Select(x => x.Label));
        Assert.Equal(6, YouTubeQuality.SettingIndex(null)); // 1080
        Assert.Equal(0, YouTubeQuality.SettingIndex(YouTubeQualityValue.Auto));
        Assert.Equal(5, YouTubeQuality.SettingIndex(new YouTubeQualityValue(700))); // closest: 720
        Assert.Equal("screen", YouTubeQuality.NormalisePref(null));
        Assert.Equal("auto", YouTubeQuality.NormalisePref("auto"));
        Assert.Equal("720", YouTubeQuality.NormalisePref("720"));
        Assert.Equal("screen", YouTubeQuality.NormalisePref("-5"));
    }

    [Fact]
    public void Quality_preference_is_kept_on_the_device()
    {
        string file = Path.Combine(Path.GetTempPath(), $"kino-prefs-{Guid.NewGuid():N}.json");
        try
        {
            var prefs = new LocalPrefs { YouTubeQuality = "720" };
            prefs.Save(file);
            Assert.Equal("720", LocalPrefs.Load(file).YouTubeQuality);
            Assert.Contains("\"youtubeQuality\"", File.ReadAllText(file));
            Assert.Equal("screen", new LocalPrefs().YouTubeQuality);
        }
        finally { File.Delete(file); }
    }

    // ---- Fallback ----------------------------------------------------------------------------------

    [Fact]
    public void No_picture_within_20_seconds_falls_back()
    {
        var p = new YtPlayback();
        p.Loading("i1", 1_000);
        Assert.False(p.PictureOverdue(20_999));
        Assert.True(p.PictureOverdue(21_000));
        p.Picture("i1");
        Assert.False(p.PictureOverdue(60_000));
    }

    [Fact]
    public void A_failure_before_the_picture_falls_back_and_after_it_is_retried_once()
    {
        var p = new YtPlayback();
        p.Loading("i1", 0);
        Assert.Equal(YtNext.Fallback, p.OnStreamError());

        var q = new YtPlayback();
        q.Loading("i1", 0);
        q.Picture("i1");
        Assert.Equal(YtNext.Retry, q.OnStreamError());
        q.Loading("i1", 5_000); // the retry: same item
        q.Picture("i1");
        Assert.Equal(YtNext.Fallback, q.OnStreamError());
        q.Loading("i2", 9_000); // another item starts afresh
        q.Picture("i2");
        Assert.Equal(YtNext.Retry, q.OnStreamError());
    }

    [Fact]
    public void A_fallen_back_item_stays_in_youtubes_player_for_the_session()
    {
        var p = new YtPlayback();
        p.Loading("i1", 0);
        Assert.True(p.Fallback("i1", "it's a live stream"));
        Assert.False(p.Fallback("i1", "again"));
        Assert.True(p.InFallback("i1"));
        Assert.Equal("it's a live stream", p.Reason("i1"));
        Assert.Null(p.Current);
        Assert.Equal("Playing this video in YouTube's own player: Kino couldn't open it directly (it's a live stream).", YtPlayback.Notice("it's a live stream"));
        p.Reset();
        Assert.False(p.InFallback("i1"));
    }

    // ---- yt-dlp ------------------------------------------------------------------------------------

    [Theory]
    [InlineData("ERROR: [youtube] abc: Sign in to confirm your age. This video may be inappropriate for some users.", "it's age-restricted, and YouTube wants a sign-in")]
    [InlineData("ERROR: [youtube] abc: Sign in to confirm you’re not a bot.", "YouTube asked for a sign-in")]
    [InlineData("ERROR: [youtube] abc: Join this channel to get access to members-only content like this video", "it's for the channel's members")]
    [InlineData("ERROR: [youtube] abc: Private video. Sign in if you've been granted access to this video", "it's a private video")]
    [InlineData("ERROR: [youtube] abc: The uploader has not made this video available in your country", "it isn't available in this country")]
    [InlineData("ERROR: [youtube] abc: This video is DRM protected", "it's protected (DRM)")]
    [InlineData("ERROR: [youtube] abc: This live event will begin in 3 hours.", "it's a live stream")]
    [InlineData("ERROR: [youtube] abc: Video unavailable", "the video isn't available")]
    [InlineData("WARNING: x\nERROR: [youtube] abc: Unable to download API page: <urlopen error [Errno 11001] getaddrinfo failed>", "yt-dlp couldn't reach YouTube")]
    [InlineData("ERROR: [youtube] abc: Something new", "yt-dlp: Something new")]
    [InlineData("WARNING: only a warning", null)]
    public void Errors_become_reasons(string stderr, string? reason) => Assert.Equal(reason, YtDlp.Explain(stderr));

    [Fact]
    public void Log_lines_are_errors_and_warnings_without_the_ffmpeg_one()
    {
        var lines = YtDlp.LogLines("[youtube] x: Downloading webpage\nWARNING: ffmpeg not found. The downloaded format may not be the best\nWARNING: Unknown codec iamf\nERROR: boom https://rr1.googlevideo.com/videoplayback?ip=1.2.3.4&sig=x").ToList();
        Assert.Equal(2, lines.Count);
        Assert.Equal("WARNING: Unknown codec iamf", lines[0]);
        Assert.DoesNotContain("1.2.3.4", lines[1]);
    }

    [Fact]
    public void Arguments_use_only_quickjs_kinos_cache_and_no_user_config()
    {
        var args = YtDlp.Arguments("aqz-KE-bpKQ", @"C:\Kino\yt-dlp\qjs.exe", @"C:\Data\yt-dlp\cache");
        Assert.Equal(["--ignore-config", "--no-playlist", "--no-progress", "--no-colors", "--no-js-runtimes", "--js-runtimes", @"quickjs:C:\Kino\yt-dlp\qjs.exe",
                      "--compat-options", "no-certifi", "--cache-dir", @"C:\Data\yt-dlp\cache", "-J", "--", "https://www.youtube.com/watch?v=aqz-KE-bpKQ"], args);
    }

    [Fact]
    public void Missing_files_are_said_before_anything_runs()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"kino-ytdlp-{Guid.NewGuid():N}");
        try
        {
            var y = new YtDlp(dir, dir);
            Assert.Equal("yt-dlp isn't on this PC", y.Unavailable());
            Directory.CreateDirectory(Path.Combine(dir, "yt-dlp"));
            File.WriteAllText(y.ShippedExe, "");
            Assert.Equal("the JavaScript runtime yt-dlp needs isn't on this PC", y.Unavailable());
            File.WriteAllText(y.Runtime, "");
            Assert.Null(y.Unavailable());
            Assert.Equal(y.ShippedExe, y.Exe);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Updater_helpers()
    {
        Assert.Equal(1, YtDlp.CompareVersions("2026.12.12.1", "2026.12.12"));
        Assert.Equal(-1, YtDlp.CompareVersions("2026.9.30", "2026.12.12"));
        Assert.Equal(0, YtDlp.CompareVersions("2026.12.12", "2026.12.12"));
        Assert.Equal("2026.12.12", YtDlpUpdater.TagFromLocation(new Uri("https://github.com/yt-dlp/yt-dlp/releases/tag/2026.12.12")));
        Assert.Null(YtDlpUpdater.TagFromLocation(new Uri("https://github.com/login")));
        Assert.Null(YtDlpUpdater.TagFromLocation(null));
        const string sums = "64dc23fcd1838b1c085d20b4e60c63add7d8847f93348f58f28dc91ddf9a07cf  yt-dlp\n4ecf269cf8d492df9a1e5c8b52658a2b531bb18cb7739045229707fa3d8c76b6  yt-dlp.exe\n3d672ebda85418e572033f6239c9f93f1c93b0db4f85460a84e62333e3e2a229  yt-dlp_arm64.exe\n";
        Assert.Equal("4ecf269cf8d492df9a1e5c8b52658a2b531bb18cb7739045229707fa3d8c76b6", YtDlpUpdater.HashFor(sums, "yt-dlp.exe"));
        Assert.Null(YtDlpUpdater.HashFor(sums, "yt-dlp_x86.exe"));
        Assert.Equal("yt-dlp.exe", YtDlpUpdater.AssetName(Architecture.X64));
        Assert.Equal("yt-dlp_x86.exe", YtDlpUpdater.AssetName(Architecture.X86));
        Assert.Equal("yt-dlp_arm64.exe", YtDlpUpdater.AssetName(Architecture.Arm64));
        var now = new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);
        Assert.True(YtDlpUpdater.Due(new YtDlpUpdater.State(null, null), now));
        Assert.False(YtDlpUpdater.Due(new YtDlpUpdater.State(now.AddHours(-23), null), now));
        Assert.True(YtDlpUpdater.Due(new YtDlpUpdater.State(now.AddHours(-24), null), now));
        Assert.True(YtDlpUpdater.Due(new YtDlpUpdater.State(now.AddDays(3), null), now)); // the clock moved back
    }

    [Fact]
    public void The_writable_copy_is_made_from_the_shipped_one_and_replaced_by_a_newer_shipped_one()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"kino-ytdlp-{Guid.NewGuid():N}");
        try
        {
            var y = new YtDlp(Path.Combine(dir, "app"), Path.Combine(dir, "data"));
            Directory.CreateDirectory(Path.GetDirectoryName(y.ShippedExe)!);
            File.WriteAllText(y.ShippedExe, "v1");
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(y.ShippedExe)!, "version.txt"), "2026.12.12\n");
            y.EnsureCopyAsync().GetAwaiter().GetResult();
            Assert.Equal("v1", File.ReadAllText(y.WritableExe));
            Assert.Equal("2026.12.12", YtDlpUpdater.ReadState(y.WritableExe).Version);
            Assert.Equal(y.WritableExe, y.Exe);
            // An update made the copy newer: a Kino with the same yt-dlp leaves it alone.
            File.WriteAllText(y.WritableExe, "v2");
            YtDlpUpdater.WriteState(y.WritableExe, new YtDlpUpdater.State(null, "2027.1.5"));
            y.EnsureCopyAsync().GetAwaiter().GetResult();
            Assert.Equal("v2", File.ReadAllText(y.WritableExe));
            // A newer Kino ships a newer yt-dlp: it replaces the copy.
            File.WriteAllText(y.ShippedExe, "v3");
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(y.ShippedExe)!, "version.txt"), "2027.2.1");
            y.EnsureCopyAsync().GetAwaiter().GetResult();
            Assert.Equal("v3", File.ReadAllText(y.WritableExe));
            Assert.Equal("2027.2.1", YtDlpUpdater.ReadState(y.WritableExe).Version);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
