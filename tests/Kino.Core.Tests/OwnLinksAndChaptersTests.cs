using System.Collections.Concurrent;
using Kino.Core.Media;

namespace Kino.Core.Tests;

public sealed class OwnLinksAndChaptersTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "kino-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (DirectoryNotFoundException) { }
    }

    // ---- Your own link for a link item -----------------------------------------------------------

    [Fact]
    public void An_own_link_is_kept_per_screen_and_item()
    {
        var prefs = new LocalPrefs();
        Assert.Null(prefs.OwnLinkOf("s1", "i1"));
        prefs.SetOwnLink("s1", "i1", new("https://mirror.test/film.mp4", "film.mp4"));
        Assert.Equal("https://mirror.test/film.mp4", prefs.OwnLinkOf("s1", "i1")!.Url);
        Assert.Null(prefs.OwnLinkOf("s1", "i2"));
        Assert.Null(prefs.OwnLinkOf("s2", "i1"));
        Assert.Null(prefs.OwnLinkOf(null, "i1"));

        prefs.SetOwnLink("s1", "i1", null); // "Use the shared link"
        Assert.Null(prefs.OwnLinkOf("s1", "i1"));
        Assert.Empty(prefs.OwnLinks); // nothing left for the screen: it goes
        Assert.Empty(prefs.OwnLinksUsed);
    }

    [Fact]
    public void Own_links_survive_saving_and_loading()
    {
        var prefs = new LocalPrefs();
        prefs.SetOwnLink("s1", "i1", new("https://mirror.test/a.mp4", "a.mp4"));
        string file = Path.Combine(_dir, "prefs.json");
        prefs.Save(file);
        Assert.Equal(new LocalPrefs.OwnLink("https://mirror.test/a.mp4", "a.mp4"), LocalPrefs.Load(file).OwnLinkOf("s1", "i1"));
    }

    [Fact]
    public void Own_links_for_removed_items_are_forgotten()
    {
        var prefs = new LocalPrefs();
        prefs.SetOwnLink("s1", "i1", new("https://a.test/1", "1"));
        prefs.SetOwnLink("s1", "i2", new("https://a.test/2", "2"));
        Assert.True(prefs.DropOwnLinksNotIn("s1", ["i2", "i3"]));
        Assert.Null(prefs.OwnLinkOf("s1", "i1"));
        Assert.NotNull(prefs.OwnLinkOf("s1", "i2"));
        Assert.False(prefs.DropOwnLinksNotIn("s1", ["i2"]));
        Assert.True(prefs.DropOwnLinksNotIn("s1", []));
        Assert.Empty(prefs.OwnLinks);
    }

    [Fact]
    public void Own_links_keep_the_most_recent_screens()
    {
        var prefs = new LocalPrefs();
        var t0 = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        for (int i = 0; i <= LocalPrefs.MaxOwnLinkScreens; i++)
            prefs.SetOwnLink($"s{i}", "i", new("https://a.test/x", "x"), t0.AddMinutes(i));
        Assert.Equal(LocalPrefs.MaxOwnLinkScreens, prefs.OwnLinks.Count);
        Assert.Null(prefs.OwnLinkOf("s0", "i")); // the oldest went
        Assert.NotNull(prefs.OwnLinkOf($"s{LocalPrefs.MaxOwnLinkScreens}", "i"));
    }

    // ---- Chapter list ----------------------------------------------------------------------------

    [Fact]
    public void Chapters_are_listed_in_order_with_names_and_times()
    {
        var rows = ChapterList.From([(600, "Middle"), (0, null), (double.NaN, "Broken"), (3725, "  End titles ")]);
        Assert.Equal(3, rows.Count);
        Assert.Equal(new ChapterRow(0, 0, "00:00:00", "Chapter 1"), rows[0]);
        Assert.Equal("Middle", rows[1].Title);
        Assert.Equal("01:02:05", rows[2].TimeText);
        Assert.Equal("End titles", rows[2].Title);
        Assert.Equal("Chapter 3, End titles, 01:02:05", rows[2].AccessibleName);
        Assert.Equal(-1, ChapterList.Current(ChapterList.From([(10, "a")]), 5));
        Assert.Equal(1, ChapterList.Current(rows, 601));
        Assert.Equal(0, ChapterList.Current(rows, 599.9));
    }

    [Fact]
    public void A_chapter_picture_is_taken_a_little_way_in()
    {
        var rows = ChapterList.From([(0, "a"), (2, "b"), (100, "c")]);
        Assert.Equal(1, ChapterList.ThumbTime(rows, 0, 200)); // halfway to a chapter 2 s later
        Assert.Equal(5, ChapterList.ThumbTime(rows, 1, 200));
        Assert.Equal(103, ChapterList.ThumbTime(rows, 2, 200));
        Assert.Equal(100.5, ChapterList.ThumbTime(rows, 2, 101)); // before the end
    }

    // ---- Chapter pictures (a fake hidden player) ---------------------------------------------------

    private sealed class FakeSource(Func<double, CancellationToken, Task>? delay = null) : IThumbnailSource
    {
        public readonly ConcurrentQueue<double> Captured = new();
        private readonly Func<double, CancellationToken, Task>? _delay = delay;
        public int Opened, Closed;

        public Task<IThumbnailSession?> OpenAsync(string source, CancellationToken ct)
        {
            Interlocked.Increment(ref Opened);
            return Task.FromResult<IThumbnailSession?>(new Session(this));
        }

        private sealed class Session(FakeSource owner) : IThumbnailSession
        {
            public async Task<bool> CaptureAsync(double seconds, string path, CancellationToken ct)
            {
                if (owner._delay is not null) await owner._delay(seconds, ct);
                owner.Captured.Enqueue(seconds);
                await File.WriteAllBytesAsync(path, new byte[100], ct);
                return true;
            }

            public void Dispose() => Interlocked.Increment(ref owner.Closed);
        }
    }

    [Fact]
    public async Task Pictures_are_taken_in_order_once_and_then_come_from_the_cache()
    {
        var source = new FakeSource();
        var thumbs = new ChapterThumbs(source, _dir);
        var ready = new ConcurrentDictionary<int, string>();
        await thumbs.RunAsync("film.mkv", "key", [3, 63, 123], (i, p) => ready[i] = p);
        Assert.Equal([3.0, 63, 123], source.Captured);
        Assert.Equal(3, ready.Count);
        Assert.All(ready.Values, p => Assert.True(File.Exists(p)));
        Assert.Equal(1, source.Closed); // the hidden player is closed when done

        ready.Clear();
        await thumbs.RunAsync("film.mkv", "key", [3, 63, 123], (i, p) => ready[i] = p);
        Assert.Equal(3, ready.Count); // all from the cache, at once
        Assert.Equal(1, source.Opened); // no second player
        Assert.DoesNotContain("film", ready[0]); // the cache names never show the file
    }

    [Fact]
    public async Task Another_item_cancels_the_pictures_in_progress()
    {
        var gate = new TaskCompletionSource();
        var source = new FakeSource(async (t, ct) => { if (t == 63) await gate.Task.WaitAsync(ct); });
        var thumbs = new ChapterThumbs(source, _dir);
        var first = new ConcurrentDictionary<int, string>();
        var job = thumbs.RunAsync("a.mkv", "a", [3, 63, 123], (i, p) => first[i] = p);
        for (int i = 0; i < 200 && first.IsEmpty; i++) await Task.Delay(10); // the first picture is in
        var second = new ConcurrentDictionary<int, string>();
        await thumbs.RunAsync("b.mkv", "b", [5], (i, p) => second[i] = p); // replaces the first job
        await job;
        Assert.Single(first); // only the picture taken before the change
        Assert.Single(second);
        Assert.Equal("b", thumbs.Key);
        Assert.Equal(2, source.Closed);
    }

    [Fact]
    public void The_cache_stays_under_its_size()
    {
        Directory.CreateDirectory(_dir);
        for (int i = 0; i < 10; i++)
        {
            string p = Path.Combine(_dir, $"f{i}.jpg");
            File.WriteAllBytes(p, new byte[1000]);
            File.SetLastWriteTimeUtc(p, DateTime.UtcNow.AddMinutes(i));
        }
        new ChapterThumbs(new FakeSource(), _dir, maxBytes: 4500).Prune();
        var left = Directory.GetFiles(_dir, "*.jpg").Select(Path.GetFileName).Order().ToList();
        Assert.Equal(["f6.jpg", "f7.jpg", "f8.jpg", "f9.jpg"], left); // the newest four
    }
}
