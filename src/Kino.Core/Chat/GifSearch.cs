using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Kino.Core.Protocol;

namespace Kino.Core.Chat;

/// <summary>One search result: a small preview to show in the picker, and the GIF to send.</summary>
public sealed record GifResult(string PreviewUrl, Gif Gif);

/// <summary>
/// GIF search via the GIPHY API, called directly by the client: GIF traffic never touches the theatre (spec §18, §20).
/// The key is Kino's own, built into the app from the repository secret GIPHY_API_KEY (Kino.App's BuildKeys); builds
/// without it have no GIF search.
/// </summary>
public sealed class GiphyClient(string apiKey, HttpClient? http = null)
{
    private static readonly Uri Base = new("https://api.giphy.com/v1/gifs/");
    private readonly HttpClient _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(8) };

    public Task<IReadOnlyList<GifResult>> TrendingAsync(int limit = 24, CancellationToken ct = default) =>
        QueryAsync($"trending?api_key={Uri.EscapeDataString(apiKey)}&limit={limit}&rating=pg-13", ct);

    public Task<IReadOnlyList<GifResult>> SearchAsync(string query, int limit = 24, CancellationToken ct = default) =>
        QueryAsync($"search?api_key={Uri.EscapeDataString(apiKey)}&q={Uri.EscapeDataString(query)}&limit={limit}&rating=pg-13&lang=en", ct);

    private async Task<IReadOnlyList<GifResult>> QueryAsync(string relative, CancellationToken ct)
    {
        var response = await _http.GetFromJsonAsync<Response>(new Uri(Base, relative), Json, ct);
        return Parse(response);
    }

    internal static IReadOnlyList<GifResult> Parse(Response? response) =>
        (response?.Data ?? [])
            .Select(d => (d, preview: d.Images?.FixedWidthSmall ?? d.Images?.FixedWidth, send: d.Images?.FixedHeight ?? d.Images?.Original))
            // Only links the theatre accepts (its host allow-list), with titles cut to its 100 characters, as on the web.
            .Where(x => x.preview?.Url is not null && x.send?.Url is not null && IsGifLink(x.send.Url))
            .Select(x => new GifResult(x.preview!.Url!, new Gif(x.send!.Url!, ParseInt(x.send.Width), ParseInt(x.send.Height), CleanTitle(x.d.Title))))
            .ToList();

    /// <summary>The theatre's limit for a GIF title (`theatre/src/protocol.ts`).</summary>
    public const int MaxTitleLength = 100;

    internal static string? CleanTitle(string? title)
    {
        string t = (title ?? "").Trim();
        if (t.Length == 0) return null;
        return t.Length > MaxTitleLength ? t[..MaxTitleLength].TrimEnd() : t;
    }

    private static int? ParseInt(string? s) => int.TryParse(s, out int v) && v > 0 ? v : null;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal sealed record Response(Datum[]? Data);
    internal sealed record Datum(string? Title, Images? Images);
    internal sealed record Images(
        [property: JsonPropertyName("fixed_height")] Rendition? FixedHeight,
        [property: JsonPropertyName("fixed_width")] Rendition? FixedWidth,
        [property: JsonPropertyName("fixed_width_small")] Rendition? FixedWidthSmall,
        Rendition? Original);
    internal sealed record Rendition(string? Url, string? Width, string? Height);

    /// <summary>Same allow-list as the theatre: https GIF links from GIPHY, Tenor or KLIPY media hosts.</summary>
    public static bool IsGifLink(string text) =>
        Uri.TryCreate(text.Trim(), UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps && u.IsDefaultPort &&
        string.IsNullOrEmpty(u.UserInfo) &&
        (System.Text.RegularExpressions.Regex.IsMatch(u.Host, @"^media[0-9]?\.giphy\.com$") || u.Host is "i.giphy.com" or "media.tenor.com" or "c.tenor.com" or "static.klipy.com");
}

/// <summary>Per-user app settings in %LOCALAPPDATA%\Kino\settings.json (not per profile).</summary>
public sealed class KinoSettings
{
    /// <summary>Look for a newer release on GitHub at startup and every few hours, and offer it in a pop-up.</summary>
    public bool CheckForUpdates { get; set; } = true;

    /// <summary>A release the user chose "Skip this version" for: no pop-up for it (the lobby notice still shows).</summary>
    public string? SkippedVersion { get; set; }

    /// <summary>The version that last ran, to say "Kino updated to X" once after an update.</summary>
    public string? LastVersion { get; set; }

    private static string FilePath => KinoPaths.For("settings.json");
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static KinoSettings Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return new();
            var settings = FromJson(File.ReadAllText(FilePath), out bool hadOldKey);
            // Before 0.3.0 each person pasted their own GIPHY key; Kino has its own now. Forget theirs.
            if (hadOldKey) try { settings.Save(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return settings;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return new();
        }
    }

    /// <summary>Settings from the file's text; <paramref name="hadOldKey"/> says it still holds a GIPHY key of the user's.</summary>
    internal static KinoSettings FromJson(string text, out bool hadOldKey)
    {
        var node = JsonNode.Parse(text) as JsonObject ?? [];
        hadOldKey = node.Remove("giphyApiKey");
        return node.Deserialize<KinoSettings>(Json) ?? new();
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
    }
}
