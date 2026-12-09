using System.Text.Json;
using Kino.Core.Protocol;
using Kino.Core.Sync;

namespace Kino.Core.Tests;

/// <summary>
/// The shared sync test vectors (C-11.22): every file in the main repo's <c>protocol/sync-vectors</c>, replayed against
/// this engine, every step's outputs compared (format and rules: <c>protocol/sync-vectors/README.md</c>). Found as the
/// contract tests' examples are (KINO_PROTOCOL_DIR, else a sibling checkout); required in CI.
/// </summary>
public class SyncVectorTests
{
    private static readonly string[] Kinds = ["engine", "clock", "status", "anchor"];

    internal static string? VectorsDir() => ProtocolTests.ProtocolSubDir("sync-vectors");

    public static TheoryData<string> Vectors()
    {
        var data = new TheoryData<string>();
        var dir = VectorsDir();
        if (dir is null || !Directory.Exists(dir))
        {
            data.Add("(missing)"); // fails in Replays_every_vector with where it was looked for
            return data;
        }
        foreach (var kind in Kinds)
        {
            var d = Path.Combine(dir, kind);
            if (!Directory.Exists(d)) continue;
            foreach (var f in Directory.GetFiles(d, "*.json").OrderBy(f => f, StringComparer.Ordinal))
                data.Add($"{kind}/{Path.GetFileNameWithoutExtension(f)}");
        }
        if (data.Count == 0) data.Add("(missing)");
        return data;
    }

    [SyncVectorTheory]
    [MemberData(nameof(Vectors))]
    public void Replays_every_vector(string id)
    {
        var dir = VectorsDir();
        Assert.True(id != "(missing)",
            $"The shared sync vectors weren't found ({dir ?? "no KINO_PROTOCOL_DIR and no sibling kino checkout"}).");
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir!, id + ".json")));
        var v = doc.RootElement;
        Assert.Equal(id, v.GetProperty("id").GetString());
        double tol = v.GetProperty("tolerance").GetDouble();
        Assert.True(tol > 0);

        var steps = v.GetProperty("steps").EnumerateArray().ToArray();
        var outputs = v.GetProperty("kind").GetString() switch
        {
            "engine" => RunEngine(v, steps),
            "clock" => RunClock(steps),
            "status" => RunStatus(steps),
            "anchor" => RunAnchor(steps),
            var k => throw new InvalidOperationException($"unknown kind {k}"),
        };
        for (int i = 0; i < steps.Length; i++)
        {
            var s = steps[i];
            string what = s.TryGetProperty("do", out var op) ? op.GetString()! : "update"; // status steps have no "do"
            if (what is "startLead" or "play" or "pause" or "seek" or "load") continue; // the theatre's
            bool has = s.TryGetProperty("expect", out var expect);
            string? d = has ? Differs(outputs[i], expect, tol, "") : outputs[i] is null ? null : "unexpected output";
            string at = s.TryGetProperty("t", out var t) ? $" at t={t.GetDouble()}" : "";
            Assert.True(d is null, $"{id} step {i} ({what}{at}): {d}");
        }
    }

    // ---- Comparison: numbers within the tolerance, NaN as null, everything else exactly ---------------------------------

    private static string? Differs(object? actual, JsonElement expected, double tol, string path)
    {
        switch (expected.ValueKind)
        {
            case JsonValueKind.Number:
                return actual is double a && Math.Abs(a - expected.GetDouble()) <= tol
                    ? null : $"{path}: expected {expected.GetRawText()}, got {Show(actual)}";
            case JsonValueKind.Null:
                return actual is null || actual is double.NaN ? null : $"{path}: expected null, got {Show(actual)}";
            case JsonValueKind.True or JsonValueKind.False:
                return actual is bool b && b == expected.GetBoolean() ? null : $"{path}: expected {expected.GetRawText()}, got {Show(actual)}";
            case JsonValueKind.String:
                return actual is string str && str == expected.GetString() ? null : $"{path}: expected {expected.GetRawText()}, got {Show(actual)}";
            case JsonValueKind.Array:
                {
                    var items = expected.EnumerateArray().ToArray();
                    if (actual is not List<object?> list || list.Count != items.Length)
                        return $"{path}: expected {expected.GetRawText()}, got {Show(actual)}";
                    for (int i = 0; i < items.Length; i++)
                        if (Differs(list[i], items[i], tol, $"{path}[{i}]") is { } d) return $"{d} (in {Show(actual)})";
                    return null;
                }
            case JsonValueKind.Object:
                {
                    if (actual is not Dictionary<string, object?> map) return $"{path}: expected an object, got {Show(actual)}";
                    var keys = expected.EnumerateObject().Select(p => p.Name).ToHashSet();
                    foreach (var k in map.Keys) if (!keys.Contains(k)) return $"{path}.{k}: unexpected ({Show(map[k])})";
                    foreach (var p in expected.EnumerateObject())
                    {
                        if (!map.TryGetValue(p.Name, out var value)) return $"{path}.{p.Name}: missing";
                        if (Differs(value, p.Value, tol, $"{path}.{p.Name}") is { } d) return d;
                    }
                    return null;
                }
            default:
                return $"{path}: can't compare {expected.ValueKind}";
        }
    }

    private static string Show(object? o) => o switch
    {
        null => "null",
        double d => d.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
        bool b => b ? "true" : "false",
        string s => $"\"{s}\"",
        List<object?> l => "[" + string.Join(",", l.Select(Show)) + "]",
        Dictionary<string, object?> m => "{" + string.Join(",", m.Select(kv => $"{kv.Key}:{Show(kv.Value)}")) + "}",
        _ => o.ToString() ?? "?",
    };

    // ---- Engine --------------------------------------------------------------------------------------------------------

    private sealed class FakePlayer(JsonElement p) : IPlayback
    {
        public double? Position { get; set; } = Num(p.GetProperty("position"));
        public double? MediaDuration { get; set; } = Num(p.GetProperty("duration"));
        public bool IsPaused { get; set; } = p.GetProperty("paused").GetBoolean();
        public bool IsBuffering { get; set; } = p.GetProperty("buffering").GetBoolean();
        public List<object?> Commands { get; set; } = [];

        public void Apply(JsonElement p)
        {
            if (p.TryGetProperty("position", out var v)) Position = Num(v);
            if (p.TryGetProperty("duration", out v)) MediaDuration = Num(v);
            if (p.TryGetProperty("paused", out v)) IsPaused = v.GetBoolean();
            if (p.TryGetProperty("buffering", out v)) IsBuffering = v.GetBoolean();
        }

        public void SetPaused(bool paused)
        {
            Commands.Add(Cmd("setPaused", paused));
            IsPaused = paused;
        }

        public void Seek(double seconds)
        {
            Commands.Add(Cmd("seek", seconds));
            Position = seconds;
        }

        public void SetSpeed(double speed) => Commands.Add(Cmd("setSpeed", speed));
    }

    private static Dictionary<string, object?> Cmd(string name, object value) => new() { [name] = value };

    /// <summary>A number, null, or the string "NaN".</summary>
    private static double? Num(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Null => null,
        JsonValueKind.String when e.GetString() == "NaN" => double.NaN,
        _ => e.GetDouble(),
    };

    private static SyncSettings SettingsFor(string name, JsonElement? overrides)
    {
        var s = name switch
        {
            "default" => SyncSettings.Default,
            "youtube" => SyncSettings.YouTube,
            _ => throw new InvalidOperationException($"unknown settings {name}"),
        };
        if (overrides is not { } o) return s; // the shared instance: switching to it again is a no-op, as in the app
        foreach (var p in o.EnumerateObject())
        {
            double x = p.Value.GetDouble();
            s = p.Name switch
            {
                "enterCorrection" => s with { EnterCorrection = x },
                "exitCorrection" => s with { ExitCorrection = x },
                "hardSeek" => s with { HardSeek = x },
                "pausedSeekTolerance" => s with { PausedSeekTolerance = x },
                "initialSeekLatency" => s with { InitialSeekLatency = x },
                "maxDeviation" => s with { MaxDeviation = x },
                "slewPerSecond" => s with { SlewPerSecond = x },
                "gain" => s with { Gain = x },
                "minRateStep" => s with { MinRateStep = x },
                "driftWindow" => s with { DriftWindow = (int)x },
                "tickMs" => s with { Tick = TimeSpan.FromMilliseconds(x) },
                "settleMs" => s with { Settle = TimeSpan.FromMilliseconds(x) },
                "minHardSeekIntervalMs" => s with { MinHardSeekInterval = TimeSpan.FromMilliseconds(x) },
                "stuckSeekMs" => s with { StuckSeek = TimeSpan.FromMilliseconds(x) },
                _ => throw new InvalidOperationException($"unknown setting {p.Name}"),
            };
        }
        return s;
    }

    private static void ApplySet(SyncEngine engine, JsonElement set)
    {
        foreach (var p in set.EnumerateObject())
        {
            switch (p.Name)
            {
                case "settings":
                    engine.Settings = SettingsFor(p.Value.GetString()!, set.TryGetProperty("overrides", out var o) ? o : null);
                    break;
                case "overrides": break;
                case "enabled": engine.Enabled = p.Value.GetBoolean(); break;
                case "requireLoadedItem": engine.RequireLoadedItem = p.Value.GetBoolean(); break;
                case "loadedItemId": engine.LoadedItemId = p.Value.ValueKind == JsonValueKind.Null ? null : p.Value.GetString(); break;
                case "personalOffsetMs": engine.PersonalOffsetMs = p.Value.GetDouble(); break;
                default: throw new InvalidOperationException($"unknown engine field {p.Name}");
            }
        }
    }

    private static Anchor AnchorFrom(JsonElement a) => new(
        a.GetProperty("itemId").ValueKind == JsonValueKind.Null ? null : a.GetProperty("itemId").GetString(),
        a.GetProperty("state").GetString()!,
        a.GetProperty("position").GetDouble(),
        a.GetProperty("rate").GetDouble(),
        a.GetProperty("at").GetDouble(),
        a.GetProperty("seq").GetInt64());

    /// <summary>The web's zone names: the enum name with its first letter lower-cased.</summary>
    private static string ZoneName(SyncZone z) => char.ToLowerInvariant(z.ToString()[0]) + z.ToString()[1..];

    private static SyncZone ZoneFrom(string name) => Enum.Parse<SyncZone>(char.ToUpperInvariant(name[0]) + name[1..]);

    private static object?[] RunEngine(JsonElement v, JsonElement[] steps)
    {
        var player = new FakePlayer(v.GetProperty("player"));
        double t = 0, theatre = 0;
        var pending = new List<Action>();
        var engine = new SyncEngine(player, () => theatre, () => t,
            SettingsFor(v.GetProperty("settings").GetString()!, v.TryGetProperty("overrides", out var o) ? o : null),
            (delay, action) =>
            {
                player.Commands.Add(Cmd("schedule", delay));
                pending.Add(action);
            });
        ApplySet(engine, v.GetProperty("engine"));

        return steps.Select(s =>
        {
            t = s.GetProperty("t").GetDouble();
            theatre = s.GetProperty("theatre").GetDouble();
            if (s.TryGetProperty("player", out var p)) player.Apply(p);
            player.Commands = [];
            string what = s.GetProperty("do").GetString()!;
            switch (what)
            {
                case "anchor": engine.ApplyAnchor(AnchorFrom(s.GetProperty("anchor"))); break;
                case "tick": engine.Tick(s.GetProperty("dt").GetDouble()); break;
                case "set": ApplySet(engine, s.GetProperty("set")); break;
                case "fire":
                    var actions = pending.ToArray();
                    pending.Clear();
                    foreach (var a in actions) a();
                    break;
                default: throw new InvalidOperationException($"unknown step {what}");
            }
            var st = engine.Status;
            var result = new Dictionary<string, object?> { ["commands"] = player.Commands };
            if (what != "fire")
            {
                result["zone"] = ZoneName(st.Zone);
                result["drift"] = st.Drift;
                result["rate"] = st.Rate;
                result["seekLatency"] = st.SeekLatency;
            }
            return (object?)result;
        }).ToArray();
    }

    // ---- Clock, status, anchor -----------------------------------------------------------------------------------------

    private static object?[] RunClock(JsonElement[] steps)
    {
        var clock = new ClockSync(() => 0);
        double D(JsonElement s, string k) => s.GetProperty(k).GetDouble();
        return steps.Select(s => s.GetProperty("do").GetString() switch
        {
            "sample" => Run(() => clock.AddSample(D(s, "t0"), D(s, "ts"), D(s, "t1"))),
            "commit" => Commit(clock),
            "pending" => new Dictionary<string, object?> { ["pendingRttMs"] = clock.PendingRttMs },
            "discard" => Run(clock.DiscardSamples),
            "rttJumped" => ClockSync.RttJumped(D(s, "round"),
                s.GetProperty("committed").ValueKind == JsonValueKind.Null ? double.NaN : D(s, "committed")),
            var k => throw new InvalidOperationException($"unknown clock step {k}"),
        }).ToArray();

        static object? Run(Action a)
        {
            a();
            return null;
        }

        static object? Commit(ClockSync c)
        {
            bool ok = c.Commit();
            return new Dictionary<string, object?> { ["ok"] = ok, ["offset"] = c.Offset, ["rttMs"] = c.RttMs, ["isSynced"] = c.IsSynced };
        }
    }

    private static object?[] RunStatus(JsonElement[] steps)
    {
        var r = new StatusReporter();
        return steps.Select(s =>
        {
            var zone = ZoneFrom(s.GetProperty("zone").GetString()!);
            bool mismatch = s.GetProperty("mismatch").GetBoolean();
            double now = s.GetProperty("now").GetDouble();
            return (object?)(s.TryGetProperty("drift", out var d)
                ? r.Update(zone, mismatch, now, d.GetDouble())
                : r.Update(zone, mismatch, now));
        }).ToArray();
    }

    /// <summary>Clients run expectedAt; the other anchor steps are the theatre's (protocol/sync-vectors/theatre.mjs).</summary>
    private static object?[] RunAnchor(JsonElement[] steps) => steps
        .Select(s => s.GetProperty("do").GetString() == "expectedAt"
            ? (object?)AnchorFrom(s.GetProperty("anchor")).ExpectedAt(s.GetProperty("now").GetDouble())
            : null)
        .ToArray();
}

/// <summary>
/// Needs the main repo's sync vectors. Skipped (not passed) on a PC without them; in CI or with KINO_PROTOCOL_DIR set it
/// always runs, so a missing folder fails (as <see cref="ContractFactAttribute"/>).
/// </summary>
public sealed class SyncVectorTheoryAttribute : TheoryAttribute
{
    public SyncVectorTheoryAttribute()
    {
        bool required = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI"))
                        || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("KINO_PROTOCOL_DIR"));
        var dir = SyncVectorTests.VectorsDir();
        if (!required && (dir is null || !Directory.Exists(dir)))
            Skip = "The shared sync vectors weren't found: check out kino next to this repo, or set KINO_PROTOCOL_DIR.";
    }
}
