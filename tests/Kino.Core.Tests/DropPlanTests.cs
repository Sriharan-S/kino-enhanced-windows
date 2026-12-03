using Kino.Core.Media;

namespace Kino.Core.Tests;

public class DropPlanTests
{
    [Fact]
    public void Nothing_to_drop_without_media()
    {
        var plan = DropPlan.For(0, null, inScreen: true, needsCopyOf: null, canAdd: true);
        Assert.Equal(DropAction.None, plan.Action);
    }

    [Fact]
    public void Outside_a_screen_the_first_file_plays_here()
    {
        var plan = DropPlan.For(3, "a.mkv", inScreen: false, needsCopyOf: null, canAdd: false);
        Assert.Equal(DropAction.PlayHere, plan.Action);
        Assert.Equal("Play a.mkv here", plan.Caption);
    }

    [Fact]
    public void One_file_becomes_your_copy_when_the_current_item_needs_one()
    {
        var plan = DropPlan.For(1, "mine.mkv", inScreen: true, needsCopyOf: "Movie.mkv", canAdd: true);
        Assert.Equal(DropAction.UseAsCopy, plan.Action);
        Assert.Equal("Use as your copy of Movie.mkv", plan.Caption);
    }

    [Fact]
    public void Several_files_are_added_even_when_the_current_item_needs_a_copy()
    {
        var plan = DropPlan.For(2, "a.mkv", inScreen: true, needsCopyOf: "Movie.mkv", canAdd: true);
        Assert.Equal(DropAction.Add, plan.Action);
        Assert.Equal("Add 2 files to the playlist", plan.Caption);
    }

    [Fact]
    public void Without_permission_to_add_files_are_matched()
    {
        Assert.Equal(DropAction.Match, DropPlan.For(1, "a.mkv", inScreen: true, needsCopyOf: null, canAdd: false).Action);
        Assert.Equal("Match 4 files with the playlist", DropPlan.For(4, "a.mkv", true, null, false).Caption);
    }

    [Fact]
    public void Media_paths_keep_media_expand_folders_and_sort_naturally()
    {
        string dir = Directory.CreateTempSubdirectory("kino-drop-").FullName;
        try
        {
            string folder = Directory.CreateDirectory(Path.Combine(dir, "Season")).FullName;
            foreach (string n in new[] { "Ep 10.mkv", "Ep 2.mkv", "notes.txt" }) File.WriteAllText(Path.Combine(folder, n), "");
            Directory.CreateDirectory(Path.Combine(folder, "Extras")); // not walked into
            string loose = Path.Combine(dir, "Ep 1.MP4");
            File.WriteAllText(loose, "");
            string text = Path.Combine(dir, "readme.txt");
            File.WriteAllText(text, "");

            var paths = DropPlan.MediaPaths([folder, loose, text, loose]);
            Assert.Equal(["Ep 1.MP4", "Ep 2.mkv", "Ep 10.mkv"], paths.Select(Path.GetFileName));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
