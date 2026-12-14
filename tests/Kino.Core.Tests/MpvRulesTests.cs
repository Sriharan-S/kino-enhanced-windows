using Kino.Core;
using Kino.Core.Media;

namespace Kino.Core.Tests;

/// <summary>0.6.1: the track list, per-file options, user agents, which libmpv messages are logged, the sound fallback.</summary>
public class MpvRulesTests
{
    // libmpv 0.42's track-list read as a string (offscreen, testdata/sync-test.mkv with its .srt), trimmed.
    private const string TrackListJson =
        """[{"id":1,"type":"video","src-id":1,"image":false,"default":false,"external":false,"selected":true,"codec":"mpeg4","demux-w":1280},""" +
        """{"id":1,"type":"audio","src-id":2,"audio-channels":1,"default":true,"external":false,"selected":true,"codec":"aac","demux-channel-count":1,"lang":"eng"},""" +
        """{"id":2,"type":"audio","title":"Commentary","external":false,"selected":false,"codec":"ac3","demux-channel-count":6},""" +
        """{"id":1,"type":"sub","title":"srt","external":true,"selected":true,"codec":"subrip"}]""";

    [Fact]
    public void TheTrackListIsReadFromLibmpvsJson()
    {
        var tracks = MpvRules.ParseTracks(TrackListJson);
        Assert.Equal(4, tracks.Count);
        var audio = tracks.Where(t => t.Type == "audio").ToList();
        Assert.Equal("ENG · aac · 1 ch", audio[0].Label);
        Assert.True(audio[0].Selected && audio[0].Default);
        Assert.Equal("Commentary · ac3 · 6 ch", audio[1].Label);
        Assert.True(tracks.Single(t => t.Type == "sub").External);
        Assert.Equal("audio 1 (eng, aac, 1 ch, selected)", audio[0].LogText);
        Assert.Equal("Track 7", new MediaTrack(7, "sub", null, null, null, null, false, false, false).Label);
    }

    /// <summary>0.7.0: a subtitle track's forced flag and an added file's path (YouTube's captions are found by it).</summary>
    [Fact]
    public void ForcedAndTheAddedFilesPathAreRead()
    {
        var tracks = MpvRules.ParseTracks("""[{"id":1,"type":"sub","forced":true,"external":false,"codec":"ass"},{"id":2,"type":"sub","external":true,"external-filename":"C:\\t\\v.1.en.vtt","title":"English (auto-generated)","lang":"en"},{"id":3,"type":"sub"}]""");
        Assert.True(tracks[0].Forced);
        Assert.Null(tracks[0].ExternalFile);
        Assert.Equal(@"C:\t\v.1.en.vtt", tracks[1].ExternalFile);
        Assert.Null(tracks[2].Forced);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{\"id\":1}")]
    [InlineData("[{\"type\":\"audio\"},42,\"x\"]")]
    public void AnUnreadableTrackListIsEmpty(string? json) => Assert.Empty(MpvRules.ParseTracks(json));

    [Fact]
    public void AChoiceIsReappliedOnlyWhenTheFileHasThatTrack()
    {
        var tracks = MpvRules.ParseTracks(TrackListJson);
        Assert.Equal(2, MpvRules.Reapply(tracks, "audio", 2));
        Assert.Null(MpvRules.Reapply(tracks, "audio", 1)); // already playing
        Assert.Null(MpvRules.Reapply(tracks, "audio", 5)); // not in this file: libmpv's choice stands, never silence
        Assert.Null(MpvRules.Reapply(tracks, "audio", null));
        Assert.True(MpvRules.Exists(tracks, "sub", 1));
        Assert.False(MpvRules.Exists(tracks, "sub", 2));
    }

    [Fact]
    public void EachFileStartsWithAutomaticTracks()
    {
        Assert.Equal("aid=auto,sid=auto", MpvRules.LoadOptions(@"C:\films\a.mkv"));
        Assert.Equal("aid=auto,sid=auto,user-agent=%6%libmpv", MpvRules.LoadOptions("https://cdn.example.com/a.mp4"));
        string drive = MpvRules.LoadOptions("https://drive.usercontent.google.com/download?id=1AbCdEfGhIjKlMnOp&export=download&confirm=t");
        Assert.Equal($"aid=auto,sid=auto,user-agent=%{MpvRules.BrowserUserAgent.Length}%{MpvRules.BrowserUserAgent}", drive);
        Assert.Contains(",", MpvRules.BrowserUserAgent); // why the value is escaped by its length
    }

    [Theory]
    [InlineData("https://drive.usercontent.google.com/download?id=1", true)]
    [InlineData("https://drive.google.com/file/d/1/view", true)]
    [InlineData("https://doc-0s-1c-docs.googleusercontent.com/docs/x", true)]
    [InlineData("https://example.com/v.mp4", false)]
    [InlineData("https://notgoogleusercontent.com/v.mp4", false)]
    [InlineData(null, false)]
    public void GooglesHostsGetABrowsersUserAgent(string? url, bool browser) =>
        Assert.Equal(browser ? MpvRules.BrowserUserAgent : MpvRules.PlayerUserAgent, MpvRules.UserAgentFor(url));

    [Fact]
    public void EscapeCountsBytes() => Assert.Equal("%7%a,b ñc", MpvRules.Escape("a,b ñc"));

    [Theory]
    [InlineData("cplayer", "info", false, true)]
    [InlineData("ao/wasapi", "error", false, true)]
    [InlineData("ffmpeg/demuxer", "warn", false, true)]
    [InlineData("ao/wasapi", "v", false, false)]
    [InlineData("ao/wasapi", "v", true, true)]
    [InlineData("ffmpeg/demuxer", "v", true, true)]
    [InlineData("vo/gpu-next/libplacebo", "v", true, false)]
    [InlineData("osd/libass", "v", true, false)]
    [InlineData("cplayer", "debug", true, false)]
    [InlineData(null, "v", true, false)]
    public void VerboseMessagesOnlyFromTheTrackModulesDuringATrackChange(string? prefix, string level, bool trackChange, bool kept) =>
        Assert.Equal(kept, MpvRules.Keep(prefix, level, trackChange));

    [Fact]
    public void LevelsMapToTheLogs()
    {
        Assert.Equal(LogLevel.Error, MpvRules.LevelOf("fatal"));
        Assert.Equal(LogLevel.Warn, MpvRules.LevelOf("warn"));
        Assert.Equal(LogLevel.Info, MpvRules.LevelOf("info"));
        Assert.Equal(LogLevel.Debug, MpvRules.LevelOf("v"));
    }

    [Theory]
    [InlineData("cplayer", "Could not open/initialize audio device -> no sound.", true)]
    [InlineData("ao", "Failed to initialize audio driver 'wasapi'", true)]
    [InlineData("ao/wasapi", "thread_init failed!", true)]
    [InlineData("ao/wasapi", "init failed!", true)]
    [InlineData("cplayer", "AO: [wasapi] 48000Hz stereo 2ch float", false)]
    [InlineData(null, null, false)]
    public void SoundOutputFailuresAreRecognised(string? prefix, string? text, bool failure) =>
        Assert.Equal(failure, MpvRules.IsAudioOutputFailure(prefix, text));

    [Fact]
    public void SoundOutputStartIsRecognised()
    {
        Assert.True(MpvRules.IsAudioOutputStarted("AO: [wasapi] 48000Hz stereo 2ch float"));
        Assert.False(MpvRules.IsAudioOutputStarted("VO: [gpu-next] 1280x720 yuv420p"));
    }

    [Fact]
    public void TheSoundFallbackTriesWasapiThenTheDefaultThenGivesUp()
    {
        var f = new AudioFallback();
        Assert.Equal(AudioFallbackStep.UseWasapi, f.OnFailure(0));
        Assert.Equal(AudioFallbackStep.Wait, f.OnFailure(500)); // the same failure's other lines
        Assert.Equal(AudioFallbackStep.UseDefault, f.OnFailure(5000));
        Assert.Equal(AudioFallbackStep.GiveUp, f.OnFailure(10_000));
        Assert.Equal(AudioFallbackStep.Wait, f.OnFailure(20_000)); // said once
        f.Reset(); // it started, or another file
        Assert.Equal(AudioFallbackStep.UseWasapi, f.OnFailure(30_000));
    }
}

/// <summary>Drive's "download anyway" form, whatever the attribute order or quotes (0.6.1).</summary>
public class DriveConfirmFormTests
{
    [Fact]
    public void TheFormIsReadInAnyAttributeOrder()
    {
        const string page = """
            <html><title>Google Drive - Virus scan warning</title><form id='download-form' method="get" action='https://drive.usercontent.google.com/download'>
            <input type="submit" id="uc-download-link" value="Download anyway"/>
            <input value="1AbCdEfGhIjKlMnOpQrStUv" name="id" type="hidden">
            <input name=export type=hidden value=download>
            <input type='hidden' value='t' name='confirm'>
            <input type="hidden" name="uuid" value="5f3e&amp;11aa"></form>
            """;
        Assert.Equal("https://drive.usercontent.google.com/download?id=1AbCdEfGhIjKlMnOpQrStUv&export=download&confirm=t&uuid=5f3e%2611aa",
            GoogleDrive.ConfirmLink(page));
        Assert.Equal(DriveOutcome.VirusScan, GoogleDrive.Classify(new LinkAnswer(LinkKind.WebPage) { Page = page }));
    }

    [Fact]
    public void AnotherFormsActionIsntFollowed() =>
        Assert.Null(GoogleDrive.ConfirmLink("<form action=\"https://evil.example/download\"><input type=\"hidden\" name=\"id\" value=\"1AbCdEfGhIjKlMnOpQrStUv\"></form>"));
}

public class MpvChapterListTests
{
    [Fact]
    public void ChaptersAreReadFromLibmpvsJson()
    {
        var list = MpvRules.ParseChapters("""[{"title":"Opening","time":0.000000},{"time":312.5},{"title":"End","time":"x"},{"title":"Credits","time":5400.25}]""");
        Assert.Equal([(0.0, "Opening"), (312.5, null), (5400.25, "Credits")], list);
        Assert.Empty(MpvRules.ParseChapters("[]"));
        Assert.Empty(MpvRules.ParseChapters(null));
        Assert.Empty(MpvRules.ParseChapters("{"));
    }
}

public class MpvOddJsonTests
{
    [Fact]
    public void FieldsOfTheWrongKindAreSkippedNotThrown()
    {
        Assert.Single(MpvRules.ParseTracks("""[{"id":"1","type":"audio"},{"id":2,"type":"audio","demux-channel-count":"six"}]"""));
        Assert.Null(MpvRules.ParseTracks("""[{"id":2,"type":"audio","demux-channel-count":"six"}]""")[0].Channels);
    }
}
