using System.Reflection;

namespace Kino;

/// <summary>
/// Keys built into this copy of Kino (Kino.App.csproj, from the build's environment; the workflows take them from the
/// repository's secrets). Null in builds without them: the feature that needs one is hidden. Never logged.
/// </summary>
internal static class BuildKeys
{
    /// <summary>Kino's GIPHY API key for GIF search (secret GIPHY_API_KEY).</summary>
    public static string? Giphy { get; } = Read("KinoGiphyKey");

    private static string? Read(string name) =>
        typeof(BuildKeys).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == name)?.Value is { Length: > 0 } value ? value.Trim() : null;
}
