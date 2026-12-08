namespace Kino.Core.Sync;

/// <summary>Sync engine constants (wiki docs §14 and §22). All tunable.</summary>
public sealed record SyncSettings
{
    public static readonly SyncSettings Default = new();

    /// <summary>
    /// YouTube items (spec §14.13): the IFrame API only offers coarse playback rates (0.25 steps), so there is no rate
    /// correction. Up to 0.5 s is fine; beyond 1.5 s a seek fixes it, and so does a drift over 0.5 s that lasts 6 s
    /// (<see cref="StuckSeek"/>). Its clock is coarser too, so the host re-anchors later.
    /// </summary>
    public static readonly SyncSettings YouTube = new()
    {
        EnterCorrection = 0.5,
        ExitCorrection = 0.5,
        HardSeek = 1.5,
        MaxDeviation = 0,
        PausedSeekTolerance = 0.25,
        InitialSeekLatency = 0.5,
        StuckSeek = TimeSpan.FromSeconds(6),
    };

    // Clock sync
    public int BurstSamples { get; init; } = 8;
    public TimeSpan BurstInterval { get; init; } = TimeSpan.FromMilliseconds(100);
    public int ResyncSamples { get; init; } = 3;
    public TimeSpan ResyncEvery { get; init; } = TimeSpan.FromMinutes(2);
    public const double OffsetReplaceThresholdMs = 100;
    public const double OffsetBlendOld = 0.8;

    // RTT jump (C-11.4): a re-sync round whose RTT is this much above the committed one is set aside for a full burst.
    // Judged on the re-sync's own samples, so it costs no extra messages (§20).
    public const double RttJumpFactor = 1.5;
    public const double RttJumpMinMs = 20;
    public static readonly TimeSpan RttJumpCooldown = TimeSpan.FromSeconds(10);

    // Drift measurement
    public TimeSpan Tick { get; init; } = TimeSpan.FromMilliseconds(250);
    public int DriftWindow { get; init; } = 5;
    public TimeSpan Settle { get; init; } = TimeSpan.FromSeconds(1);

    // Zones
    public double EnterCorrection { get; init; } = 0.25;
    public double ExitCorrection { get; init; } = 0.08;
    public double HardSeek { get; init; } = 3.0;
    public double PausedSeekTolerance { get; init; } = 0.05;
    public TimeSpan MinHardSeekInterval { get; init; } = TimeSpan.FromSeconds(5);
    public double InitialSeekLatency { get; init; } = 0.3;

    /// <summary>
    /// When speed can't change (<see cref="MaxDeviation"/> 0: YouTube), a drift of at least <see cref="EnterCorrection"/>
    /// held this long is closed with one seek (subject to <see cref="MinHardSeekInterval"/>). Zero = off: rate
    /// correction closes it.
    /// </summary>
    public TimeSpan StuckSeek { get; init; } = TimeSpan.Zero;

    // Rate controller
    public double MaxDeviation { get; init; } = 0.05;   // ±5 %
    public double SlewPerSecond { get; init; } = 0.005; // 0.5 % per second
    public double Gain { get; init; } = 0.10;           // per second
    public double MinRateStep { get; init; } = 0.0005;  // don't spam the player with tiny changes

    // Host
}
