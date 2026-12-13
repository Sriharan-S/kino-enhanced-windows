using System.Globalization;

namespace Kino.Core.Media;

/// <summary>What a volume change ends as: the volume to use, and whether to show the boost warning first.</summary>
public readonly record struct VolumeChange(double Volume, bool Warn);

/// <summary>
/// Volume and boost (owner request 2026-12-13, spec §16). 0–100% is the normal range; 100–200% is the boost zone, which
/// can distort the sound and, with headphones, harm hearing or speakers. Going above 100% needs the warning accepted once
/// per session (each time Kino starts; 0.5.0 and earlier asked once for ever, so people who had accepted it once never saw
/// it again). The slider shows the warning when dragged past 100%; the wheel and the arrow keys stop at 100% until it was
/// accepted. A volume saved above 100% starts at 100%.
/// </summary>
public static class VolumeRules
{
    public const double Normal = 100, Max = 200, Step = 5;

    /// <summary>Above 100%.</summary>
    public static bool IsBoost(double volume) => volume > Normal + 0.001;

    /// <summary>The slider (or anything setting a volume directly) asked for <paramref name="requested"/>.</summary>
    public static VolumeChange Slider(double requested, bool boostAccepted)
    {
        double v = Clamp(requested);
        return IsBoost(v) && !boostAccepted ? new VolumeChange(Normal, Warn: true) : new VolumeChange(v, false);
    }

    /// <summary>
    /// The mouse wheel or the ↑/↓ keys: <paramref name="steps"/> steps of 5% (positive is louder), snapped to the 5% grid,
    /// stopping at 100% unless boost was accepted this session (never a warning: it would pop up away from the pointer).
    /// </summary>
    public static double Nudge(double current, double steps, bool boostAccepted)
    {
        double target = Math.Round((Clamp(current) + steps * Step) / Step) * Step;
        double ceiling = boostAccepted || IsBoost(current) ? Max : Normal;
        if (steps > 0 && current >= ceiling) return Clamp(current); // already at the stop: stay
        return Math.Clamp(target, 0, ceiling);
    }

    /// <summary>The wheel's steps for a raw wheel delta (120 per notch; precision touchpads send less, which adds up).</summary>
    public static int WheelSteps(ref int accumulated, int delta)
    {
        accumulated += delta;
        int steps = accumulated / 120;
        accumulated -= steps * 120;
        return steps;
    }

    /// <summary>The volume to start with: the saved one, but never boosted (boost needs this session's warning).</summary>
    public static double AtStart(double saved) => double.IsFinite(saved) ? Math.Clamp(saved, 0, Normal) : Normal;

    /// <summary>The indicator over the video: "Volume 85%", "Volume 150% (boost)", or "Muted".</summary>
    public static string Indicator(double volume, bool muted) =>
        muted ? "Muted"
        : IsBoost(volume) ? string.Create(CultureInfo.InvariantCulture, $"Volume {Math.Round(volume):0}% (boost)")
        : string.Create(CultureInfo.InvariantCulture, $"Volume {Math.Round(Clamp(volume)):0}%");

    /// <summary>The volume button's icon: "VolumeMuted", "VolumeLow", "VolumeHigh" or "VolumeBoost".</summary>
    public static string Icon(double volume, bool muted) =>
        muted || volume <= 0 ? "VolumeMuted" : IsBoost(volume) ? "VolumeBoost" : volume < 50 ? "VolumeLow" : "VolumeHigh";

    private static double Clamp(double v) => double.IsFinite(v) ? Math.Clamp(v, 0, Max) : Normal;

    /// <summary>The warning's words (a flyout by the slider).</summary>
    public const string Warning =
        "Above 100% can distort the sound and, with headphones or earphones, harm your hearing or your speakers. Turn your system volume down first.";
}
