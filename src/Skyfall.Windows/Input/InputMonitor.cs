using System.Diagnostics;
using System.Runtime.InteropServices;
using Skyfall.Core.Commands;
using Skyfall.Core.Data;
using Skyfall.Core.Screen;
using static Skyfall.Windows.Interop.Native;

namespace Skyfall.Windows.Input;

public enum UserInputKind { Key, Click, Scroll, Move }

/// <summary>
/// Watches the real keyboard and mouse with low-level hooks on their own thread. It never blocks
/// the user's input except the talk shortcut's own key, and it reports:
/// Esc pressed twice within a second, the talk shortcut (tap or hold), and the user taking over.
/// Input Skyfall injected itself is recognised by its tag and ignored.
/// </summary>
public sealed class InputMonitor : IDisposable
{
    private static readonly TimeSpan EscWindow = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan HoldThreshold = TimeSpan.FromMilliseconds(320);

    private readonly Thread _thread;
    private readonly HookProc _keyboardProc;
    private readonly HookProc _mouseProc;
    private uint _threadId;
    private nint _kbHook, _mouseHook;
    private readonly ManualResetEventSlim _ready = new();

    private long _lastEscTicks;
    private bool _escArmed;

    // Talk shortcut state.
    private volatile ShortcutSpec _talk = ShortcutSpec.Parse("ctrl+alt+space");
    private bool _talkDown;
    private long _talkDownTicks;
    private bool _holdStarted;
    private Timer? _holdTimer;
    private bool _recording;

    // Takeover detection.
    private readonly Queue<(long Ticks, int X, int Y)> _moves = new();
    private POINT _lastMove;

    public InputMonitor()
    {
        _keyboardProc = KeyboardHook;
        _mouseProc = MouseHook;
        _thread = new Thread(Loop) { IsBackground = true, Name = "Skyfall input monitor", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
        _ready.Wait(TimeSpan.FromSeconds(5));
    }

    /// <summary>True when both hooks are installed. Without them Esc-twice can't be heard.</summary>
    public bool Healthy => _kbHook != 0 && _mouseHook != 0;

    public PointerTolerance Tolerance { get; set; } = PointerTolerance.Standard;

    /// <summary>Report the user touching the mouse or keyboard (Drive and Dry-run modes).</summary>
    public bool WatchForTakeover { get; set; }

    /// <summary>While set, <see cref="UserInput"/> reports real clicks, scrolls and key presses (not Skyfall's own input).</summary>
    public bool WatchForUserInput { get; set; }

    public event Action? EscapeTwice;
    public event Action? EscapeOnce;
    public event Action? TalkTapped;
    public event Action? TalkHoldStarted;
    public event Action? TalkHoldEnded;
    public event Action<UserInputKind>? UserTookOver;
    /// <summary>The user clicked, scrolled or pressed a key (modifiers and Esc alone don't count). Only while <see cref="WatchForUserInput"/>.</summary>
    public event Action<UserInputKind>? UserInput;
    /// <summary>The shortcut recorder: the next chord the user presses (then recording stops).</summary>
    public event Action<string>? ChordRecorded;

    public void SetTalkShortcut(string spec) => _talk = ShortcutSpec.Parse(spec);

    public string TalkShortcut => _talk.ToString();

    public void RecordNextChord() => _recording = true;

    public void CancelRecording() => _recording = false;

    private void Loop()
    {
        _threadId = GetCurrentThreadId();
        var module = GetModuleHandle(null);
        _kbHook = SetWindowsHookEx(WH_KEYBOARD_LL, _keyboardProc, module, 0);
        _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, module, 0);
        _ready.Set();
        while (GetMessage(out var msg, 0, 0, 0) > 0)
        {
            // Hooks are serviced inside GetMessage; nothing to dispatch.
            _ = msg;
        }
        if (_kbHook != 0) UnhookWindowsHookEx(_kbHook);
        if (_mouseHook != 0) UnhookWindowsHookEx(_mouseHook);
    }

    private static bool IsOurs(nint extra, uint flags, uint injectedFlag) =>
        extra == InjectedTag;

    private nint KeyboardHook(int nCode, nint wParam, nint lParam)
    {
        if (nCode < 0) return CallNextHookEx(0, nCode, wParam, lParam);
        var info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
        var msg = (int)wParam;
        var down = msg is WM_KEYDOWN or WM_SYSKEYDOWN;
        var up = msg is WM_KEYUP or WM_SYSKEYUP;
        var ours = IsOurs(info.dwExtraInfo, info.flags, LLKHF_INJECTED);

        if (!ours)
        {
            if (_recording && down && !IsModifierVk(info.vkCode))
            {
                _recording = false;
                var chord = CurrentModifiers();
                if (KeyMap.NameOf(info.vkCode) is { } main) chord.Add(main);
                var text = string.Join("+", chord);
                Raise(() => ChordRecorded?.Invoke(text));
                return 1; // swallow the recorded key
            }

            // Esc twice within a second stops everything; once stops speech and clears drawings.
            if (down && info.vkCode == 0x1B)
            {
                var now = Stopwatch.GetTimestamp();
                if (_escArmed && Stopwatch.GetElapsedTime(_lastEscTicks, now) <= EscWindow)
                {
                    _escArmed = false;
                    Raise(() => EscapeTwice?.Invoke());
                }
                else
                {
                    _escArmed = true;
                    _lastEscTicks = now;
                    Raise(() => EscapeOnce?.Invoke());
                }
            }

            // The talk shortcut: tap opens the palette, hold talks.
            var talk = _talk;
            if (info.vkCode == talk.MainVk || (_talkDown && talk.MainVk == info.vkCode))
            {
                if (down)
                {
                    if (_talkDown) return 1; // key repeat while held
                    if (talk.ModifiersHeld())
                    {
                        _talkDown = true;
                        _holdStarted = false;
                        _talkDownTicks = Stopwatch.GetTimestamp();
                        _holdTimer?.Dispose();
                        _holdTimer = new Timer(_ =>
                        {
                            if (_talkDown && !_holdStarted)
                            {
                                _holdStarted = true;
                                Raise(() => TalkHoldStarted?.Invoke());
                            }
                        }, null, HoldThreshold, Timeout.InfiniteTimeSpan);
                        return 1;
                    }
                }
                else if (up && _talkDown)
                {
                    _talkDown = false;
                    _holdTimer?.Dispose();
                    _holdTimer = null;
                    if (_holdStarted) Raise(() => TalkHoldEnded?.Invoke());
                    else Raise(() => TalkTapped?.Invoke());
                    return 1;
                }
            }

            if (down && WatchForTakeover && info.vkCode != 0x1B && !_talkDown)
                Raise(() => UserTookOver?.Invoke(UserInputKind.Key));
            if (down && WatchForUserInput && !_talkDown && !ours && !IsModifierOrEsc(info.vkCode))
                Raise(() => UserInput?.Invoke(UserInputKind.Key));
        }
        return CallNextHookEx(0, nCode, wParam, lParam);
    }

    private nint MouseHook(int nCode, nint wParam, nint lParam)
    {
        if (nCode < 0) return CallNextHookEx(0, nCode, wParam, lParam);
        var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
        if (info.dwExtraInfo != InjectedTag && WatchForUserInput && (info.flags & LLMHF_INJECTED) == 0)
        {
            switch ((int)wParam)
            {
                case WM_LBUTTONDOWN or WM_RBUTTONDOWN or WM_MBUTTONDOWN:
                    Raise(() => UserInput?.Invoke(UserInputKind.Click));
                    break;
                case WM_MOUSEWHEEL or WM_MOUSEHWHEEL:
                    Raise(() => UserInput?.Invoke(UserInputKind.Scroll));
                    break;
            }
        }
        if (info.dwExtraInfo != InjectedTag && WatchForTakeover)
        {
            var msg = (int)wParam;
            switch (msg)
            {
                case WM_LBUTTONDOWN or WM_RBUTTONDOWN or WM_MBUTTONDOWN:
                    Raise(() => UserTookOver?.Invoke(UserInputKind.Click));
                    break;
                case WM_MOUSEWHEEL or WM_MOUSEHWHEEL:
                    Raise(() => UserTookOver?.Invoke(UserInputKind.Scroll));
                    break;
                case WM_MOUSEMOVE when (info.flags & LLMHF_INJECTED) == 0:
                    if (MovedDeliberately(info.pt)) Raise(() => UserTookOver?.Invoke(UserInputKind.Move));
                    break;
            }
        }
        return CallNextHookEx(0, nCode, wParam, lParam);
    }

    // Shift, Ctrl, Alt (either side), Win, and Esc (Esc has its own meaning).
    private static bool IsModifierOrEsc(uint vk) => vk is 0x10 or 0x11 or 0x12 or (>= 0xA0 and <= 0xA5) or 0x5B or 0x5C or 0x1B;

    /// <summary>Small drifts are not a takeover; how much counts depends on the tolerance setting.</summary>
    private bool MovedDeliberately(POINT p)
    {
        var now = Stopwatch.GetTimestamp();
        var (count, window, distance) = Tolerance switch
        {
            PointerTolerance.Sensitive => (2, 0.25, 0),
            PointerTolerance.Assistive => (3, 0.5, 48),
            _ => (3, 0.25, 6),
        };
        if (p.X == _lastMove.X && p.Y == _lastMove.Y) return false;
        _lastMove = p;
        _moves.Enqueue((now, p.X, p.Y));
        while (_moves.Count > 0 && Stopwatch.GetElapsedTime(_moves.Peek().Ticks, now).TotalSeconds > window) _moves.Dequeue();
        if (_moves.Count < count) return false;
        var first = _moves.Peek();
        var dist = Math.Sqrt(Math.Pow(p.X - first.X, 2) + Math.Pow(p.Y - first.Y, 2));
        if (dist < distance) return false;
        _moves.Clear();
        return true;
    }

    private static bool IsModifierVk(uint vk) => vk is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or >= 0xA0 and <= 0xA5;

    private static List<string> CurrentModifiers()
    {
        var mods = new List<string>();
        if (GetAsyncKeyState(0x11) < 0) mods.Add("ctrl");
        if (GetAsyncKeyState(0x12) < 0) mods.Add("alt");
        if (GetAsyncKeyState(0x10) < 0) mods.Add("shift");
        if (GetAsyncKeyState(0x5B) < 0 || GetAsyncKeyState(0x5C) < 0) mods.Add("win");
        return mods;
    }

    // Never run user code on the hook thread: Windows drops hooks that take too long.
    private static void Raise(Action a) => ThreadPool.QueueUserWorkItem(_ =>
    {
        try { a(); } catch { /* subscriber problems must not kill the monitor */ }
    });

    public void Dispose()
    {
        if (_threadId != 0) PostThreadMessage(_threadId, WM_QUIT, 0, 0);
        _holdTimer?.Dispose();
    }

    /// <summary>A shortcut such as ctrl+alt+space, resolved to virtual keys.</summary>
    private sealed record ShortcutSpec(string Text, uint MainVk, bool Ctrl, bool Alt, bool Shift, bool Win)
    {
        public static ShortcutSpec Parse(string spec)
        {
            if (!KeyChord.TryParse(spec, out var chord) || chord.MainKey is null || !KeyMap.TryOf(chord.MainKey, out var vk))
                chord = KeyChord.Parse("ctrl+alt+space");
            KeyMap.TryOf(chord.MainKey!, out vk);
            return new ShortcutSpec(chord.ToString(), vk, chord.Has("ctrl"), chord.Has("alt"), chord.Has("shift"), chord.Has("win"));
        }

        public bool ModifiersHeld() =>
            Ctrl == (GetAsyncKeyState(0x11) < 0) && Alt == (GetAsyncKeyState(0x12) < 0)
            && Shift == (GetAsyncKeyState(0x10) < 0) && Win == (GetAsyncKeyState(0x5B) < 0 || GetAsyncKeyState(0x5C) < 0);

        public override string ToString() => Text;
    }
}

/// <summary>Checks a shortcut before it is saved: plain words for anything that would clash.</summary>
public static class ShortcutRules
{
    private static readonly Dictionary<string, string> Taken = new()
    {
        ["ctrl+space"] = "switches input language and triggers autocomplete in many editors",
        ["alt+space"] = "opens the window menu (and PowerToys Run)",
        ["win+space"] = "switches keyboard layout",
        ["win+h"] = "starts Windows voice typing",
        ["win+s"] = "opens Windows search",
        ["win+r"] = "opens the Run box",
        ["win+l"] = "locks the PC",
        ["win+d"] = "shows the desktop",
        ["win+e"] = "opens File Explorer",
        ["alt+tab"] = "switches windows",
        ["alt+f4"] = "closes the window",
        ["ctrl+alt+delete"] = "is reserved by Windows",
        ["ctrl+shift+esc"] = "opens Task Manager",
        ["ctrl+c"] = "copies", ["ctrl+v"] = "pastes", ["ctrl+x"] = "cuts", ["ctrl+z"] = "undoes",
        ["win+shift+s"] = "takes a screenshot",
        ["win+period"] = "opens the emoji panel",
    };

    /// <returns>A reason the shortcut can't be used, or null.</returns>
    public static string? Refusal(string spec)
    {
        if (!KeyChord.TryParse(spec, out var chord) || chord.MainKey is null) return "That isn't a key combination";
        if (chord.MainKey == "esc") return "Esc is reserved: pressing it twice stops Skyfall";
        if (!chord.Has("ctrl") && !chord.Has("alt") && !chord.Has("win") && !chord.MainKey.StartsWith('f'))
            return "Use Ctrl, Alt or Win with it (or a function key), so normal typing isn't caught";
        foreach (var (taken, why) in Taken)
            if (chord.Is(taken)) return $"{chord.Display} {why}";
        return null;
    }

    /// <returns>A warning worth showing but not blocking, or null.</returns>
    public static string? Warning(string spec)
    {
        if (!KeyChord.TryParse(spec, out var chord)) return null;
        if (chord.Has("ctrl") && chord.Has("alt") && chord.MainKey is { Length: 1 } k && char.IsLetterOrDigit(k[0]))
            return "On some keyboard layouts Ctrl+Alt is AltGr, which types special characters";
        if (chord.Has("win")) return "Windows may already use some Win shortcuts";
        return null;
    }
}
