using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Skyfall.Core.Commands;

public enum CoordinateSpace
{
    /// <summary>Coordinates are pixels of the screenshot the model saw.</summary>
    Pixels,
    /// <summary>Coordinates are on a 0–1000 grid over the screenshot (Gemini-style models).</summary>
    Grid1000,
}

public sealed record ParseOptions(int FrameWidth, int FrameHeight, CoordinateSpace Space = CoordinateSpace.Pixels)
{
    public static ParseOptions Default { get; } = new(1280, 720);
}

public enum ParseOutcome
{
    /// <summary>A command was parsed.</summary>
    Command,
    /// <summary>The line is not a command (prose, a code fence, a blank line). Ignore it.</summary>
    Ignored,
    /// <summary>The line starts with a command word but is malformed. Report it back to the model.</summary>
    Invalid,
}

public sealed record ParseResult(ParseOutcome Outcome, Command? Command = null, string? Error = null)
{
    public static ParseResult Ignore { get; } = new(ParseOutcome.Ignored);
    public static ParseResult Ok(Command c) => new(ParseOutcome.Command, c);
    public static ParseResult Bad(string error) => new(ParseOutcome.Invalid, null, error);
}

/// <summary>
/// Parses one line of model output into a <see cref="Command"/>. Tolerant of the ways models
/// decorate lines: bullets, numbering, backticks, call syntax like click(10, 20), smart quotes.
/// </summary>
public static partial class CommandParser
{
    public const int MaxTypeLength = 2000;
    public const int MaxSayLength = 500;
    public const int MaxWaitMs = 10_000;

    private static readonly HashSet<string> Verbs = new(StringComparer.Ordinal)
    {
        "move", "click", "double", "doubleclick", "double_click", "triple", "tripleclick", "right", "rightclick",
        "right_click", "drag", "scroll", "type", "press", "hold", "release", "wait", "open", "zoom", "inspect",
        "copy", "say", "note", "done", "task", "focus", "point", "circle", "box", "highlight", "arrow", "label",
        "step", "clear", "run", "shell", "powershell",
    };

    public static ParseResult Parse(string line, ParseOptions? options = null)
    {
        options ??= ParseOptions.Default;
        var text = Normalize(line);
        if (text.Length == 0) return ParseResult.Ignore;

        List<Token> tokens;
        try
        {
            tokens = Tokenize(text);
        }
        catch (FormatException ex)
        {
            return LooksLikeCommand(text) ? ParseResult.Bad(ex.Message) : ParseResult.Ignore;
        }
        if (tokens.Count == 0 || tokens[0].Kind != TokenKind.Word) return ParseResult.Ignore;

        var verb = tokens[0].Text.ToLowerInvariant();
        if (!Verbs.Contains(verb)) return ParseResult.Ignore;

        // Prose that happens to start with a verb ("Click the blue button to continue.") is ignored,
        // not reported: a real command's arguments are numbers, #N, quoted strings or known words.
        var args = tokens.Skip(1).ToList();
        try
        {
            var command = Build(verb, args, text, options);
            if (command is null) return ParseResult.Ignore;
            return ParseResult.Ok(command with { Line = Canonical(command, text) });
        }
        catch (FormatException ex)
        {
            return ParseResult.Bad($"{ex.Message} (in: {Truncate(text, 80)})");
        }
    }

    private static string Canonical(Command c, string normalized) => normalized;

    private static Command? Build(string verb, List<Token> a, string text, ParseOptions o)
    {
        switch (verb)
        {
            case "move":
                return new MoveCommand(Point(a, 0, o, verb));

            case "click":
                if (a.Count >= 1 && a[0].Kind == TokenKind.Element) return new ElementPressCommand(a[0].Number);
                {
                    var at = Point(a, 0, o, verb);
                    var button = MouseButton.Left;
                    var count = 1;
                    foreach (var t in a.Skip(2))
                    {
                        var w = t.Text.ToLowerInvariant();
                        if (w is "left") button = MouseButton.Left;
                        else if (w is "right") button = MouseButton.Right;
                        else if (w is "middle") button = MouseButton.Middle;
                        else if (w is "double") count = 2;
                        else if (w is "triple") count = 3;
                        else if (w.Length == 2 && w[0] == 'x' && char.IsDigit(w[1])) count = w[1] - '0';
                        else if (t.Kind == TokenKind.Number && t.Number is >= 1 and <= 3 && a.IndexOf(t) == 2) count = t.Number;
                        else throw new FormatException($"Unknown click option '{t.Text}'");
                    }
                    if (count is < 1 or > 3) throw new FormatException("Click count must be 1 to 3");
                    return new ClickCommand(at, button, count);
                }

            case "double" or "doubleclick" or "double_click":
                if (a.Count >= 1 && a[0].Kind == TokenKind.Word && a[0].Text.Equals("click", StringComparison.OrdinalIgnoreCase)) a = a.Skip(1).ToList();
                return new ClickCommand(Point(a, 0, o, "double"), MouseButton.Left, 2);

            case "triple" or "tripleclick":
                if (a.Count >= 1 && a[0].Kind == TokenKind.Word && a[0].Text.Equals("click", StringComparison.OrdinalIgnoreCase)) a = a.Skip(1).ToList();
                return new ClickCommand(Point(a, 0, o, "triple"), MouseButton.Left, 3);

            case "right" or "rightclick" or "right_click":
                if (a.Count >= 1 && a[0].Kind == TokenKind.Word && a[0].Text.Equals("click", StringComparison.OrdinalIgnoreCase)) a = a.Skip(1).ToList();
                if (a.Count == 0 || a[0].Kind != TokenKind.Number) return null; // "right now..." is prose
                return new ClickCommand(Point(a, 0, o, "right click"), MouseButton.Right, 1);

            case "drag":
                return new DragCommand(Point(a, 0, o, verb), Point(a, 2, o, verb));

            case "scroll":
                return Scroll(a, o);

            case "type":
            {
                int? element = null;
                var rest = a;
                if (rest.Count >= 1 && rest[0].Kind == TokenKind.Element)
                {
                    element = rest[0].Number;
                    rest = rest.Skip(1).ToList();
                }
                string value;
                if (rest.Count >= 1 && rest[0].Kind == TokenKind.Quoted) value = rest[0].Text;
                else if (rest.Count == 0) throw new FormatException("type needs text in quotes");
                else value = RestOfLine(text, element is null ? 1 : 2);
                if (value.Length == 0) throw new FormatException("type needs text in quotes");
                if (value.Length > MaxTypeLength) throw new FormatException($"type text is longer than {MaxTypeLength} characters");
                return new TypeCommand(value, element);
            }

            case "press":
            {
                if (a.Count >= 1 && a[0].Kind == TokenKind.Element) return new ElementPressCommand(a[0].Number);
                if (a.Count == 0) throw new FormatException("press needs a key, like press ctrl+t");
                var spec = a[0].Kind == TokenKind.Quoted ? a[0].Text : RestOfLine(text, 1);
                if (!KeyChord.TryParse(spec, out var chord))
                {
                    if (spec.Split(' ').Length > 3) return null; // "Press the button that says..." is prose
                    throw new FormatException($"Unknown key '{spec}'");
                }
                return new PressCommand(chord);
            }

            case "hold" or "release":
            {
                if (a.Count == 0) throw new FormatException($"{verb} needs a key or 'mouse'");
                if (a[0].Text.Equals("mouse", StringComparison.OrdinalIgnoreCase))
                {
                    var button = a.Count > 1 ? Button(a[1].Text) : MouseButton.Left;
                    return verb == "hold" ? new HoldMouseCommand(button) : new ReleaseMouseCommand(button);
                }
                var key = KeyChord.NormalizeKey(a[0].Text) ?? throw new FormatException($"Unknown key '{a[0].Text}'");
                return verb == "hold" ? new HoldKeyCommand(key) : new ReleaseKeyCommand(key);
            }

            case "wait":
            {
                if (a.Count == 0 || a[0].Kind != TokenKind.Number) throw new FormatException("wait needs milliseconds");
                var ms = a[0].Number;
                if (a.Count > 1 && a[1].Text.ToLowerInvariant() is "s" or "sec" or "secs" or "second" or "seconds") ms *= 1000;
                return new WaitCommand(Math.Clamp(ms, 0, MaxWaitMs));
            }

            case "open":
            {
                if (a.Count == 0) throw new FormatException("open needs an app, folder or web address");
                var target = a[0].Kind == TokenKind.Quoted ? a[0].Text : RestOfLine(text, 1).Trim().TrimEnd('.');
                if (target.Length == 0) throw new FormatException("open needs an app, folder or web address");
                return new OpenCommand(target);
            }

            case "run" or "shell" or "powershell":
            {
                // Only the quoted form is a command: "Run the installer first" is the model thinking aloud.
                if (a.Count == 0 || a[0].Kind != TokenKind.Quoted) return null;
                var script = a[0].Text.Trim();
                if (script.Length == 0) throw new FormatException("run needs a PowerShell command in quotes");
                if (script.Length > 2000) throw new FormatException("run commands must be under 2000 characters; split it up");
                return new RunCommand(script);
            }

            case "zoom" or "inspect":
                return new ZoomCommand(Rect(a, 0, o, verb));

            case "copy":
                if (a.Count == 0 || a[0].Kind != TokenKind.Number) return null; // "copy the text" is prose
                return new CopyRegionCommand(Rect(a, 0, o, verb));

            case "say":
            {
                var s = a.Count >= 1 && a[0].Kind == TokenKind.Quoted ? a[0].Text : RestOfLine(text, 1);
                if (s.Length == 0) throw new FormatException("say needs text");
                return new SayCommand(Truncate(s, MaxSayLength));
            }

            case "note":
            {
                var s = a.Count >= 1 && a[0].Kind == TokenKind.Quoted ? a[0].Text : RestOfLine(text, 1);
                return s.Length == 0 ? throw new FormatException("note needs text") : new NoteCommand(Truncate(s, 300));
            }

            case "done":
            {
                var s = a.Count >= 1 && a[0].Kind == TokenKind.Quoted ? a[0].Text : RestOfLine(text, 1);
                return new DoneCommand(Truncate(s, MaxSayLength));
            }

            case "task":
            {
                if (a.Count < 2) throw new FormatException("task needs add, activate or done and an argument");
                var op = a[0].Text.ToLowerInvariant() switch
                {
                    "add" => TaskOp.Add,
                    "activate" or "start" => TaskOp.Activate,
                    "done" or "finish" => TaskOp.Done,
                    _ => throw new FormatException($"Unknown task operation '{a[0].Text}'"),
                };
                var arg = a[1].Kind == TokenKind.Quoted ? a[1].Text : RestOfLine(text, 2);
                return new TaskCommand(op, Truncate(arg, 200));
            }

            case "focus":
                if (a.Count == 0 || a[0].Kind != TokenKind.Element) throw new FormatException("focus needs an element like #3");
                return new FocusCommand(a[0].Number);

            case "point":
            {
                if (a.Count >= 1 && a[0].Kind == TokenKind.Element)
                    return new PointCommand(null, a[0].Number, a.Count > 1 && a[1].Kind == TokenKind.Quoted ? a[1].Text : null);
                if (a.Count >= 1 && a[0].Kind == TokenKind.Quoted) return null; // pointer-lane form, not supported yet
                var p = Point(a, 0, o, verb);
                return new PointCommand(p, null, a.Count > 2 && a[2].Kind == TokenKind.Quoted ? a[2].Text : null);
            }

            case "circle":
            {
                var (nums, txt, color, keep) = Shape(a, 3, o, verb, scaleIndexes: [0, 1, 2], radius: true);
                return new DrawCommand(DrawShape.Circle, nums, txt, color, keep);
            }
            case "box" or "highlight":
            {
                if (a.Count == 0 || a[0].Kind != TokenKind.Number) return null;
                var (nums, txt, color, keep) = Shape(a, 4, o, verb, scaleIndexes: [0, 1, 2, 3], radius: false);
                return new DrawCommand(verb == "box" ? DrawShape.Box : DrawShape.Highlight, nums, txt, color, keep);
            }
            case "arrow":
            {
                var (nums, txt, color, keep) = Shape(a, 4, o, verb, scaleIndexes: [0, 1, 2, 3], radius: false);
                if (nums[0] == nums[2] && nums[1] == nums[3]) throw new FormatException("arrow ends are the same point");
                return new DrawCommand(DrawShape.Arrow, nums, txt, color, keep);
            }
            case "label":
            {
                if (a.Count == 0 || a[0].Kind != TokenKind.Number) return null;
                var (nums, txt, color, keep) = Shape(a, 2, o, verb, scaleIndexes: [0, 1], radius: false);
                if (string.IsNullOrEmpty(txt)) throw new FormatException("label needs text in quotes");
                return new DrawCommand(DrawShape.Label, nums, txt, color, keep);
            }
            case "step":
            {
                if (a.Count == 0 || a[0].Kind != TokenKind.Number) return null;
                var n = a[0].Number;
                if (n is < 1 or > 99) throw new FormatException("step number must be 1 to 99");
                var rest = a.Skip(1).ToList();
                var (nums, txt, color, keep) = Shape(rest, 2, o, verb, scaleIndexes: [0, 1], radius: false);
                return new DrawCommand(DrawShape.Step, [n, nums[0], nums[1]], txt, color, keep);
            }
            case "clear":
                return a.Count == 0 ? new DrawCommand(DrawShape.Clear, [], null, null, false) : null;
        }
        return null;
    }

    private static Command Scroll(List<Token> a, ParseOptions o)
    {
        // scroll up|down|left|right [N]  (at the centre of the screen)
        if (a.Count >= 1 && a[0].Kind == TokenKind.Word)
        {
            var amount = a.Count >= 2 && a[1].Kind == TokenKind.Number ? a[1].Number : 5;
            var centre = new PixelPoint(o.FrameWidth / 2, o.FrameHeight / 2);
            return a[0].Text.ToLowerInvariant() switch
            {
                "down" => new ScrollCommand(centre, 0, amount),
                "up" => new ScrollCommand(centre, 0, -amount),
                "right" => new ScrollCommand(centre, amount, 0),
                "left" => new ScrollCommand(centre, -amount, 0),
                _ => throw new FormatException($"Unknown scroll direction '{a[0].Text}'"),
            };
        }
        var at = Point(a, 0, o, "scroll");
        if (a.Count < 4) throw new FormatException("scroll needs X Y DX DY");
        var dx = SignedNumber(a[2]);
        var dy = SignedNumber(a[3]);
        if (dx == 0 && dy == 0) throw new FormatException("scroll amount is zero");
        return new ScrollCommand(at, Math.Clamp(dx, -50, 50), Math.Clamp(dy, -50, 50));
    }

    private static (int[] Nums, string? Text, string? Color, bool Keep) Shape(
        List<Token> a, int count, ParseOptions o, string verb, int[] scaleIndexes, bool radius)
    {
        if (a.Count < count) throw new FormatException($"{verb} needs {count} numbers");
        var nums = new int[count];
        for (var i = 0; i < count; i++)
        {
            if (a[i].Kind != TokenKind.Number) throw new FormatException($"{verb} needs {count} numbers");
            nums[i] = a[i].Number;
        }
        if (o.Space == CoordinateSpace.Grid1000)
        {
            foreach (var i in scaleIndexes)
            {
                var useWidth = i % 2 == 0 || (radius && i == 2);
                nums[i] = (int)Math.Round(nums[i] / 1000.0 * (useWidth ? o.FrameWidth : o.FrameHeight));
            }
        }
        // Clip into the frame.
        for (var i = 0; i < Math.Min(count, 4); i++)
        {
            if (radius && i == 2) { nums[i] = Math.Clamp(nums[i], 2, Math.Max(o.FrameWidth, o.FrameHeight)); continue; }
            var max = i % 2 == 0 ? o.FrameWidth : o.FrameHeight;
            nums[i] = Math.Clamp(nums[i], 0, max);
        }
        string? text = null, color = null;
        var keep = false;
        foreach (var t in a.Skip(count))
        {
            if (t.Kind == TokenKind.Quoted) text = Truncate(t.Text, 120);
            else if (t.Text.StartsWith("color=", StringComparison.OrdinalIgnoreCase)) color = t.Text[6..];
            else if (t.Text.Equals("keep", StringComparison.OrdinalIgnoreCase)) keep = true;
        }
        return (nums, text, color, keep);
    }

    private static PixelPoint Point(List<Token> a, int i, ParseOptions o, string verb)
    {
        if (a.Count < i + 2 || a[i].Kind != TokenKind.Number || a[i + 1].Kind != TokenKind.Number)
            throw new FormatException($"{verb} needs X Y");
        return ToFrame(a[i].Number, a[i + 1].Number, o);
    }

    private static PixelRect Rect(List<Token> a, int i, ParseOptions o, string verb)
    {
        if (a.Count < i + 4 || a.Skip(i).Take(4).Any(t => t.Kind != TokenKind.Number))
            throw new FormatException($"{verb} needs X Y W H");
        var tl = ToFrame(a[i].Number, a[i + 1].Number, o);
        int w = a[i + 2].Number, h = a[i + 3].Number;
        if (o.Space == CoordinateSpace.Grid1000)
        {
            w = (int)Math.Round(w / 1000.0 * o.FrameWidth);
            h = (int)Math.Round(h / 1000.0 * o.FrameHeight);
        }
        w = Math.Clamp(w, 1, o.FrameWidth - tl.X);
        h = Math.Clamp(h, 1, o.FrameHeight - tl.Y);
        return new PixelRect(tl.X, tl.Y, w, h);
    }

    private static PixelPoint ToFrame(int x, int y, ParseOptions o)
    {
        double fx = x, fy = y;
        if (o.Space == CoordinateSpace.Grid1000)
        {
            if (x is < 0 or > 1000 || y is < 0 or > 1000) throw new FormatException("grid coordinates must be 0 to 1000");
            fx = x / 1000.0 * o.FrameWidth;
            fy = y / 1000.0 * o.FrameHeight;
        }
        // Allow a small slop outside the frame (models round), refuse anything further.
        var slopX = Math.Max(4, o.FrameWidth * 0.02);
        var slopY = Math.Max(4, o.FrameHeight * 0.02);
        if (fx < -slopX || fy < -slopY || fx > o.FrameWidth + slopX || fy > o.FrameHeight + slopY)
            throw new FormatException($"point {x} {y} is outside the {o.FrameWidth}x{o.FrameHeight} screenshot");
        return new PixelPoint(
            (int)Math.Clamp(Math.Round(fx), 0, Math.Max(0, o.FrameWidth - 1)),
            (int)Math.Clamp(Math.Round(fy), 0, Math.Max(0, o.FrameHeight - 1)));
    }

    private static int SignedNumber(Token t) =>
        t.Kind == TokenKind.Number ? t.Number : throw new FormatException($"'{t.Text}' is not a number");

    private static MouseButton Button(string s) => s.ToLowerInvariant() switch
    {
        "left" => MouseButton.Left,
        "right" => MouseButton.Right,
        "middle" => MouseButton.Middle,
        _ => throw new FormatException($"Unknown mouse button '{s}'"),
    };

    // ---- normalization and tokenizing -------------------------------------------------

    internal static string Normalize(string line)
    {
        var s = line.Trim();
        if (s.StartsWith("```", StringComparison.Ordinal)) return "";
        s = s.Replace('“', '"').Replace('”', '"').Replace('„', '"').Replace('«', '"').Replace('»', '"')
             .Replace('‘', '\'').Replace('’', '\'').Replace(' ', ' ');
        s = BulletRegex().Replace(s, "");
        if (s.Length >= 2 && s[0] == '`' && s[^1] == '`') s = s.Trim('`').Trim();
        // click(10, 20) / click(x=10, y=20)
        var call = CallRegex().Match(s);
        if (call.Success)
        {
            var args = ReplaceOutsideQuotes(call.Groups[2].Value, ',', ' ');
            args = KeywordArgRegex().Replace(args, "");
            s = $"{call.Groups[1].Value} {args}".Trim();
        }
        return s.Trim();
    }

    private static string ReplaceOutsideQuotes(string s, char from, char to)
    {
        var sb = new StringBuilder(s.Length);
        var inQuote = false;
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (c == '"' && (i == 0 || s[i - 1] != '\\')) inQuote = !inQuote;
            sb.Append(!inQuote && c == from ? to : c);
        }
        return sb.ToString();
    }

    private static bool LooksLikeCommand(string text)
    {
        var first = text.Split(' ', 2)[0].ToLowerInvariant();
        return Verbs.Contains(first);
    }

    private static string RestOfLine(string text, int skipTokens)
    {
        var rest = text;
        for (var i = 0; i < skipTokens; i++)
        {
            rest = rest.TrimStart();
            var space = rest.IndexOf(' ');
            rest = space < 0 ? "" : rest[(space + 1)..];
        }
        rest = rest.Trim();
        if (rest.Length >= 2 && rest[0] == '"' && rest[^1] == '"') rest = rest[1..^1];
        return rest;
    }

    internal static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];

    private enum TokenKind { Word, Number, Quoted, Element }

    private sealed record Token(TokenKind Kind, string Text, int Number = 0);

    private static List<Token> Tokenize(string s)
    {
        var tokens = new List<Token>();
        var i = 0;
        while (i < s.Length)
        {
            var c = s[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '"')
            {
                var sb = new StringBuilder();
                i++;
                var closed = false;
                while (i < s.Length)
                {
                    var ch = s[i];
                    if (ch == '\\' && i + 1 < s.Length)
                    {
                        var next = s[i + 1];
                        sb.Append(next switch { 'n' => '\n', 't' => '\t', '"' => '"', '\\' => '\\', _ => next });
                        if (next is not ('n' or 't' or '"' or '\\')) sb.Insert(sb.Length - 1, '\\');
                        i += 2;
                        continue;
                    }
                    if (ch == '"') { closed = true; i++; break; }
                    sb.Append(ch);
                    i++;
                }
                if (!closed) throw new FormatException("A quote is not closed");
                tokens.Add(new Token(TokenKind.Quoted, sb.ToString()));
                continue;
            }
            var start = i;
            while (i < s.Length && !char.IsWhiteSpace(s[i]) && s[i] != '"') i++;
            var word = s[start..i];
            if (word.Length > 1 && word[0] == '#' && int.TryParse(word.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var n))
                tokens.Add(new Token(TokenKind.Element, word, n));
            else if (double.TryParse(word, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var d))
                tokens.Add(new Token(TokenKind.Number, word, (int)Math.Round(d)));
            else
                tokens.Add(new Token(TokenKind.Word, word));
        }
        return tokens;
    }

    [GeneratedRegex(@"^(?:[-*•>]+|\d{1,2}[.)])\s+")]
    private static partial Regex BulletRegex();

    [GeneratedRegex(@"^([a-zA-Z_]+)\s*\((.*)\)\s*;?$")]
    private static partial Regex CallRegex();

    [GeneratedRegex(@"\b[a-z_]+\s*=\s*(?=-?\d)")]
    private static partial Regex KeywordArgRegex();
}
