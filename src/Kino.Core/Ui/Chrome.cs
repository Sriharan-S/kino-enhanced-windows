using System.Globalization;

namespace Kino.Core.Ui;

/// <summary>The window's title, which is also the taskbar's and Alt+Tab's (owner request 2026-12-12).</summary>
public static class WindowTitle
{
    /// <summary>
    /// "&lt;item&gt; – Kino" while something is loaded (a screen's current item, or the file playing alone); "Kino" with
    /// nothing. A second profile (--profile) is named after it, so two windows on one PC can be told apart.
    /// </summary>
    public static string For(string? item, string? profile = null)
    {
        string kino = profile is { Length: > 0 } p && p != "default" ? $"Kino — {p}" : "Kino";
        string? name = string.IsNullOrWhiteSpace(item) ? null : item.Trim();
        return name is null ? kino : $"{name} – {kino}";
    }
}

/// <summary>
/// The room pill at the top right in a screen (owner redesign 2026-12-12): "Screen name · Theatre name · 42 ms", no
/// live dot and no viewer count (the panel tab shows that).
/// </summary>
public static class RoomPill
{
    /// <summary>"42 ms", or "– ms" before the first round trip.</summary>
    public static string Ping(double rttMs) => double.IsFinite(rttMs) && rttMs >= 0
        ? string.Create(CultureInfo.InvariantCulture, $"{rttMs:0} ms")
        : "– ms";

    /// <summary>What screen readers hear for the pill: "Screen Movie night on Aurora, ping 42 ms", or reconnecting.</summary>
    public static string AccessibleName(string screen, string theatre, double rttMs, bool reconnecting)
    {
        string where = theatre.Length > 0 ? $"Screen {screen} on {theatre}" : $"Screen {screen}";
        return reconnecting ? $"{where}, reconnecting" : $"{where}, ping {Ping(rttMs)}";
    }

    /// <summary>
    /// The pill's tooltip: your part in the screen, and the code only for <c>screen.invite</c> holders (C-6.11).
    /// <paramref name="role"/> is "the host", "acting host", "a co-host" or "a viewer".
    /// </summary>
    public static string ToolTip(string role, string? code) =>
        code is { Length: > 0 } c ? $"Screen code {c} · you are {role} · ping is the round trip to the theatre"
            : $"You are {role} · ping is the round trip to the theatre";
}

/// <summary>What a click on the video does (owner request 2026-12-12, C-12.14).</summary>
public enum VideoClick
{
    /// <summary>Nothing: play and pause are the play button, Space, K and the media keys only.</summary>
    Nothing,

    /// <summary>In fullscreen with the bars hidden: the click only brings them back.</summary>
    ShowBars,
}

public static class VideoClicks
{
    /// <summary>
    /// A single click on the video (the native video window or the YouTube view) no longer plays or pauses; in fullscreen
    /// with the bars hidden it brings them back. A double click still toggles fullscreen, which is why a single click
    /// still waits out the double-click time before it counts.
    /// </summary>
    public static VideoClick Single(bool fullscreen, bool barsShown) =>
        fullscreen && !barsShown ? VideoClick.ShowBars : VideoClick.Nothing;
}
