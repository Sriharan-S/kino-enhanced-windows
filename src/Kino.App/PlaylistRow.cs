using Kino.Core.Media;
using Kino.Core.Protocol;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI.Text;

namespace Kino;

/// <summary>
/// Display model for one playlist row (x:Bind source; owner relayout 2026-12-13): the number and name on one line, the
/// kind's icon, the length and your copy's state on the second (<see cref="PlaylistLine"/>), the current item marked, and
/// which of the row's quick actions apply.
/// </summary>
public sealed class PlaylistRow
{
    /// <param name="canPlay">May skip to it (playback.skip), and it isn't current.</param>
    /// <param name="canUp">May reorder, and it isn't first.</param>
    public PlaylistRow(Item item, int index, bool isCurrent, LocalFile? myFile, LocalPrefs.OwnLink? ownLink,
                       bool canPlay, bool canUp, bool canDown, bool canRemove)
    {
        Item = item;
        MyFile = myFile;
        OwnLink = ownLink;
        IsCurrent = isCurrent;
        Line = PlaylistLine.For(item, myFile, ownLink);
        Title = $"{index + 1}. {item.Name}";
        Weight = isCurrent ? FontWeights.SemiBold : FontWeights.Normal;
        KindGeometry = IconPath.Geometry(Icons.Get(Line.Kind switch { ItemKind.YouTube => "YouTube", ItemKind.Link => "Link", _ => "File" }));
        StateBrush = Line.Warn
            ? (Brush)Application.Current.Resources["SystemFillColorCautionBrush"]
            : (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
        RowBackground = isCurrent
            ? (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"]
            : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        PlayVisibility = canPlay ? Visibility.Visible : Visibility.Collapsed;
        UpVisibility = canUp ? Visibility.Visible : Visibility.Collapsed;
        DownVisibility = canDown ? Visibility.Visible : Visibility.Collapsed;
        RemoveVisibility = canRemove ? Visibility.Visible : Visibility.Collapsed;
        AccessibleName = $"{(isCurrent ? "Now playing: " : "")}{Title}. {Line.Spoken}";
    }

    public Item Item { get; }
    public LocalFile? MyFile { get; }
    public LocalPrefs.OwnLink? OwnLink { get; }
    public bool IsCurrent { get; }
    public PlaylistLine Line { get; }
    public bool Warn => Line.Warn;
    public string Title { get; }
    public FontWeight Weight { get; }
    public Geometry KindGeometry { get; }
    public Brush StateBrush { get; }
    public Brush RowBackground { get; }
    public double CurrentOpacity => IsCurrent ? 1 : 0;
    public Visibility LengthVisibility => Line.Length.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility PlayVisibility { get; }
    public Visibility UpVisibility { get; }
    public Visibility DownVisibility { get; }
    public Visibility RemoveVisibility { get; }
    public string AccessibleName { get; }

    public static string Format(double seconds) => PlaylistLine.Short(seconds);

    /// <summary>What a screen reader says for the list item.</summary>
    public override string ToString() => AccessibleName;
}
