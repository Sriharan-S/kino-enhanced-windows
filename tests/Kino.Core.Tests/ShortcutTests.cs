using Kino.Core.Media;

namespace Kino.Core.Tests;

public class ShortcutTests
{
    private static Shortcut? Key(string key, ShortcutFocus focus = ShortcutFocus.Other, bool repeat = false, bool fullscreen = false) =>
        Shortcuts.Resolve(key, focus, repeat, fullscreen);

    [Theory]
    [InlineData("Space", ShortcutAction.TogglePlay, 0)]
    [InlineData("K", ShortcutAction.TogglePlay, 0)]
    [InlineData("Left", ShortcutAction.Seek, -5)]
    [InlineData("Right", ShortcutAction.Seek, 5)]
    [InlineData("J", ShortcutAction.Seek, -10)]
    [InlineData("L", ShortcutAction.Seek, 10)]
    [InlineData("Up", ShortcutAction.VolumeUp, 0)]
    [InlineData("Down", ShortcutAction.VolumeDown, 0)]
    [InlineData("M", ShortcutAction.ToggleMute, 0)]
    [InlineData("F", ShortcutAction.ToggleFullscreen, 0)]
    [InlineData("F11", ShortcutAction.ToggleFullscreen, 0)]
    [InlineData("N", ShortcutAction.Next, 0)]
    [InlineData("P", ShortcutAction.Previous, 0)]
    [InlineData("Home", ShortcutAction.Restart, 0)]
    public void Every_shortcut_in_the_spec_resolves(string key, ShortcutAction action, double seconds) =>
        Assert.Equal(new Shortcut(action, seconds), Key(key));

    [Fact]
    public void Escape_only_leaves_fullscreen()
    {
        Assert.Null(Key("Escape"));
        Assert.Equal(ShortcutAction.ExitFullscreen, Key("Escape", fullscreen: true)?.Action);
    }

    [Fact]
    public void Other_keys_go_to_the_focused_control()
    {
        Assert.Null(Key("A"));
        Assert.Null(Key("Enter"));
        Assert.Null(Key("Tab"));
    }

    [Theory]
    [InlineData("Space")]
    [InlineData("Left")]
    [InlineData("M")]
    [InlineData("F")]
    public void Nothing_fires_while_typing(string key) => Assert.Null(Key(key, ShortcutFocus.Text));

    [Fact]
    public void A_focused_button_presses_itself_with_space_but_the_rest_still_work()
    {
        Assert.Null(Key("Space", ShortcutFocus.Button));
        Assert.Null(Key("Enter", ShortcutFocus.Button));
        Assert.Equal(ShortcutAction.TogglePlay, Key("K", ShortcutFocus.Button)?.Action);
        Assert.Equal(ShortcutAction.Seek, Key("Left", ShortcutFocus.Button)?.Action); // arrows don't move between buttons
    }

    [Fact]
    public void Lists_and_other_sliders_keep_their_keys_but_not_the_letters()
    {
        foreach (var key in new[] { "Left", "Right", "Up", "Down", "Home", "Space", "Enter" }) Assert.Null(Key(key, ShortcutFocus.OwnsArrows));
        Assert.Equal(ShortcutAction.TogglePlay, Key("K", ShortcutFocus.OwnsArrows)?.Action);
        Assert.Equal(ShortcutAction.Seek, Key("J", ShortcutFocus.OwnsArrows)?.Action);
    }

    [Theory]
    [InlineData("Space")]
    [InlineData("K")]
    [InlineData("M")]
    [InlineData("F")]
    [InlineData("N")]
    [InlineData("P")]
    [InlineData("Home")]
    public void Held_toggles_are_swallowed_not_repeated(string key) =>
        Assert.Equal(new Shortcut(ShortcutAction.None), Key(key, repeat: true));

    [Fact]
    public void Held_seeks_and_volume_repeat()
    {
        Assert.Equal(new Shortcut(ShortcutAction.Seek, 5), Key("Right", repeat: true));
        Assert.Equal(ShortcutAction.VolumeUp, Key("Up", repeat: true)?.Action);
    }

    [Theory]
    [InlineData(0, "00:00:00")]
    [InlineData(5.9, "00:00:05")]
    [InlineData(61, "00:01:01")]
    [InlineData(3600, "01:00:00")]
    [InlineData(36_000 + 59 * 60 + 59.5, "10:59:59")]
    [InlineData(-3, "00:00:00")]
    [InlineData(double.NaN, "00:00:00")]
    public void Time_labels_are_hh_mm_ss(double seconds, string text) => Assert.Equal(text, TimeText.Format(seconds));

    [Fact]
    public void Seek_bar_maps_the_pointer_to_a_time_with_the_thumb_inset()
    {
        Assert.Equal(0, SeekBar.TimeAt(9, 218, 100));
        Assert.Equal(100, SeekBar.TimeAt(209, 218, 100));
        Assert.Equal(50, SeekBar.TimeAt(109, 218, 100));
        Assert.Equal(0, SeekBar.TimeAt(-30, 218, 100)); // clamped
        Assert.Equal(100, SeekBar.TimeAt(900, 218, 100));
        Assert.Null(SeekBar.TimeAt(109, 218, 0)); // unknown length
        Assert.Equal(109, SeekBar.XAt(50, 218, 100));
        Assert.Equal(37.5, SeekBar.TimeAt(SeekBar.XAt(37.5, 218, 100), 218, 100)!.Value, 6);
    }
}
