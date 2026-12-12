using Kino.Core.Lobby;
using Microsoft.UI.Xaml;

namespace Kino;

/// <summary>Display model for one lobby row (x:Bind source).</summary>
public sealed class LobbyRow(LobbyEntry entry)
{
    public LobbyEntry Entry { get; } = entry;

    public string Name => Entry.Screen.Name;

    /// <summary>"Hosted by Alice · Aurora · 42 ms", as the web lobby.</summary>
    public string Subtitle =>
        (Entry.Screen.Host is { Length: > 0 } host ? $"Hosted by {host} · " : "") +
        Entry.Theatre.Name +
        (Entry.PingMs is double p ? $" · {p:0} ms" : "");

    /// <summary>"Now playing: <title>" when the host shows it (public screens, C-4.8), else "".</summary>
    public string NowPlaying => Entry.Screen.NowPlaying is { Length: > 0 } title ? $"Now playing: {title}" : "";

    /// <summary>The whole title, for the tooltip of a line cut short.</summary>
    public string NowPlayingTitle => Entry.Screen.NowPlaying ?? "";

    public Visibility NowPlayingVisibility => NowPlaying.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public string Theatre => Entry.Theatre.Name;

    public string Viewers => Entry.IsFull ? "Full" : $"{Entry.Screen.Viewers}/{Entry.Screen.MaxViewers}";

    /// <summary>What a screen reader says for the row.</summary>
    public string AccessibleName =>
        $"{Name}{(Entry.IsPrivate ? ", private" : "")}, {Subtitle}, {(Entry.IsFull ? "full" : $"{Entry.Screen.Viewers} of {Entry.Screen.MaxViewers} viewers")}" +
        (NowPlaying.Length > 0 ? $", {NowPlaying}" : "");

    public override string ToString() => AccessibleName;

    public string Ping => Entry.PingMs is double p ? $"{p:0} ms" : "–";

    public Visibility LockVisibility => Entry.IsPrivate ? Visibility.Visible : Visibility.Collapsed;

    public double RowOpacity => Entry.IsFull ? 0.5 : 1.0;
}
