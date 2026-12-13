namespace Kino.Core.Media;

/// <summary>What has keyboard focus, as far as player shortcuts are concerned.</summary>
public enum ShortcutFocus
{
    /// <summary>Nothing in particular (the player, a panel, a label): every shortcut applies.</summary>
    Other,

    /// <summary>Text entry or a drop-down: it takes every key, so no shortcut applies.</summary>
    Text,

    /// <summary>A button, switch or tab: Space and Enter press it instead.</summary>
    Button,

    /// <summary>A list, menu, radio group or a slider other than the seek bar: it keeps the arrow keys, Home, Space and Enter.</summary>
    OwnsArrows,
}

public enum ShortcutAction
{
    /// <summary>The key is a shortcut but does nothing now (a held toggle repeating): swallow it.</summary>
    None,
    TogglePlay,
    Seek,
    VolumeUp,
    VolumeDown,
    ToggleMute,
    ToggleFullscreen,
    ExitFullscreen,
    Next,
    Previous,
    Restart,
}

/// <summary>A resolved shortcut; <see cref="Seconds"/> is the relative seek for <see cref="ShortcutAction.Seek"/>.</summary>
public readonly record struct Shortcut(ShortcutAction Action, double Seconds = 0);

/// <summary>
/// Player keyboard shortcuts (spec §15.4, roadmap C-12.7): Space or K play/pause, ←/→ 5 s, J/L 10 s, ↑/↓ volume, M mute,
/// F or F11 fullscreen, Esc leave fullscreen, N/P next and previous, Home restart. They work whatever has focus except text
/// entry; held toggles don't repeat (seeks and volume do).
/// </summary>
public static class Shortcuts
{
    /// <summary>Volume step for ↑/↓, in percent.</summary>
    public const double VolumeStep = 5;

    /// <param name="key">The key's name as Windows names it ("Space", "K", "Left", "Escape", "F11", …).</param>
    /// <param name="focus">What has focus.</param>
    /// <param name="repeat">The key is held down (auto-repeat).</param>
    /// <param name="fullscreen">The window is fullscreen (Esc only means something then).</param>
    /// <returns>The shortcut, or null when the key isn't one here and should go to the focused control.</returns>
    public static Shortcut? Resolve(string key, ShortcutFocus focus, bool repeat, bool fullscreen)
    {
        if (focus == ShortcutFocus.Text) return null;
        if (focus == ShortcutFocus.Button && key is "Space" or "Enter") return null;
        if (focus == ShortcutFocus.OwnsArrows && key is "Left" or "Right" or "Up" or "Down" or "Home" or "Space" or "Enter") return null;

        Shortcut Toggle(ShortcutAction a) => new(repeat ? ShortcutAction.None : a);
        return key switch
        {
            "Space" or "K" => Toggle(ShortcutAction.TogglePlay),
            "Left" => new(ShortcutAction.Seek, -5),
            "Right" => new(ShortcutAction.Seek, 5),
            "J" => new(ShortcutAction.Seek, -10),
            "L" => new(ShortcutAction.Seek, 10),
            "Up" => new(ShortcutAction.VolumeUp),
            "Down" => new(ShortcutAction.VolumeDown),
            "M" => Toggle(ShortcutAction.ToggleMute),
            "F" or "F11" => Toggle(ShortcutAction.ToggleFullscreen),
            "Escape" when fullscreen => Toggle(ShortcutAction.ExitFullscreen),
            "N" => Toggle(ShortcutAction.Next),
            "P" => Toggle(ShortcutAction.Previous),
            "Home" => Toggle(ShortcutAction.Restart),
            _ => null,
        };
    }
}

/// <summary>Player time labels.</summary>
public static class TimeText
{
    /// <summary>Seconds as hh:mm:ss (whole seconds, rounded down); negative or unknown is 00:00:00.</summary>
    public static string Format(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0) seconds = 0;
        long s = (long)Math.Floor(seconds);
        return $"{s / 3600:00}:{s / 60 % 60:00}:{s % 60:00}";
    }

    /// <summary>
    /// The time left, "−01:23:45" (a real minus sign), counted down from the length; the elapsed format's rounding the
    /// other way, so it reaches −00:00:00 at the end. Unknown length: the elapsed time instead.
    /// </summary>
    public static string Remaining(double position, double duration)
    {
        if (!(duration > 0) || !double.IsFinite(duration)) return Format(position);
        double left = Math.Max(0, duration - (double.IsFinite(position) ? Math.Max(0, position) : 0));
        return "\u2212" + Format(Math.Ceiling(left - 0.0005));
    }

    /// <summary>The label left of the seek bar: elapsed, or (clicked, owner request 2026-12-13) remaining.</summary>
    public static string Left(double position, double duration, bool remaining) =>
        remaining ? Remaining(position, duration) : Format(position);

    /// <summary>What a screen reader calls that label, and its tooltip.</summary>
    public static string LeftName(bool remaining) => remaining ? "Time remaining" : "Time elapsed";
}

/** Seek bar geometry (C-12.4): the thumb's centre runs from half its width to the bar's width minus half of it. */
public static class SeekBar
{
    /** WinUI's horizontal slider thumb width. */
    public const double ThumbWidth = 18;

    /// <summary>The time under a pointer at <paramref name="x"/> from the bar's left edge, clamped; null if the length is unknown.</summary>
    public static double? TimeAt(double x, double width, double duration, double thumb = ThumbWidth)
    {
        if (!(duration > 0) || !(width > thumb)) return null;
        return Math.Clamp((x - thumb / 2) / (width - thumb), 0, 1) * duration;
    }

    /// <summary>Where the thumb's centre is for a time: the inverse of <see cref="TimeAt"/>.</summary>
    public static double XAt(double seconds, double width, double duration, double thumb = ThumbWidth) =>
        thumb / 2 + (duration > 0 ? Math.Clamp(seconds / duration, 0, 1) : 0) * (width - thumb);
}
