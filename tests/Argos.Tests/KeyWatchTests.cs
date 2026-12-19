using System.Windows.Forms;
using Argos.App;

namespace Argos.Tests;

/// <summary>
/// The key watch: Argos's keys seen pressed even in games that keep other apps' hotkeys from running, each press once.
/// </summary>
public static class KeyWatchTests
{
    static Hotkey Hk(string s)
    {
        HotkeyParser.TryParse(s, out var h);
        return h;
    }

    static Func<Keys, bool> Held(params Keys[] keys) => k => keys.Contains(k);

    [Test]
    public static void A_key_counts_once_when_pressed_and_again_after_it_is_let_go()
    {
        var watch = new KeyWatch();
        (int, Hotkey)[] keys = [(1, Hk("F8"))];
        Assert.Equal(0, watch.Step(keys, Held()).Count, "nothing pressed");
        Assert.Equal("1", string.Join(",", watch.Step(keys, Held(Keys.F8))), "F8 down: the save");
        Assert.Equal(0, watch.Step(keys, Held(Keys.F8)).Count, "held: not again");
        Assert.Equal(0, watch.Step(keys, Held()).Count, "let go");
        Assert.Equal("1", string.Join(",", watch.Step(keys, Held(Keys.F8))), "pressed again: once more");
    }

    [Test]
    public static void The_modifiers_must_match_as_windows_hotkeys_do()
    {
        var watch = new KeyWatch();
        (int, Hotkey)[] keys = [(1, Hk("F8")), (2, Hk("Alt+F10"))];
        Assert.Equal(0, watch.Step(keys, Held(Keys.ShiftKey, Keys.F8)).Count, "Shift+F8 is not F8");
        watch.Step(keys, Held());
        Assert.Equal(0, watch.Step(keys, Held(Keys.F10)).Count, "F10 alone is not Alt+F10");
        watch.Step(keys, Held());
        Assert.Equal("2", string.Join(",", watch.Step(keys, Held(Keys.Menu, Keys.F10))), "Alt+F10");
        Assert.Equal(0, watch.Step(keys, Held(Keys.F10)).Count, "letting go of Alt first is no new press");
    }

    [Test]
    public static void A_press_seen_by_windows_and_by_the_watch_runs_once()
    {
        Assert.True(HotkeyParser.TryParse("Ctrl+Alt+Shift+F19", out var h), "should parse");
        using var keys = new HotkeyManager();
        Assert.True(keys.Register("save", h), "registered");
        int saves = 0;
        keys.Pressed += id => saves += id == "save" ? 1 : 0;
        int atom = keys.AtomOf("save");
        Assert.True(keys.Fire(atom, "Windows", 10_000), "Windows's hotkey runs the save");
        Assert.True(!keys.Fire(atom, "key watch", 10_030), "the watch's sight of the same press is ignored");
        Assert.True(keys.Fire(atom, "key watch", 11_000), "a later press runs again");
        Assert.Equal(2, saves, "two saves for two presses");
        keys.UnregisterAll();
        Assert.True(!keys.Fire(atom, "key watch", 12_000), "a key let go runs nothing");
    }
}
