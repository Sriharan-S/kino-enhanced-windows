using System.ComponentModel;
using Kino.Core.Lobby;
using Microsoft.UI.Xaml;

namespace Kino;

/// <summary>
/// Display model for one lobby row (x:Bind source). 0.6.1 (owner request): the row isn't one big click target any
/// more; its Join button joins, and while it does it shows a small ring and "Joining…" (the other rows' buttons are
/// disabled meanwhile); a failure is said under the row and the button is back.
/// </summary>
public sealed partial class LobbyRow(LobbyEntry entry) : INotifyPropertyChanged
{
    public LobbyEntry Entry { get; } = entry;

    /// <summary>"theatre|code": a row's identity across lobby refreshes (the list is rebuilt every 15 s).</summary>
    public string Key => KeyOf(Entry);

    public static string KeyOf(LobbyEntry e) => $"{e.Theatre.Id}|{e.Screen.Code}";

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

    // ---- The Join button ----------------------------------------------------------------------------------

    private bool _joining, _othersJoining;
    private string _error = "";

    /// <summary>This row's join is in progress (ring and "Joining…").</summary>
    public bool Joining
    {
        get => _joining;
        set
        {
            if (_joining == value) return;
            _joining = value;
            Changed(nameof(JoinText), nameof(JoinRingVisibility), nameof(JoinRingActive), nameof(JoinEnabled), nameof(JoinName));
        }
    }

    /// <summary>Another row (or the code form, or Create) is joining: this button waits.</summary>
    public bool OthersJoining
    {
        get => _othersJoining;
        set
        {
            if (_othersJoining == value) return;
            _othersJoining = value;
            Changed(nameof(JoinEnabled));
        }
    }

    /// <summary>Why the last join from this row failed, under the row ("" when none).</summary>
    public string Error
    {
        get => _error;
        set
        {
            if (_error == value) return;
            _error = value;
            Changed(nameof(Error), nameof(ErrorVisibility));
        }
    }

    public string JoinText => _joining ? "Joining…" : Entry.IsFull ? "Full" : "Join";
    public string JoinName => _joining ? $"Joining {Name}" : Entry.IsFull ? $"{Name} is full" : $"Join {Name}";
    public Visibility JoinRingVisibility => _joining ? Visibility.Visible : Visibility.Collapsed;
    public bool JoinRingActive => _joining;
    public bool JoinEnabled => !_joining && !_othersJoining && !Entry.IsFull;
    public Visibility ErrorVisibility => _error.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Changed(params string[] names)
    {
        foreach (var n in names) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }
}
