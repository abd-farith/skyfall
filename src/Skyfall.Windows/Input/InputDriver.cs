using System.Collections.Frozen;
using Skyfall.Core.Commands;
using Skyfall.Core.Screen;
using Skyfall.Windows.Platform;
using static Skyfall.Windows.Interop.Native;

namespace Skyfall.Windows.Input;

/// <summary>Key names (as <see cref="KeyChord"/> spells them) to Windows virtual-key codes.</summary>
public static class KeyMap
{
    private static readonly FrozenDictionary<string, (ushort Vk, bool Extended)> Map = Build();

    private static FrozenDictionary<string, (ushort, bool)> Build()
    {
        var m = new Dictionary<string, (ushort, bool)>
        {
            ["ctrl"] = (0x11, false), ["alt"] = (0x12, false), ["shift"] = (0x10, false), ["win"] = (0x5B, true),
            ["enter"] = (0x0D, false), ["esc"] = (0x1B, false), ["tab"] = (0x09, false), ["space"] = (0x20, false),
            ["backspace"] = (0x08, false), ["delete"] = (0x2E, true), ["insert"] = (0x2D, true),
            ["home"] = (0x24, true), ["end"] = (0x23, true), ["pageup"] = (0x21, true), ["pagedown"] = (0x22, true),
            ["up"] = (0x26, true), ["down"] = (0x28, true), ["left"] = (0x25, true), ["right"] = (0x27, true),
            ["plus"] = (0xBB, false), ["equals"] = (0xBB, false), ["minus"] = (0xBD, false), ["comma"] = (0xBC, false),
            ["period"] = (0xBE, false), ["slash"] = (0xBF, false), ["backslash"] = (0xDC, false), ["semicolon"] = (0xBA, false),
            ["quote"] = (0xDE, false), ["backquote"] = (0xC0, false), ["bracketleft"] = (0xDB, false), ["bracketright"] = (0xDD, false),
            ["printscreen"] = (0x2C, true), ["capslock"] = (0x14, false), ["contextmenu"] = (0x5D, true), ["pause"] = (0x13, false),
            ["numlock"] = (0x90, true), ["scrolllock"] = (0x91, false),
            ["volumeup"] = (0xAF, true), ["volumedown"] = (0xAE, true), ["volumemute"] = (0xAD, true),
            ["medianext"] = (0xB0, true), ["mediaprev"] = (0xB1, true), ["mediaplay"] = (0xB3, true), ["mediastop"] = (0xB2, true),
        };
        for (var c = 'a'; c <= 'z'; c++) m[c.ToString()] = ((ushort)char.ToUpperInvariant(c), false);
        for (var c = '0'; c <= '9'; c++) m[c.ToString()] = (c, false);
        for (var i = 0; i <= 9; i++) m[$"num{i}"] = ((ushort)(0x60 + i), false);
        for (var i = 1; i <= 24; i++) m[$"f{i}"] = ((ushort)(0x6F + i), false);
        return m.ToFrozenDictionary();
    }

    public static (ushort Vk, bool Extended) Of(string key) =>
        Map.TryGetValue(key, out var v) ? v : throw new ArgumentException($"No Windows key for '{key}'");

    public static bool TryOf(string key, out ushort vk)
    {
        var ok = Map.TryGetValue(key, out var v);
        vk = v.Vk;
        return ok;
    }

    /// <summary>The key name for a virtual-key code (for the shortcut recorder).</summary>
    public static string? NameOf(uint vk)
    {
        if (vk is 0xA2 or 0xA3) return "ctrl";
        if (vk is 0xA4 or 0xA5) return "alt";
        if (vk is 0xA0 or 0xA1) return "shift";
        if (vk is 0x5C) return "win";
        foreach (var (name, v) in Map)
            if (v.Vk == vk && name is not ("equals")) return name;
        return null;
    }
}

/// <summary>
/// Real mouse and keyboard input through SendInput. Every event carries Skyfall's tag so the
/// input monitor can tell it from the user's. Tracks what it holds so Stop can let go of it all.
/// </summary>
public sealed class InputDriver
{
    private readonly HashSet<string> _heldKeys = [];
    private readonly HashSet<MouseButton> _heldButtons = [];
    private readonly object _lock = new();

    public TimeSpan TypeDelay { get; set; } = TimeSpan.FromMilliseconds(6);

    public void MoveTo(ScreenPoint p)
    {
        var desk = Displays.VirtualDesktop();
        var nx = (int)Math.Round((p.X - desk.X) * 65535.0 / Math.Max(1, desk.Width - 1));
        var ny = (int)Math.Round((p.Y - desk.Y) * 65535.0 / Math.Max(1, desk.Height - 1));
        Send(Mouse(MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK, nx, ny, 0));
    }

    public async Task ClickAsync(ScreenPoint p, MouseButton button, int count, CancellationToken ct)
    {
        MoveTo(p);
        await Task.Delay(30, ct).ConfigureAwait(false);
        var (down, up) = Flags(button);
        for (var i = 0; i < count; i++)
        {
            Send(Mouse(down, 0, 0, 0), Mouse(up, 0, 0, 0));
            if (i + 1 < count) await Task.Delay(60, ct).ConfigureAwait(false);
        }
    }

    public async Task DragAsync(ScreenPoint from, ScreenPoint to, CancellationToken ct)
    {
        MoveTo(from);
        await Task.Delay(40, ct).ConfigureAwait(false);
        HoldMouse(MouseButton.Left);
        try
        {
            const int steps = 12;
            for (var i = 1; i <= steps; i++)
            {
                MoveTo(new ScreenPoint(from.X + (to.X - from.X) * i / steps, from.Y + (to.Y - from.Y) * i / steps));
                await Task.Delay(16, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            ReleaseMouse(MouseButton.Left);
        }
    }

    public async Task ScrollAsync(ScreenPoint at, int dx, int dy, CancellationToken ct)
    {
        MoveTo(at);
        await Task.Delay(20, ct).ConfigureAwait(false);
        // One notch at a time reads as a person scrolling and lets apps keep up.
        for (var i = 0; i < Math.Abs(dy); i++)
        {
            Send(Mouse(MOUSEEVENTF_WHEEL, 0, 0, dy > 0 ? -WHEEL_DELTA : WHEEL_DELTA));
            await Task.Delay(12, ct).ConfigureAwait(false);
        }
        for (var i = 0; i < Math.Abs(dx); i++)
        {
            Send(Mouse(MOUSEEVENTF_HWHEEL, 0, 0, dx > 0 ? WHEEL_DELTA : -WHEEL_DELTA));
            await Task.Delay(12, ct).ConfigureAwait(false);
        }
    }

    public void Press(KeyChord chord)
    {
        var inputs = new List<INPUT>();
        foreach (var k in chord.Keys) inputs.Add(Key(k, up: false));
        foreach (var k in chord.Keys.Reverse()) inputs.Add(Key(k, up: true));
        Send([.. inputs]);
    }

    /// <summary>Between letters when they have to be typed one by one: slow enough that apps don't drop or repeat them.</summary>
    public static readonly TimeSpan SafeTypeDelay = TimeSpan.FromMilliseconds(25);

    /// <summary>
    /// Enters text where the keyboard focus is. More than a few characters are pasted in one go (the clipboard is
    /// put back right after): sent fast one by one, letters get dropped or repeated by some apps (Windows 11
    /// Notepad). When the clipboard can't be borrowed, the letters are typed at a pace those apps keep up with.
    /// </summary>
    public async Task EnterTextAsync(string text, CancellationToken ct)
    {
        if (text.Length > 3 && ClipboardText.Lend(text.Replace("\r\n", "\n").Replace("\n", "\r\n")))
        {
            await Task.Delay(30, ct).ConfigureAwait(false);
            Press(KeyChord.Parse("ctrl+v"));
            await Task.Delay(200, ct).ConfigureAwait(false); // let the app take it in before the next step
            return;
        }
        await TypeAsync(text, ct, text.Length > 3 && TypeDelay < SafeTypeDelay ? SafeTypeDelay : TypeDelay).ConfigureAwait(false);
    }

    public Task TypeAsync(string text, CancellationToken ct) => TypeAsync(text, ct, TypeDelay);

    private async Task TypeAsync(string text, CancellationToken ct, TimeSpan delay)
    {
        for (var i = 0; i < text.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var c = text[i];
            if (c == '\r') continue;
            if (c == '\n') Send(Key("enter", false), Key("enter", true));
            else if (c == '\t') Send(Key("tab", false), Key("tab", true));
            else if (char.IsHighSurrogate(c) && i + 1 < text.Length)
            {
                var low = text[++i];
                Send(Unicode(c, false), Unicode(low, false), Unicode(c, true), Unicode(low, true));
            }
            else Send(Unicode(c, false), Unicode(c, true));
            if (delay > TimeSpan.Zero) await Task.Delay(delay, ct).ConfigureAwait(false);
        }
    }

    public void HoldKey(string key)
    {
        lock (_lock) _heldKeys.Add(key);
        Send(Key(key, up: false));
    }

    public void ReleaseKey(string key)
    {
        lock (_lock) _heldKeys.Remove(key);
        Send(Key(key, up: true));
    }

    public void HoldMouse(MouseButton b)
    {
        lock (_lock) _heldButtons.Add(b);
        Send(Mouse(Flags(b).Down, 0, 0, 0));
    }

    public void ReleaseMouse(MouseButton b)
    {
        lock (_lock) _heldButtons.Remove(b);
        Send(Mouse(Flags(b).Up, 0, 0, 0));
    }

    /// <summary>Lets go of every key and button Skyfall is holding.</summary>
    public void ReleaseAll()
    {
        string[] keys;
        MouseButton[] buttons;
        lock (_lock)
        {
            keys = [.. _heldKeys];
            buttons = [.. _heldButtons];
            _heldKeys.Clear();
            _heldButtons.Clear();
        }
        foreach (var k in keys) Send(Key(k, up: true));
        foreach (var b in buttons) Send(Mouse(Flags(b).Up, 0, 0, 0));
    }

    public bool HoldsAnything
    {
        get { lock (_lock) return _heldKeys.Count > 0 || _heldButtons.Count > 0; }
    }

    // ---- building INPUTs -------------------------------------------------------------

    private static (uint Down, uint Up) Flags(MouseButton b) => b switch
    {
        MouseButton.Right => (MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_RIGHTUP),
        MouseButton.Middle => (MOUSEEVENTF_MIDDLEDOWN, MOUSEEVENTF_MIDDLEUP),
        _ => (MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP),
    };

    private static INPUT Mouse(uint flags, int dx, int dy, int data) => new()
    {
        Type = INPUT_MOUSE,
        U = new InputUnion { mi = new MOUSEINPUT { dx = dx, dy = dy, mouseData = data, dwFlags = flags, dwExtraInfo = InjectedTag } },
    };

    private static INPUT Key(string key, bool up)
    {
        var (vk, ext) = KeyMap.Of(key);
        var scan = (ushort)MapVirtualKey(vk, 0);
        return new INPUT
        {
            Type = INPUT_KEYBOARD,
            U = new InputUnion
            {
                ki = new KEYBDINPUT
                {
                    wVk = vk, wScan = scan, dwExtraInfo = InjectedTag,
                    dwFlags = (up ? KEYEVENTF_KEYUP : 0) | (ext ? KEYEVENTF_EXTENDEDKEY : 0),
                },
            },
        };
    }

    private static INPUT Unicode(char c, bool up) => new()
    {
        Type = INPUT_KEYBOARD,
        U = new InputUnion { ki = new KEYBDINPUT { wScan = c, dwFlags = KEYEVENTF_UNICODE | (up ? KEYEVENTF_KEYUP : 0), dwExtraInfo = InjectedTag } },
    };

    private static void Send(params INPUT[] inputs)
    {
        var sent = SendInput((uint)inputs.Length, inputs, INPUT.Size);
        if (sent != inputs.Length)
            throw new InvalidOperationException("Windows blocked the input. If the target app runs as administrator, Skyfall can't control it.");
    }
}
