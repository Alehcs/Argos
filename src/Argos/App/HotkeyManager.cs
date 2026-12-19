using System.Runtime.InteropServices;
using System.Windows.Forms;
using Argos.Engine;

namespace Argos.App;

/// <summary>
/// System-wide hotkeys via RegisterHotKey on a message-only window: Windows matches the keys itself and Argos wakes
/// only for its own combos. Many games keep other apps' hotkeys from running while they are in front, so a small
/// thread also looks at Argos's keys forty times a second (<see cref="KeyWatch"/>); a press seen both ways counts once.
/// A key another app holds is tried again by <see cref="RetryPending"/>; while the user types a key into a hotkey box,
/// Argos's keys are let go (<see cref="Suspend"/>), so the box gets them and nothing runs.
/// </summary>
public sealed class HotkeyManager : NativeWindow, IDisposable
{
    const int WM_HOTKEY = 0x0312;
    /// <summary>A press the key watch saw, posted to this window from its thread (WM_APP + 0x31).</summary>
    const int WM_KEYWATCH = 0x8031;
    /// <summary>The same key seen by both Windows and the key watch, or pressed again this soon, counts once.</summary>
    const long RepeatMs = 400;
    const int WatchMs = 25;
    const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_SHIFT = 0x4, MOD_WIN = 0x8, MOD_NOREPEAT = 0x4000;
    const int ProbeId = 0xBFFF;
    static readonly IntPtr HWND_MESSAGE = new(-3);

    readonly Dictionary<int, string> _idsByAtom = [];
    readonly Dictionary<int, Hotkey> _keysByAtom = [];
    readonly Dictionary<string, long> _lastFired = [];
    readonly IntPtr _window;
    readonly Thread _watchThread;
    /// <summary>The registered keys the watch thread looks at (replaced whole, read without a lock).</summary>
    volatile (int Id, Hotkey Hotkey)[] _watched = [];
    volatile bool _stopping;
    readonly Dictionary<string, bool> _status = [];
    /// <summary>Every key Argos wants, by id (kept while suspended, registered again on resume).</summary>
    readonly Dictionary<string, Hotkey> _wanted = [];
    /// <summary>Keys another app held when they were registered, tried again by <see cref="RetryPending"/>.</summary>
    readonly Dictionary<string, Hotkey> _pending = [];
    int _nextAtom = 1;

    public event Action<string>? Pressed;

    public IReadOnlyDictionary<string, bool> Status => _status;

    /// <summary>Whether Argos's keys are let go because the user is typing one into a hotkey box.</summary>
    public bool Suspended { get; private set; }

    public HotkeyManager()
    {
        CreateHandle(new CreateParams { Parent = HWND_MESSAGE });
        _window = Handle;
        _watchThread = new Thread(WatchKeys) { IsBackground = true, Name = "Argos keys" };
        _watchThread.Start();
    }

    /// <summary>Looks at Argos's keys and posts each new press to the window, where Windows's own hotkeys arrive too.</summary>
    void WatchKeys()
    {
        var watch = new KeyWatch();
        while (!_stopping)
        {
            foreach (int atom in watch.Step(_watched, key => (GetAsyncKeyState((int)key) & 0x8000) != 0))
                PostMessage(_window, WM_KEYWATCH, atom, IntPtr.Zero);
            Thread.Sleep(WatchMs);
        }
    }

    /// <summary>Whether no app (Argos included) holds these keys: reserved for an instant and let go.</summary>
    public static bool IsFree(Hotkey hotkey)
    {
        bool free = RegisterHotKey(IntPtr.Zero, ProbeId, Modifiers(hotkey), (uint)hotkey.Key);
        if (free)
            UnregisterHotKey(IntPtr.Zero, ProbeId);
        return free;
    }

    /// <summary>Registers <paramref name="hotkey"/> under <paramref name="id"/>; false when another app owns it.</summary>
    public bool Register(string id, Hotkey hotkey)
    {
        _wanted[id] = hotkey;
        if (Suspended)
        {
            _status[id] = true; // taken when typing ends
            return true;
        }
        bool ok = Reserve(id, hotkey);
        if (ok)
            _pending.Remove(id);
        else
            _pending[id] = hotkey;
        return ok;
    }

    /// <summary>
    /// Tries the keys another app held once more (every few seconds, and when the settings window asks for the status):
    /// one Windows call per such key, nothing at all when every key works. A key held for a moment when Windows started
    /// Argos is so taken as soon as it is free, without reopening Argos.
    /// </summary>
    public void RetryPending()
    {
        if (_pending.Count == 0 || Suspended)
            return;
        foreach (var (id, hotkey) in _pending.ToList())
            if (Reserve(id, hotkey))
                _pending.Remove(id);
    }

    /// <summary>Lets Argos's keys go while one is typed into a hotkey box.</summary>
    public void Suspend()
    {
        if (Suspended)
            return;
        ReleaseAll();
        Suspended = true;
    }

    /// <summary>Takes the keys again after typing (the ones saved meanwhile included).</summary>
    public void Resume()
    {
        if (!Suspended)
            return;
        Suspended = false;
        _pending.Clear();
        foreach (var (id, hotkey) in _wanted)
            if (!Reserve(id, hotkey))
                _pending[id] = hotkey;
    }

    public void UnregisterAll()
    {
        ReleaseAll();
        _status.Clear();
        _wanted.Clear();
        _pending.Clear();
    }

    void ReleaseAll()
    {
        foreach (int atom in _idsByAtom.Keys)
            UnregisterHotKey(Handle, atom);
        _idsByAtom.Clear();
        _keysByAtom.Clear();
        _watched = [];
    }

    bool Reserve(string id, Hotkey hotkey)
    {
        int atom = _nextAtom++;
        bool ok = RegisterHotKey(Handle, atom, Modifiers(hotkey), (uint)hotkey.Key);
        if (ok)
        {
            _idsByAtom[atom] = id;
            _keysByAtom[atom] = hotkey;
            _watched = [.. _keysByAtom.Select(k => (k.Key, k.Value))];
        }
        _status[id] = ok;
        return ok;
    }

    static uint Modifiers(Hotkey hotkey)
    {
        uint mods = MOD_NOREPEAT;
        if (hotkey.Ctrl) mods |= MOD_CONTROL;
        if (hotkey.Alt) mods |= MOD_ALT;
        if (hotkey.Shift) mods |= MOD_SHIFT;
        if (hotkey.Win) mods |= MOD_WIN;
        return mods;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg is WM_HOTKEY or WM_KEYWATCH)
            Fire((int)m.WParam, m.Msg == WM_HOTKEY ? "Windows" : "key watch", Environment.TickCount64);
        base.WndProc(ref m);
    }

    /// <summary>Runs a press once: a key let go meanwhile, or the same press seen the other way, is ignored.</summary>
    internal bool Fire(int atom, string source, long nowMs)
    {
        if (!_idsByAtom.TryGetValue(atom, out string? id))
            return false;
        if (_lastFired.TryGetValue(id, out long last) && nowMs - last < RepeatMs)
            return false;
        _lastFired[id] = nowMs;
        ObsLog.Info($"key {id} pressed (seen by {source})");
        Pressed?.Invoke(id);
        return true;
    }

    /// <summary>The atom a registered key has (for tests).</summary>
    internal int AtomOf(string id) => _idsByAtom.FirstOrDefault(k => k.Value == id).Key;

    public void Dispose()
    {
        _stopping = true;
        _watchThread.Join(500);
        UnregisterAll();
        DestroyHandle();
    }

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll")]
    static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    static extern bool PostMessage(IntPtr hWnd, int msg, int wParam, IntPtr lParam);
}
