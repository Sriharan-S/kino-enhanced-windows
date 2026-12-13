using System.Text.Json;
using Kino.Core.Media;
using Kino.Core.Protocol;

namespace Kino.Core.Tests;

/// <summary>
/// The shared track-matching vectors (C-12.18): every file in the main repo's <c>protocol/track-vectors</c> against
/// <see cref="TrackMatch"/> (format: <c>protocol/track-vectors/README.md</c>). Found as the sync vectors are
/// (KINO_PROTOCOL_DIR, else a sibling checkout); required in CI.
/// </summary>
public class TrackVectorTests
{
    internal static string? VectorsDir() => ProtocolTests.ProtocolSubDir("track-vectors");

    public static TheoryData<string> Vectors()
    {
        var data = new TheoryData<string>();
        var dir = VectorsDir();
        if (dir is not null && Directory.Exists(dir))
            foreach (var f in Directory.GetFiles(dir, "*.json").OrderBy(f => f, StringComparer.Ordinal))
                data.Add(Path.GetFileNameWithoutExtension(f));
        if (data.Count == 0) data.Add("(missing)");
        return data;
    }

    [TrackVectorTheory]
    [MemberData(nameof(Vectors))]
    public void Matches_every_vector(string id)
    {
        var dir = VectorsDir();
        Assert.True(id != "(missing)", $"The shared track vectors weren't found ({dir ?? "no KINO_PROTOCOL_DIR and no sibling kino checkout"}).");
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir!, id + ".json")));
        var v = doc.RootElement;
        Assert.Equal("kino-track-vector", v.GetProperty("format").GetString());
        Assert.Equal(id, v.GetProperty("id").GetString());
        var tracks = v.TryGetProperty("tracks", out var ts) ? ts.EnumerateArray().Select(t => t.Deserialize<TrackRef>(ProtocolInfo.Json)!).ToList() : [];
        int n = 0;
        foreach (var c in v.GetProperty("cases").EnumerateArray())
        {
            n++;
            string where = $"{id} case {n}";
            switch (v.GetProperty("kind").GetString())
            {
                case "norm":
                    Assert.True(Equals(Str(c.GetProperty("expect")), TrackMatch.Norm(Str(c.GetProperty("tag")))), where);
                    break;
                case "label":
                    Assert.True(c.GetProperty("expect").GetString() == TrackMatch.Label(Option(c.GetProperty("track"))), where);
                    break;
                case "match":
                    var pick = TrackMatch.Match(Option(c.GetProperty("want")), tracks);
                    var e = c.GetProperty("expect");
                    string want = e.ValueKind == JsonValueKind.Null ? "none" : e.ValueKind == JsonValueKind.String ? e.GetString()! : $"track {e.GetInt32()}";
                    Assert.True(want == (pick?.ToString() ?? "none"), $"{where}: expected {want}, got {pick?.ToString() ?? "none"}");
                    break;
                case "allowed":
                    var allowed = c.GetProperty("allowed").EnumerateArray().Select(Option).ToArray();
                    var set = TrackMatch.Allowed(new TrackPart(null, allowed, 1, "Host"), tracks);
                    var ex = c.GetProperty("expect");
                    if (ex.ValueKind == JsonValueKind.Null) Assert.True(set is null, $"{where}: expected no lock here");
                    else
                    {
                        Assert.True(set is not null, $"{where}: expected a lock");
                        Assert.Equal(ex.GetProperty("indexes").EnumerateArray().Select(i => i.GetInt32()).ToArray(), set!.Indexes.ToArray());
                        Assert.Equal(ex.GetProperty("off").GetBoolean(), set.Off);
                    }
                    break;
                default:
                    Assert.Fail($"{id}: unknown kind");
                    break;
            }
        }
        Assert.True(n > 0, $"{id} has no cases");
    }

    private static string? Str(JsonElement e) => e.ValueKind == JsonValueKind.String ? e.GetString() : null;

    private static TrackOption Option(JsonElement e) => e.Deserialize<TrackOption>(ProtocolInfo.Json)!;
}

public sealed class TrackVectorTheoryAttribute : TheoryAttribute
{
    public TrackVectorTheoryAttribute()
    {
        bool required = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI"))
                        || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("KINO_PROTOCOL_DIR"));
        var dir = TrackVectorTests.VectorsDir();
        if (!required && (dir is null || !Directory.Exists(dir)))
            Skip = "The shared track vectors weren't found: check out kino next to this repo, or set KINO_PROTOCOL_DIR.";
    }
}
