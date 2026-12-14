namespace Kino.Core.Shell;

/// <summary>
/// The current user's registry, as Open with needs it (paths under HKEY_CURRENT_USER). The app writes the real one
/// (no administrator rights needed); tests use a dictionary, so nothing touches a real registry.
/// </summary>
public interface IUserRegistry
{
    /// <summary>A string value, or null when the key or value is missing (<paramref name="name"/> null: the default value).</summary>
    string? GetString(string key, string? name);

    /// <summary>Writes a string value, creating the key.</summary>
    void SetString(string key, string? name, string value);

    /// <summary>Writes an empty value of type REG_NONE (what <c>OpenWithProgids</c> holds), creating the key.</summary>
    void SetNone(string key, string name);

    /// <summary>Deletes a value if it is there.</summary>
    void DeleteValue(string key, string name);

    /// <summary>Deletes a key and everything under it, if it is there.</summary>
    void DeleteTree(string key);

    /// <summary>Deletes a key only if it has no values and no subkeys.</summary>
    void DeleteIfEmpty(string key);
}

/// <summary>What a copy of Kino finds in the registry about Open with.</summary>
public enum OpenWithState
{
    /// <summary>Kino isn't registered.</summary>
    NotRegistered,

    /// <summary>Registered, and Open with starts this copy.</summary>
    ThisCopy,

    /// <summary>Registered for another copy of Kino that still exists (e.g. the installed one).</summary>
    OtherCopy,

    /// <summary>Registered for a Kino.exe that isn't there any more (a portable folder that moved, or was deleted).</summary>
    Missing,
}

/// <summary>
/// Open with Kino on Windows (0.7.1, docs §13.9, C-13.23): Kino as a video and audio player for the current user, in
/// Explorer's Open with and in Settings → Default apps, without making itself the default. Windows asks the user for
/// that; Kino never writes <c>UserChoice</c>. The installer writes the same keys (installer\Kino.iss); the portable copy
/// writes them from the home page's About, pointing at wherever it is now.
/// <list type="bullet">
/// <item><c>Software\Classes\Kino.Video</c> and <c>Kino.Audio</c>: a ProgID per type family, with the icon and the
/// <c>open</c> verb <c>"…\Kino.exe" "%1"</c>.</item>
/// <item><c>Software\Classes\Applications\Kino.exe</c>: the name in Open with, the verb and <c>SupportedTypes</c>.</item>
/// <item><c>Software\Kino\Capabilities</c> (name, description, icon, <c>FileAssociations</c>) and its entry in
/// <c>Software\RegisteredApplications</c>: the Default apps page.</item>
/// <item><c>Software\Classes\.mkv\OpenWithProgids</c> (each extension): the ProgID, as an empty REG_NONE value.</item>
/// </list>
/// Explorer starts one Kino per selected file; see <see cref="Media.OpenRequests"/> for what a running Kino does with them.
/// </summary>
public static class OpenWithRegistration
{
    public const string VideoProgId = "Kino.Video";
    public const string AudioProgId = "Kino.Audio";
    public const string ApplicationName = "Kino";
    public const string ApplicationDescription = "Plays video and audio files, alone or watching together in sync in a screen.";
    public const string CapabilitiesKey = @"Software\Kino\Capabilities";
    public const string RegisteredApplicationsKey = @"Software\RegisteredApplications";
    public const string ApplicationKey = @"Software\Classes\Applications\Kino.exe";

    /// <summary>The video types Kino offers to open (libmpv plays them all).</summary>
    public static readonly IReadOnlyList<string> VideoExtensions =
        [".mkv", ".mp4", ".m4v", ".mov", ".avi", ".webm", ".ts", ".m2ts", ".mts", ".wmv", ".flv", ".mpg", ".mpeg", ".ogv", ".3gp"];

    /// <summary>The audio types Kino offers to open.</summary>
    public static readonly IReadOnlyList<string> AudioExtensions =
        [".mp3", ".flac", ".m4a", ".aac", ".ogg", ".opus", ".wav", ".wma", ".mka"];

    /// <summary>Every extension with its ProgID.</summary>
    public static IEnumerable<(string Extension, string ProgId)> Types =>
        VideoExtensions.Select(e => (e, VideoProgId)).Concat(AudioExtensions.Select(e => (e, AudioProgId)));

    /// <summary>The <c>open</c> command for a Kino.exe: <c>"…\Kino.exe" "%1"</c> (quoted: paths with spaces).</summary>
    public static string Command(string exe) => $"\"{exe}\" \"%1\"";

    /// <summary>The icon: the exe's own.</summary>
    public static string Icon(string exe) => $"\"{exe}\",0";

    private static string ProgIdKey(string progId) => @"Software\Classes\" + progId;
    private static string ExtensionKey(string extension) => @"Software\Classes\" + extension + @"\OpenWithProgids";

    /// <summary>
    /// Registers <paramref name="exe"/> (the full path of Kino.exe). Writing again over an earlier registration (another
    /// copy, or this one before its folder moved) points everything at this one. Then the caller tells Explorer
    /// (SHChangeNotify, SHCNE_ASSOCCHANGED).
    /// </summary>
    public static void Register(IUserRegistry reg, string exe)
    {
        string command = Command(exe), icon = Icon(exe);
        foreach (var (progId, name) in new[] { (VideoProgId, "Video file (Kino)"), (AudioProgId, "Audio file (Kino)") })
        {
            string key = ProgIdKey(progId);
            reg.SetString(key, null, name);
            reg.SetString(key + @"\DefaultIcon", null, icon);
            reg.SetString(key + @"\shell", null, "open");
            reg.SetString(key + @"\shell\open\command", null, command);
        }

        reg.SetString(ApplicationKey, "FriendlyAppName", ApplicationName);
        reg.SetString(ApplicationKey + @"\DefaultIcon", null, icon);
        reg.SetString(ApplicationKey + @"\shell\open\command", null, command);

        reg.SetString(CapabilitiesKey, "ApplicationName", ApplicationName);
        reg.SetString(CapabilitiesKey, "ApplicationDescription", ApplicationDescription);
        reg.SetString(CapabilitiesKey, "ApplicationIcon", icon);
        foreach (var (ext, progId) in Types)
        {
            reg.SetString(ApplicationKey + @"\SupportedTypes", ext, "");
            reg.SetString(CapabilitiesKey + @"\FileAssociations", ext, progId);
            reg.SetNone(ExtensionKey(ext), progId);
        }
        reg.SetString(RegisteredApplicationsKey, ApplicationName, CapabilitiesKey);
    }

    /// <summary>
    /// Removes everything <see cref="Register"/> wrote, and nothing else: the extensions' own keys stay (only Kino's value
    /// goes, and the <c>OpenWithProgids</c> key if that leaves it empty), and so does whatever default the user chose
    /// (Windows notices the ProgID is gone).
    /// </summary>
    public static void Unregister(IUserRegistry reg)
    {
        foreach (var (ext, progId) in Types)
        {
            reg.DeleteValue(ExtensionKey(ext), progId);
            reg.DeleteIfEmpty(ExtensionKey(ext));
        }
        reg.DeleteValue(RegisteredApplicationsKey, ApplicationName);
        reg.DeleteTree(CapabilitiesKey);
        reg.DeleteIfEmpty(@"Software\Kino");
        reg.DeleteTree(ApplicationKey);
        reg.DeleteTree(ProgIdKey(VideoProgId));
        reg.DeleteTree(ProgIdKey(AudioProgId));
    }

    /// <summary>The Kino.exe the current registration starts, or null when there is none.</summary>
    public static string? RegisteredExe(IUserRegistry reg) =>
        reg.GetString(ProgIdKey(VideoProgId) + @"\shell\open\command", null) is { } command ? ExeOf(command) : null;

    /// <summary>The program in a command such as <c>"C:\…\Kino.exe" "%1"</c> (quoted or not).</summary>
    public static string? ExeOf(string command)
    {
        string c = command.Trim();
        if (c.Length == 0) return null;
        if (c[0] == '"')
        {
            int end = c.IndexOf('"', 1);
            return end > 1 ? c[1..end] : null;
        }
        int exe = c.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exe > 0 ? c[..(exe + 4)] : c.Split(' ')[0];
    }

    /// <summary>
    /// Whether Open with starts <paramref name="exe"/>, another copy, or a Kino.exe that is gone
    /// (<paramref name="exists"/> checks a path; the app passes <see cref="File.Exists(string)"/>).
    /// </summary>
    public static OpenWithState StateFor(IUserRegistry reg, string exe, Func<string, bool> exists)
    {
        if (RegisteredExe(reg) is not { } registered) return OpenWithState.NotRegistered;
        if (string.Equals(Path.GetFullPath(registered), Path.GetFullPath(exe), StringComparison.OrdinalIgnoreCase)) return OpenWithState.ThisCopy;
        return exists(registered) ? OpenWithState.OtherCopy : OpenWithState.Missing;
    }

    /// <summary>
    /// The About card's line for a portable copy: what Open with does now, and the button that changes it
    /// (<c>null</c>: none). Registering this copy again after its folder moved updates the path.
    /// </summary>
    public static (string Text, string? Button) Describe(OpenWithState state, string? registeredExe) => state switch
    {
        OpenWithState.ThisCopy => ("Kino is in Open with and in Settings → Default apps for video and audio files. " +
                                   "Windows asks before Kino becomes the default for anything.", "Remove registration"),
        OpenWithState.OtherCopy => ($"Open with starts another Kino ({registeredExe}). Register this copy to use it instead.",
                                    "Register as a video player"),
        OpenWithState.Missing => ($"Open with still points at a Kino that isn't there any more ({registeredExe}). " +
                                  "Register this copy to fix it.", "Register as a video player"),
        _ => ("Add Kino to Explorer's Open with and to Settings → Default apps for video and audio files. " +
              "Nothing becomes the default unless you choose it.", "Register as a video player"),
    };
}
