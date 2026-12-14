using Kino.Core.Media;
using Kino.Core.Shell;

namespace Kino.Core.Tests;

/// <summary>0.7.1 (C-13.23): Open with Kino's registry keys, the command line and hand-off, and several files at once.</summary>
public class OpenWithTests
{
    /// <summary>HKEY_CURRENT_USER as a dictionary: nothing in these tests touches a real registry.</summary>
    private sealed class FakeRegistry : IUserRegistry
    {
        /// <summary>key (lower case) → value name ("" for the default) → (value, is REG_NONE).</summary>
        public readonly Dictionary<string, Dictionary<string, (string Value, bool None)>> Keys = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<string> Writes = [];

        private Dictionary<string, (string, bool)> Key(string key)
        {
            if (!Keys.TryGetValue(key, out var k)) Keys[key] = k = new(StringComparer.OrdinalIgnoreCase);
            return k;
        }

        public string? GetString(string key, string? name) =>
            Keys.TryGetValue(key, out var k) && k.TryGetValue(name ?? "", out var v) && !v.None ? v.Value : null;

        public void SetString(string key, string? name, string value)
        {
            Writes.Add(key);
            Key(key)[name ?? ""] = (value, false);
        }

        public void SetNone(string key, string name)
        {
            Writes.Add(key);
            Key(key)[name] = ("", true);
        }

        public void DeleteValue(string key, string name)
        {
            if (Keys.TryGetValue(key, out var k)) k.Remove(name);
        }

        public void DeleteTree(string key)
        {
            foreach (var k in Keys.Keys.Where(k => k.Equals(key, StringComparison.OrdinalIgnoreCase) || k.StartsWith(key + @"\", StringComparison.OrdinalIgnoreCase)).ToList())
                Keys.Remove(k);
        }

        public void DeleteIfEmpty(string key)
        {
            if (Keys.TryGetValue(key, out var k) && k.Count == 0 && !Keys.Keys.Any(o => o.StartsWith(key + @"\", StringComparison.OrdinalIgnoreCase)))
                Keys.Remove(key);
        }
    }

    private const string Exe = @"C:\Users\Ann\Kino Portable\Kino.exe";

    [Fact]
    public void RegisteringWritesTheProgIdsApplicationCapabilitiesAndEachExtension()
    {
        var reg = new FakeRegistry();
        OpenWithRegistration.Register(reg, Exe);

        foreach (var (progId, name) in new[] { ("Kino.Video", "Video file (Kino)"), ("Kino.Audio", "Audio file (Kino)") })
        {
            Assert.Equal(name, reg.GetString($@"Software\Classes\{progId}", null));
            Assert.Equal($"\"{Exe}\",0", reg.GetString($@"Software\Classes\{progId}\DefaultIcon", null));
            Assert.Equal("open", reg.GetString($@"Software\Classes\{progId}\shell", null));
            Assert.Equal($"\"{Exe}\" \"%1\"", reg.GetString($@"Software\Classes\{progId}\shell\open\command", null));
        }
        Assert.Equal("Kino", reg.GetString(@"Software\Classes\Applications\Kino.exe", "FriendlyAppName"));
        Assert.Equal($"\"{Exe}\" \"%1\"", reg.GetString(@"Software\Classes\Applications\Kino.exe\shell\open\command", null));
        Assert.Equal("Kino", reg.GetString(@"Software\Kino\Capabilities", "ApplicationName"));
        Assert.False(string.IsNullOrWhiteSpace(reg.GetString(@"Software\Kino\Capabilities", "ApplicationDescription")));
        Assert.Equal(@"Software\Kino\Capabilities", reg.GetString(@"Software\RegisteredApplications", "Kino"));

        Assert.Equal(24, OpenWithRegistration.Types.Count());
        foreach (var (ext, progId) in OpenWithRegistration.Types)
        {
            Assert.Equal(progId, reg.GetString(@"Software\Kino\Capabilities\FileAssociations", ext));
            Assert.Equal("", reg.GetString(@"Software\Classes\Applications\Kino.exe\SupportedTypes", ext));
            Assert.Equal(("", true), reg.Keys[$@"Software\Classes\{ext}\OpenWithProgids"][progId]); // REG_NONE, empty
        }
        Assert.Equal("Kino.Video", reg.GetString(@"Software\Kino\Capabilities\FileAssociations", ".mkv"));
        Assert.Equal("Kino.Audio", reg.GetString(@"Software\Kino\Capabilities\FileAssociations", ".mp3"));
    }

    [Fact]
    public void ItNeverMakesItselfTheDefault()
    {
        var reg = new FakeRegistry();
        OpenWithRegistration.Register(reg, Exe);
        // No UserChoice, no default value of an extension's own key, nothing under HKCR\.ext but OpenWithProgids.
        Assert.DoesNotContain(reg.Writes, k => k.Contains("UserChoice", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(reg.Writes, k => k.Contains("FileExts", StringComparison.OrdinalIgnoreCase));
        foreach (var key in reg.Writes.Where(k => k.StartsWith(@"Software\Classes\.", StringComparison.Ordinal)))
            Assert.EndsWith(@"\OpenWithProgids", key);
        Assert.All(reg.Writes, k => Assert.True(k.StartsWith(@"Software\Classes\", StringComparison.Ordinal)
            || k.StartsWith(@"Software\Kino\", StringComparison.Ordinal) || k == @"Software\RegisteredApplications", k));
    }

    [Fact]
    public void RemovingTakesOnlyKinosKeysAndValues()
    {
        var reg = new FakeRegistry();
        // Another player's association and the extension's own default stay.
        reg.SetString(@"Software\Classes\.mkv", null, "VLC.mkv");
        reg.SetNone(@"Software\Classes\.mkv\OpenWithProgids", "VLC.mkv");
        reg.SetString(@"Software\RegisteredApplications", "VLC", @"Software\Clients\Media\VLC\Capabilities");
        OpenWithRegistration.Register(reg, Exe);
        OpenWithRegistration.Unregister(reg);

        Assert.Equal("VLC.mkv", reg.GetString(@"Software\Classes\.mkv", null));
        Assert.True(reg.Keys[@"Software\Classes\.mkv\OpenWithProgids"].ContainsKey("VLC.mkv"));
        Assert.False(reg.Keys[@"Software\Classes\.mkv\OpenWithProgids"].ContainsKey("Kino.Video"));
        Assert.False(reg.Keys.ContainsKey(@"Software\Classes\.mp4\OpenWithProgids")); // empty: gone
        Assert.Equal(@"Software\Clients\Media\VLC\Capabilities", reg.GetString(@"Software\RegisteredApplications", "VLC"));
        Assert.Null(reg.GetString(@"Software\RegisteredApplications", "Kino"));
        Assert.DoesNotContain(reg.Keys.Keys, k => k.Contains("Kino", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(OpenWithState.NotRegistered, OpenWithRegistration.StateFor(reg, Exe, _ => true));
    }

    [Fact]
    public void StateFollowsWhereTheRegistrationPoints()
    {
        var reg = new FakeRegistry();
        Assert.Equal(OpenWithState.NotRegistered, OpenWithRegistration.StateFor(reg, Exe, _ => true));
        OpenWithRegistration.Register(reg, Exe);
        Assert.Equal(OpenWithState.ThisCopy, OpenWithRegistration.StateFor(reg, Exe.ToUpperInvariant(), _ => true));

        // The portable folder moved: the old path is gone; registering again points everything at the new one.
        const string moved = @"D:\Apps\Kino\Kino.exe";
        Assert.Equal(OpenWithState.Missing, OpenWithRegistration.StateFor(reg, moved, _ => false));
        Assert.Equal(OpenWithState.OtherCopy, OpenWithRegistration.StateFor(reg, moved, _ => true));
        OpenWithRegistration.Register(reg, moved);
        Assert.Equal(moved, OpenWithRegistration.RegisteredExe(reg));
        Assert.Equal($"\"{moved}\" \"%1\"", reg.GetString(@"Software\Classes\Kino.Audio\shell\open\command", null));
        Assert.Equal($"\"{moved}\",0", reg.GetString(@"Software\Kino\Capabilities", "ApplicationIcon"));
        Assert.Equal(OpenWithState.ThisCopy, OpenWithRegistration.StateFor(reg, moved, _ => true));
    }

    [Theory]
    [InlineData("\"C:\\Program Files\\Kino\\Kino.exe\" \"%1\"", "C:\\Program Files\\Kino\\Kino.exe")]
    [InlineData("C:\\Kino\\Kino.exe \"%1\"", "C:\\Kino\\Kino.exe")]
    [InlineData("  ", null)]
    public void TheProgramOfACommand(string command, string? exe) => Assert.Equal(exe, OpenWithRegistration.ExeOf(command));

    [Fact]
    public void TheAboutLineSaysWhatHappensAndWhichButton()
    {
        Assert.Equal("Register as a video player", OpenWithRegistration.Describe(OpenWithState.NotRegistered, null).Button);
        Assert.Equal("Remove registration", OpenWithRegistration.Describe(OpenWithState.ThisCopy, Exe).Button);
        Assert.Contains(@"D:\old\Kino.exe", OpenWithRegistration.Describe(OpenWithState.Missing, @"D:\old\Kino.exe").Text);
        Assert.Equal("Register as a video player", OpenWithRegistration.Describe(OpenWithState.OtherCopy, @"C:\x\Kino.exe").Button);
    }

    /// <summary>The installer writes the same extensions with the same ProgIDs (installer\Kino.iss).</summary>
    [Fact]
    public void TheInstallerListsTheSameTypes()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Kino.slnx"))) dir = dir.Parent;
        Assert.NotNull(dir);
        string iss = File.ReadAllText(Path.Combine(dir!.FullName, "installer", "Kino.iss"));
        static string[] Words(string iss, string name)
        {
            var m = System.Text.RegularExpressions.Regex.Match(iss, $"#define {name} \"([^\"]*)\"");
            Assert.True(m.Success, name);
            return m.Groups[1].Value.Split(' ').Select(e => "." + e).ToArray();
        }
        Assert.Equal(OpenWithRegistration.VideoExtensions, Words(iss, "VideoTypes"));
        Assert.Equal(OpenWithRegistration.AudioExtensions, Words(iss, "AudioTypes"));
        Assert.Contains("#expr ProgId = \"Kino.Video\"", iss);
        Assert.Contains("#expr ProgId = \"Kino.Audio\"", iss);
        Assert.Contains("ChangesAssociations=yes", iss);
        Assert.DoesNotContain(iss.Split('\n').Where(l => l.StartsWith("Root:", StringComparison.Ordinal)), l => l.Contains("UserChoice", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(@"Root: HKA; Subkey: ""Software\RegisteredApplications""; ValueType: string; ValueName: ""Kino""; ValueData: ""Software\Kino\Capabilities""", iss);
    }

    [Fact]
    public void EveryTypeKinoRegistersIsMediaForDropsAndFolders()
    {
        foreach (var (ext, _) in OpenWithRegistration.Types) Assert.Contains(ext, MediaMatch.MediaExtensions);
    }

    // ---- The command line and the hand-off ------------------------------------------------------------------

    [Theory]
    [InlineData(@"C:\Films\My Film (2024).mkv")]
    [InlineData(@"C:\Фильмы\Ταινία 映画 🎬.mkv")]
    [InlineData(@"\\server\share\films\a b.mp4")]
    public void APathFromExplorerIsTheMedia(string path)
    {
        var o = LaunchOptions.Parse([path]);
        Assert.Equal(path, o.Media);
        Assert.Equal(0, o.MediaIndex);
        Assert.Null(o.Invite);
    }

    [Fact]
    public void ALongPathIsKeptWhole()
    {
        string path = @"C:\" + string.Join(@"\", Enumerable.Repeat("a very long folder name for testing", 10)) + @"\film.mkv";
        Assert.True(path.Length > 260);
        Assert.Equal(path, LaunchOptions.Parse([path]).Media);
        Assert.Equal([path], LaunchOptions.ResolveMedia([path], @"C:\Windows"));
    }

    [Fact]
    public void FlagsAndTheirValuesArentMediaAndOnlyTheFirstOneCounts()
    {
        var o = LaunchOptions.Parse(["--profile", "p2", @"C:\a.mkv", @"C:\b.mkv", "--volume", "0"]);
        Assert.Equal(@"C:\a.mkv", o.Media);
        Assert.Equal(2, o.MediaIndex);
        Assert.Equal("p2", o.Profile);
        Assert.Equal(0, o.Volume);
    }

    [Fact]
    public void AnInviteIsntMediaAndALinkIs()
    {
        var invite = LaunchOptions.Parse(["kino://join/aurora/7K3QXM"]);
        Assert.NotNull(invite.Invite);
        Assert.Null(invite.Media);
        var link = LaunchOptions.Parse(["https://example.com/film.mp4"]);
        Assert.Equal("https://example.com/film.mp4", link.Media);
        Assert.True(LaunchOptions.IsLink(link.Media!));
        Assert.False(LaunchOptions.IsLink(@"C:\film.mkv"));
    }

    [Fact]
    public void AFileAddressBecomesItsPath()
    {
        var o = LaunchOptions.Parse(["file:///C:/Films/My%20Film%20%C3%A9.mkv"]);
        Assert.Equal(@"C:\Films\My Film é.mkv", o.Media);
    }

    [Fact]
    public void ARelativePathIsMadeAbsoluteBeforeItIsHandedOver()
    {
        string[] args = ["--profile", "x", @"films\a b.mkv"];
        var resolved = LaunchOptions.ResolveMedia(args, @"D:\Videos");
        Assert.Equal(["--profile", "x", @"D:\Videos\films\a b.mkv"], resolved);
        Assert.Equal(@"films\a b.mkv", args[2]); // the original is left alone

        foreach (string[] same in new string[][] { [@"C:\x.mkv"], ["https://e.com/a.mp4"], ["kino://join/aurora/7K3QXM"], ["--profile", "films.mkv"] }) // the last: a flag's value
            Assert.Same(same, LaunchOptions.ResolveMedia(same, @"D:\"));
    }

    [Fact]
    public void TheHandOffCarriesTheArgumentsUnchanged()
    {
        // SingleInstance sends the arguments as a JSON string array; spaces, quotes and other scripts survive it.
        string[] args = [@"C:\Фильмы\a ""b"" 映画.mkv", "--profile", "default"];
        var back = System.Text.Json.JsonSerializer.Deserialize<string[]>(System.Text.Json.JsonSerializer.Serialize(args));
        Assert.Equal(args, back);
        Assert.Equal(args[0], LaunchOptions.Parse(back!).Media);
    }

    // ---- Several files from one Explorer selection ---------------------------------------------------------

    [Fact]
    public void AloneTheFirstOfASelectionPlaysAndTheOthersAreIgnored()
    {
        var r = new OpenRequests();
        var t = new DateTimeOffset(2026, 12, 14, 20, 0, 0, TimeSpan.Zero);
        Assert.Equal(OpenAction.PlayAlone, r.Next(t, inScreen: false));
        Assert.Equal(OpenAction.Ignore, r.Next(t.AddMilliseconds(300), inScreen: false));
        Assert.Equal(OpenAction.Ignore, r.Next(t.AddMilliseconds(1900), inScreen: false)); // each one keeps the window open
        Assert.Equal(OpenAction.Ignore, r.Next(t.AddMilliseconds(3800), inScreen: false));
        Assert.Equal(3, r.Ignored);
        Assert.Equal(OpenAction.PlayAlone, r.Next(t.AddSeconds(10), inScreen: false)); // a new choice later replaces it
        Assert.Equal(0, r.Ignored);
    }

    [Fact]
    public void InAScreenTheFirstOpensAndTheOthersAreAdded()
    {
        var r = new OpenRequests();
        var t = DateTimeOffset.UnixEpoch;
        Assert.Equal(OpenAction.OpenInScreen, r.Next(t, inScreen: true));
        Assert.Equal(OpenAction.AddToScreen, r.Next(t.AddSeconds(1), inScreen: true));
        Assert.Equal(OpenAction.OpenInScreen, r.Next(t.AddSeconds(5), inScreen: true));
    }

    [Fact]
    public void TheIgnoredNoticeCountsThem()
    {
        Assert.StartsWith(OpenRequests.IgnoredPrefix, OpenRequests.IgnoredText(1, "a.mkv"));
        Assert.Contains("1 other file left out", OpenRequests.IgnoredText(1, "a.mkv"));
        Assert.Contains("3 other files left out", OpenRequests.IgnoredText(3, "a.mkv"));
    }

    [Theory]
    [InlineData(true, true, false, false, InScreenOpen.OpenNow)]
    [InlineData(true, false, true, true, InScreenOpen.Matched)]
    [InlineData(true, false, true, false, InScreenOpen.CantAdd)]
    [InlineData(false, true, false, false, InScreenOpen.CantAdd)]  // a link needs playlist.add_external
    [InlineData(false, false, true, false, InScreenOpen.OpenNow)]
    public void InScreenOpeningFollowsThePermissions(bool local, bool add, bool external, bool matches, InScreenOpen expected) =>
        Assert.Equal(expected, InScreenOpening.Decide(local, add, external, matches));

    [Fact]
    public void TheCantAddNoticeSaysWhy()
    {
        Assert.Equal("a.mkv can't play for everyone: you can't add files to this screen's playlist.", InScreenOpening.CantAddText("a.mkv", true));
        Assert.Contains("links", InScreenOpening.CantAddText("film.mp4", false));
        Assert.Equal("Play alone instead", InScreenOpening.PlayAloneInstead);
    }
}
