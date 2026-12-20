using System.Collections.Frozen;

namespace Skyfall.Core.Commands;

/// <summary>
/// A key combination such as ctrl+shift+t. Key names are normalized to one lowercase
/// spelling (ctrl, alt, shift, win, enter, esc, a, f5, pagedown, plus...).
/// </summary>
public sealed record KeyChord
{
    public static readonly FrozenSet<string> Modifiers = new[] { "ctrl", "alt", "shift", "win" }.ToFrozenSet();

    private static readonly FrozenDictionary<string, string> Aliases = new Dictionary<string, string>
    {
        ["control"] = "ctrl", ["ctl"] = "ctrl", ["cmd"] = "ctrl", ["command"] = "ctrl", ["⌘"] = "ctrl", ["^"] = "ctrl",
        ["option"] = "alt", ["opt"] = "alt", ["⌥"] = "alt", ["menu"] = "alt", ["altgr"] = "alt",
        ["⇧"] = "shift",
        ["windows"] = "win", ["super"] = "win", ["meta"] = "win", ["start"] = "win", ["lwin"] = "win", ["rwin"] = "win",
        ["return"] = "enter", ["⏎"] = "enter", ["↵"] = "enter",
        ["escape"] = "esc",
        ["del"] = "delete", ["forwarddelete"] = "delete",
        ["back"] = "backspace", ["bksp"] = "backspace",
        ["spacebar"] = "space", [" "] = "space",
        ["pgup"] = "pageup", ["page_up"] = "pageup", ["prior"] = "pageup",
        ["pgdn"] = "pagedown", ["pgdown"] = "pagedown", ["page_down"] = "pagedown", ["next"] = "pagedown",
        ["arrowup"] = "up", ["uparrow"] = "up", ["↑"] = "up",
        ["arrowdown"] = "down", ["downarrow"] = "down", ["↓"] = "down",
        ["arrowleft"] = "left", ["leftarrow"] = "left", ["←"] = "left",
        ["arrowright"] = "right", ["rightarrow"] = "right", ["→"] = "right",
        ["ins"] = "insert",
        ["+"] = "plus", ["="] = "equals", ["-"] = "minus", ["_"] = "minus",
        ["prtsc"] = "printscreen", ["printscr"] = "printscreen", ["print"] = "printscreen",
        ["caps"] = "capslock", ["apps"] = "contextmenu", ["context"] = "contextmenu",
    }.ToFrozenDictionary();

    private static readonly FrozenSet<string> Named = new[]
    {
        "enter", "esc", "tab", "space", "backspace", "delete", "insert", "home", "end", "pageup", "pagedown",
        "up", "down", "left", "right", "plus", "equals", "minus", "comma", "period", "slash", "backslash",
        "semicolon", "quote", "backquote", "bracketleft", "bracketright", "printscreen", "capslock",
        "contextmenu", "pause", "numlock", "scrolllock", "volumeup", "volumedown", "volumemute",
        "medianext", "mediaprev", "mediaplay", "mediastop",
    }.ToFrozenSet();

    private static readonly FrozenDictionary<char, string> Punctuation = new Dictionary<char, string>
    {
        [','] = "comma", ['.'] = "period", ['/'] = "slash", ['\\'] = "backslash", [';'] = "semicolon",
        ['\''] = "quote", ['`'] = "backquote", ['['] = "bracketleft", [']'] = "bracketright",
    }.ToFrozenDictionary();

    public IReadOnlyList<string> Keys { get; }

    private KeyChord(IReadOnlyList<string> keys) => Keys = keys;

    public bool Has(string key) => Keys.Contains(key);

    /// <summary>The non-modifier key, or null for a modifier-only chord like "win".</summary>
    public string? MainKey => Keys.LastOrDefault(k => !Modifiers.Contains(k));

    public IEnumerable<string> ModifierKeys => Keys.Where(Modifiers.Contains);

    public bool IsModifierOnly => MainKey is null;

    public string Display => string.Join("+", Keys.Select(Pretty));

    public override string ToString() => string.Join("+", Keys);

    public bool Equals(KeyChord? other) => other is not null && ToString() == other.ToString();

    public override int GetHashCode() => ToString().GetHashCode(StringComparison.Ordinal);

    /// <summary>True when this chord has exactly these keys, in any order.</summary>
    public bool Is(string spec) => TryParse(spec, out var other) && other.Keys.Order().SequenceEqual(Keys.Order());

    public static KeyChord Parse(string text) =>
        TryParse(text, out var chord) ? chord : throw new FormatException($"Not a key combination: {text}");

    public static bool TryParse(string text, out KeyChord chord)
    {
        chord = null!;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var parts = SplitChord(text.Trim());
        if (parts.Count == 0) return false;

        var keys = new List<string>();
        foreach (var raw in parts)
        {
            var key = NormalizeKey(raw);
            if (key is null) return false;
            if (!keys.Contains(key)) keys.Add(key);
        }

        // Modifiers first in a fixed order, then the main key(s).
        var ordered = new List<string>();
        foreach (var m in new[] { "ctrl", "alt", "shift", "win" })
            if (keys.Contains(m)) ordered.Add(m);
        var mains = keys.Where(k => !Modifiers.Contains(k)).ToList();
        if (mains.Count > 1) return false; // one main key per chord
        ordered.AddRange(mains);
        chord = new KeyChord(ordered);
        return true;
    }

    /// <summary>Normalize one key name, or null if it is not a key we know.</summary>
    public static string? NormalizeKey(string raw)
    {
        var k = raw.Trim().ToLowerInvariant();
        if (k.Length == 0) return null;
        if (Aliases.TryGetValue(k, out var alias)) k = alias;
        if (Modifiers.Contains(k) || Named.Contains(k)) return k;
        if (k.Length == 1)
        {
            var c = k[0];
            if (c is >= 'a' and <= 'z' or >= '0' and <= '9') return k;
            if (Punctuation.TryGetValue(c, out var p)) return p;
            return null;
        }
        if (k[0] == 'f' && int.TryParse(k.AsSpan(1), out var fn) && fn is >= 1 and <= 24) return k;
        if (k.StartsWith("num", StringComparison.Ordinal) && k.Length == 4 && char.IsDigit(k[3])) return k;
        return null;
    }

    private static List<string> SplitChord(string text)
    {
        // "ctrl++" means ctrl and the plus key; "ctrl+-" means ctrl and minus.
        var parts = new List<string>();
        var current = new System.Text.StringBuilder();
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '+' && current.Length > 0)
            {
                parts.Add(current.ToString());
                current.Clear();
                continue;
            }
            if (char.IsWhiteSpace(c)) continue; // "ctrl + t" == "ctrl+t"
            current.Append(c);
        }
        if (current.Length > 0) parts.Add(current.ToString());
        return parts;
    }

    private static string Pretty(string key) => key switch
    {
        "ctrl" => "Ctrl", "alt" => "Alt", "shift" => "Shift", "win" => "Win",
        "enter" => "Enter", "esc" => "Esc", "pageup" => "PgUp", "pagedown" => "PgDn",
        "plus" => "+", "minus" => "-", "equals" => "=",
        _ when key.Length == 1 => key.ToUpperInvariant(),
        _ => char.ToUpperInvariant(key[0]) + key[1..],
    };
}
