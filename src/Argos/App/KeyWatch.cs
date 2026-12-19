using System.Windows.Forms;

namespace Argos.App;

/// <summary>
/// Which of Argos's keys were just pressed, from the keyboard's state. Many games read the keyboard raw and tell
/// Windows not to run other apps' hotkeys while they are in front (RIDEV_NOHOTKEYS), so RegisterHotKey stays silent
/// there; looking at the keys themselves (as OBS does) still sees the press.
/// </summary>
public sealed class KeyWatch
{
    readonly HashSet<Keys> _down = [];

    /// <summary>
    /// The ids of the <paramref name="watched"/> combos pressed since the last call: their key newly down, with exactly
    /// their modifiers held (as RegisterHotKey matches them). Holding a key counts once.
    /// </summary>
    public List<int> Step(IReadOnlyList<(int Id, Hotkey Hotkey)> watched, Func<Keys, bool> isDown)
    {
        var pressed = new List<int>();
        bool ctrl = isDown(Keys.ControlKey), alt = isDown(Keys.Menu), shift = isDown(Keys.ShiftKey);
        bool win = isDown(Keys.LWin) || isDown(Keys.RWin);
        var nowDown = new HashSet<Keys>();
        foreach (var (id, hotkey) in watched)
        {
            if (!isDown(hotkey.Key))
                continue;
            nowDown.Add(hotkey.Key);
            if (!_down.Contains(hotkey.Key) && hotkey.Ctrl == ctrl && hotkey.Alt == alt && hotkey.Shift == shift && hotkey.Win == win)
                pressed.Add(id);
        }
        _down.Clear();
        _down.UnionWith(nowDown);
        return pressed;
    }
}
