namespace Kino.Core;

/// <summary>
/// Command-line options. Mostly for development and automated sync tests:
///   Kino.exe [media | kino://join/theatre/CODE] [--profile p] [--theatre url | --directory url] [--name n] [--create "Screen"] [--join CODE]
///            [--autoplay] [--codefile path] [--synclog path] [--perturb seconds] [--perturb-after seconds]
///            [--window x,y,w,h] [--volume 0-200] [--seeks after=to,...] [--panel viewers|roles|screen|playlist|chat] [--sub file [--sub-share]] [--sub-pick shared]
/// By default the theatre list comes from the directory (servers.json). --theatre uses only that one theatre instead,
/// e.g. a local `wrangler dev` at http://127.0.0.1:8787.
/// <para>
/// Open with Kino (0.7.1, docs §13.9): Explorer starts <c>Kino.exe "&lt;path&gt;"</c> once per file. The first argument
/// that is neither a flag, a flag's value nor an invite is the media (a path, a <c>file:</c> address or a link); any
/// further ones are ignored. Before a launch hands its arguments to a running Kino, <see cref="ResolveMedia"/> makes a
/// relative path absolute against the launching folder, since the running copy has another one.
/// </para>
/// </summary>
public sealed record LaunchOptions
{
    public string? Media { get; init; }

    /// <summary>Where <see cref="Media"/> is in the arguments, or -1.</summary>
    public int MediaIndex { get; init; } = -1;
    public string Profile { get; init; } = "default";
    public string? Theatre { get; init; }
    public string? Directory { get; init; }
    public string Name { get; init; } = Environment.UserName;

    /// <summary>--name was given: it wins over the saved name (tests use it per window).</summary>
    public bool NameGiven { get; init; }
    public string? Create { get; init; }
    public string? Join { get; init; }
    public bool AutoPlay { get; init; }
    public string? CodeFile { get; init; }
    public string? SyncLog { get; init; }
    public double Perturb { get; init; }
    public double PerturbAfter { get; init; } = 20;
    public int[]? Window { get; init; }
    /// <summary>Overrides the saved volume (tests use 0).</summary>
    public double? Volume { get; init; }

    /// <summary>An invite link to join (kino://join/... or the web form), e.g. from clicking a link.</summary>
    public InviteLink? Invite { get; init; }

    /// <summary>Test hooks: load (and share) a subtitle file once the item is in; or pick the first shared one.</summary>
    public string? Sub { get; init; }
    public bool SubShare { get; init; }
    public string? SubPick { get; init; }

    /// <summary>Test hook: as host, add this YouTube link and play it.</summary>
    public string? YouTubeLink { get; init; }

    /// <summary>Opens a panel once in a screen: "viewers", "roles" or "screen" (for screenshots and tests).</summary>
    public string? Panel { get; init; }

    /// <summary>Host test hook: (seconds after autoplay, seek target) pairs, from "--seeks 20=226.8,28=99.1".</summary>
    public (double After, double To)[] Seeks { get; init; } = [];

    public static LaunchOptions Parse(string[] args)
    {
        var o = new LaunchOptions();
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{a} needs a value");
            o = a switch
            {
                "--profile" => o with { Profile = Next() },
                "--theatre" => o with { Theatre = Next() },
                "--directory" => o with { Directory = Next() },
                "--panel" => o with { Panel = Next() },
                "--sub" => o with { Sub = Next() },
                "--sub-share" => o with { SubShare = true },
                "--sub-pick" => o with { SubPick = Next() },
                "--youtube" => o with { YouTubeLink = Next() },
                "--name" => o with { Name = Next(), NameGiven = true },
                "--create" => o with { Create = Next() },
                "--join" => o with { Join = Next() },
                "--autoplay" => o with { AutoPlay = true },
                "--codefile" => o with { CodeFile = Next() },
                "--synclog" => o with { SyncLog = Next() },
                "--perturb" => o with { Perturb = double.Parse(Next(), System.Globalization.CultureInfo.InvariantCulture) },
                "--perturb-after" => o with { PerturbAfter = double.Parse(Next(), System.Globalization.CultureInfo.InvariantCulture) },
                "--volume" => o with { Volume = double.Parse(Next(), System.Globalization.CultureInfo.InvariantCulture) },
                "--window" => o with { Window = Next().Split(',').Select(int.Parse).ToArray() },
                "--seeks" => o with
                {
                    Seeks = Next().Split(',').Select(p => p.Split('=')).Select(p => (
                        double.Parse(p[0], System.Globalization.CultureInfo.InvariantCulture),
                        double.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture))).ToArray(),
                },
                _ when InviteLink.TryParse(a) is { } link => o with { Invite = link },
                _ when !a.StartsWith("--", StringComparison.Ordinal) && o.Media is null && a.Trim().Length > 0
                    => o with { Media = MediaArgument(a), MediaIndex = i },
                _ => o,
            };
        }
        return o;
    }

    /// <summary>
    /// A media argument as Kino opens it: a <c>file:</c> address becomes its local path (some programs pass those), a
    /// link stays as given, and a path is kept as typed (<see cref="ResolveMedia"/> makes it absolute).
    /// </summary>
    public static string MediaArgument(string arg)
    {
        string a = arg.Trim();
        if (a.StartsWith("file:", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(a, UriKind.Absolute, out var uri) && uri.IsFile)
            return uri.LocalPath;
        return a;
    }

    /// <summary>A link (it has a scheme such as https://), not a path on this PC.</summary>
    public static bool IsLink(string media) => media.Contains("://", StringComparison.Ordinal);

    /// <summary>
    /// The arguments with the media path made absolute against <paramref name="workingFolder"/> (the folder the launch
    /// started in), so a running Kino that gets them opens the same file. Links, absolute paths and every other argument
    /// stay as they were.
    /// </summary>
    public static string[] ResolveMedia(string[] args, string workingFolder)
    {
        var o = Parse(args);
        if (o.Media is not { } media || o.MediaIndex < 0 || IsLink(media)) return args;
        string full;
        try { full = Path.GetFullPath(media, workingFolder); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return args; }
        if (full == args[o.MediaIndex]) return args;
        string[] copy = [.. args];
        copy[o.MediaIndex] = full;
        return copy;
    }
}
