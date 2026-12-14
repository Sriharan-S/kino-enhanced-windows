using System.ComponentModel;
using Kino.Core;
using Kino.Core.Media;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.UI.Text;

namespace Kino;

/// <summary>One row of the Chapters drop-up (x:Bind source): the chapter and, once taken, its picture.</summary>
public sealed partial class ChapterItem(ChapterRow row, bool current, double thumbHeight) : INotifyPropertyChanged
{
    public ChapterRow Row { get; } = row;
    public FontWeight Weight { get; } = current ? FontWeights.SemiBold : FontWeights.Normal;

    /// <summary>The picture's height at <see cref="ChapterList.ThumbWidth"/> wide: its own shape, the video's until it's there (0.6.1).</summary>
    public double ThumbHeight
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ThumbHeight)));
        }
    } = thumbHeight;

    public ImageSource? Thumb
    {
        get;
        set
        {
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumb)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>What a screen reader says for the list item.</summary>
    public override string ToString() => Row.AccessibleName;
}

/// <summary>
/// The Chapters drop-up (owner request 2026-12-13): a button by the volume, only for an item with chapters, opening a
/// list of each chapter's picture, time and name; a click seeks there as the seek bar does (in a screen, for everyone,
/// with playback.seek). The pictures come from a second, hidden libmpv (<see cref="Kino.Player.MpvThumbnails"/>) through
/// <see cref="ChapterThumbs"/>: for a file on this PC they start a few seconds after it loads, for a link only when the
/// drop-up first opens (placeholders until then); they're cached on disk, and a new item cancels them. Neither the UI
/// thread nor the main player ever waits for them.
/// </summary>
public sealed partial class MainWindow
{
    private const int FileThumbDelayMs = 5000;

    private IReadOnlyList<ChapterRow> _chapterRows = [];
    private List<ChapterItem>? _chapterItems;
    private readonly Dictionary<int, string> _thumbPaths = [];
    private readonly Dictionary<int, double> _thumbAspects = []; // each picture's own shape (width / height), from its JPEG header
    private ChapterThumbs? _thumbs;
    private string? _thumbsFor; // the source whose pictures are being taken (or were)
    private int _chapterGeneration;

    private ChapterThumbs Thumbs => _thumbs ??= new ChapterThumbs(new Kino.Player.MpvThumbnails(), KinoPaths.For("cache", "chapters"));

    /// <summary>A file loaded (or YouTube took over): its chapters, and the pictures of a file on this PC a little later.</summary>
    private void OnChaptersLoaded()
    {
        int generation = ++_chapterGeneration;
        _thumbs?.Cancel();
        _thumbsFor = null;
        _thumbPaths.Clear();
        _thumbAspects.Clear();
        _chapterItems = null;
        _buttonChapter = -2;
        UpdateChaptersButton();
        _chapterRows = _ytActive ? [] : ChapterList.From(_chapters);
        ChaptersButton.Visibility = _chapterRows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ChaptersFlyout.Hide();
        if (_chapterRows.Count == 0 || _loadedPath is not { } path || path.Contains("://", StringComparison.Ordinal)) return;
        var timer = _ui.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(FileThumbDelayMs);
        timer.IsRepeating = false;
        timer.Tick += (_, _) =>
        {
            if (generation == _chapterGeneration && !_closing) StartThumbs();
        };
        timer.Start();
    }

    private void StartThumbs()
    {
        if (_loadedPath is not { } source || _chapterRows.Count == 0 || _thumbsFor == source || _closing) return;
        if (NativeYouTube) return; // its chapters have no pictures: the address is a YouTube page, not the stream (0.7.0)
        _thumbsFor = source;
        int generation = _chapterGeneration;
        var times = Enumerable.Range(0, _chapterRows.Count).Select(i => ChapterList.ThumbTime(_chapterRows, i, _duration)).ToList();
        Diag.Add("chapters", $"pictures for {times.Count} chapters ({(source.Contains("://", StringComparison.Ordinal) ? "link" : "file")})");
        _ = Thumbs.RunAsync(source, LocalPrefs.KeyFor(source), times, (i, path) =>
        {
            var size = JpegSize.Read(path); // the picture's shape, read here (a background thread), not on the UI thread
            _ui.TryEnqueue(() =>
            {
                if (generation != _chapterGeneration) return; // another item since
                _thumbPaths[i] = path;
                if (size is { } s) _thumbAspects[i] = (double)s.Width / s.Height;
                if (_chapterItems is { } items && i < items.Count)
                {
                    items[i].Thumb = Picture(path);
                    items[i].ThumbHeight = RowThumbHeight(i);
                }
            });
        });
    }

    private static BitmapImage Picture(string path) => new(new Uri(path)) { DecodePixelWidth = (int)ChapterList.ThumbWidth };

    /// <summary>A row's picture height: its picture's shape once known, else the video's (16:9 before either).</summary>
    private double RowThumbHeight(int index) =>
        ChapterList.ThumbHeight(ChapterList.ThumbWidth, _thumbAspects.TryGetValue(index, out var a) ? a : _player.VideoAspect);

    private void OnChaptersOpening(object sender, object e)
    {
        double top = ChaptersButton.TransformToVisual(Root).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
        ChaptersList.MaxHeight = Math.Clamp(top - 96, 160, 460);
        int current = ChapterList.Current(_chapterRows, _position);
        foreach (var (i, p) in _thumbPaths.Where(t => !_thumbAspects.ContainsKey(t.Key)).ToList())
            if (JpegSize.Read(p) is { } size) _thumbAspects[i] = (double)size.Width / size.Height; // cached pictures from an earlier run
        _chapterItems = _chapterRows.Select(r => new ChapterItem(r, r.Index == current, RowThumbHeight(r.Index))
        {
            Thumb = _thumbPaths.TryGetValue(r.Index, out var p) ? Picture(p) : null,
        }).ToList();
        ChaptersList.ItemsSource = _chapterItems;
        bool canSeek = _session is not { } s || s.Can(Kino.Core.Protocol.Permissions.PlaybackSeek);
        ChaptersList.IsItemClickEnabled = canSeek;
        ChaptersTitle.Text = canSeek ? $"Chapters ({_chapterRows.Count})" : $"Chapters ({_chapterRows.Count}) · you can't seek in this screen";
        if (current >= 0)
        {
            ChaptersList.SelectedIndex = current;
            ChaptersList.ScrollIntoView(_chapterItems[current]);
        }
        StartThumbs(); // a link's pictures start only now
    }

    private void OnChaptersClosed(object sender, object e) => ChaptersList.ItemsSource = null; // the pictures' memory goes with the list

    private void OnChapterClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not ChapterItem item) return;
        ChaptersFlyout.Hide();
        SeekTo(item.Row.Time); // as the seek bar: here alone, for everyone in a screen (playback.seek)
    }

    /// <summary>The chapter playing: the button's label, and the selected row while the drop-up is open.</summary>
    private void UpdateCurrentChapter()
    {
        UpdateChaptersButton();
        if (!ChaptersFlyout.IsOpen || _chapterItems is null) return;
        int current = ChapterList.Current(_chapterRows, _position);
        if (ChaptersList.SelectedIndex != current) ChaptersList.SelectedIndex = current;
    }

    private int _buttonChapter = -2;

    /// <summary>The Chapters button says which chapter is playing (0.6.1): "Chapters" before the first, cut at 200 px.</summary>
    private void UpdateChaptersButton()
    {
        int current = _chapterRows.Count == 0 ? -1 : ChapterList.Current(_chapterRows, _position);
        if (current == _buttonChapter) return;
        _buttonChapter = current;
        string text = ChapterList.ButtonText(_chapterRows, current);
        ChaptersButtonText.Text = text;
        string name = current >= 0 ? $"Chapters, now: {text}" : "Chapters";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ChaptersButton, name);
        ToolTipService.SetToolTip(ChaptersButton, current >= 0 ? $"Chapter {current + 1}: {text}" : "Chapters");
    }

    /// <summary>Leaving the item or closing Kino: the hidden player stops.</summary>
    private void StopChapterPictures()
    {
        _chapterGeneration++;
        _thumbs?.Cancel();
        _thumbsFor = null;
    }
}
