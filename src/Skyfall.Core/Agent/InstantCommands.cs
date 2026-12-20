using System.Text.RegularExpressions;
using Skyfall.Core.Commands;
using Skyfall.Core.Screen;

namespace Skyfall.Core.Agent;

/// <summary>A request answered without any model: command lines plus a plain description.</summary>
public sealed record InstantMatch(IReadOnlyList<string> Lines, string Description);

public sealed record InstantContext(int FrameWidth, int FrameHeight, PixelPoint? Pointer, AppInfo? App, DateTimeOffset Now);

/// <summary>
/// Everyday requests that run in a few milliseconds with no model call and no key: scrolling,
/// tabs, zoom, single key presses, typing, opening apps and sites, and "again"/"a little more".
/// The lines still go through the same safety gate and mode as anything else.
/// </summary>
public sealed partial class InstantCommands
{
    private static readonly TimeSpan RepeatWindow = TimeSpan.FromSeconds(15);
    private ScrollCommand? _lastScroll;
    private DateTimeOffset _lastScrollAt;

    public InstantMatch? Match(string utterance, InstantContext ctx)
    {
        var text = Clean(utterance);
        if (text.Length == 0) return null;
        var center = ctx.Pointer ?? new PixelPoint(ctx.FrameWidth / 2, ctx.FrameHeight / 2);

        // again / more / a little more — repeat the last scroll.
        if (RepeatRegex().Match(text) is { Success: true } rep)
        {
            if (_lastScroll is null || ctx.Now - _lastScrollAt > RepeatWindow) return null;
            var half = rep.Groups["little"].Success;
            var dy = half ? Math.Sign(_lastScroll.Dy) * Math.Max(1, Math.Abs(_lastScroll.Dy) / 2) : _lastScroll.Dy;
            var dx = half ? Math.Sign(_lastScroll.Dx) * Math.Max(1, Math.Abs(_lastScroll.Dx) / 2) : _lastScroll.Dx;
            return Scroll(new ScrollCommand(center, dx, dy), ctx, half ? "A little more" : "Again");
        }

        if (ScrollRegex().Match(text) is { Success: true } sc)
        {
            var dir = sc.Groups["dir"].Value;
            var amount = sc.Groups["n"].Success ? int.Parse(sc.Groups["n"].Value) * 3
                : sc.Groups["size"].Value switch
                {
                    "a bit" or "a little" or "a little bit" or "slightly" => 2,
                    "a lot" or "way" => 15,
                    _ => 5,
                };
            amount = Math.Clamp(amount, 1, 50);
            var cmd = dir switch
            {
                "down" => new ScrollCommand(center, 0, amount),
                "up" => new ScrollCommand(center, 0, -amount),
                "right" => new ScrollCommand(center, amount, 0),
                _ => new ScrollCommand(center, -amount, 0),
            };
            return Scroll(cmd, ctx, $"Scroll {dir}");
        }

        if (PageRegex().Match(text) is { Success: true } pg)
            return Keys(pg.Groups[1].Value == "down" ? "pagedown" : "pageup", $"Page {pg.Groups[1].Value}");

        switch (text)
        {
            case "scroll to the top" or "go to the top" or "top of the page" or "to the top":
                return Keys("ctrl+home", "Go to the top");
            case "scroll to the bottom" or "go to the bottom" or "bottom of the page" or "to the bottom":
                return Keys("ctrl+end", "Go to the bottom");
            case "next tab" or "switch to the next tab":
                return Keys("ctrl+tab", "Next tab");
            case "previous tab" or "last tab" or "prev tab" or "switch to the previous tab":
                return Keys("ctrl+shift+tab", "Previous tab");
            case "zoom in" or "make it bigger" or "bigger":
                return Keys("ctrl+plus", "Zoom in");
            case "zoom out" or "make it smaller" or "smaller":
                return Keys("ctrl+minus", "Zoom out");
            case "reset zoom" or "actual size":
                return Keys("ctrl+0", "Reset zoom");
            case "undo" or "undo that":
                return Keys("ctrl+z", "Undo");
            case "redo":
                return Keys("ctrl+y", "Redo");
            case "copy" or "copy that":
                return Keys("ctrl+c", "Copy");
            case "paste" or "paste it":
                return Keys("ctrl+v", "Paste");
            case "cut" or "cut that":
                return Keys("ctrl+x", "Cut");
            case "full screen" or "fullscreen" or "go full screen" or "exit full screen":
                return Keys("f11", "Full screen");
            case "select all":
                return Keys("ctrl+a", "Select all");
            case "save" or "save it" or "save this":
                return Keys("ctrl+s", "Save");
            case "escape" or "press escape" or "cancel that":
                return Keys("esc", "Escape");
            case "enter" or "press enter" or "hit enter":
                return Keys("enter", "Enter");
        }

        if (ctx.App?.IsBrowser == true)
        {
            switch (text)
            {
                case "go back" or "back":
                    return Keys("alt+left", "Back");
                case "go forward" or "forward":
                    return Keys("alt+right", "Forward");
                case "reload" or "refresh" or "reload the page" or "refresh the page":
                    return Keys("f5", "Reload");
                case "new tab" or "open a new tab":
                    return Keys("ctrl+t", "New tab");
                case "close tab" or "close this tab":
                    return Keys("ctrl+w", "Close tab");
                case "reopen tab" or "reopen closed tab" or "reopen the closed tab" or "bring back the tab":
                    return Keys("ctrl+shift+t", "Reopen the closed tab");
                case "address bar" or "go to the address bar" or "focus the address bar":
                    return Keys("ctrl+l", "Address bar");
                case "new window" or "open a new window":
                    return Keys("ctrl+n", "New window");
            }
            if (FindRegex().Match(text) is { Success: true } f && f.Groups[1].Value.Split(' ').Length <= 4)
                return new InstantMatch(["press ctrl+f", $"type {Quote(f.Groups[1].Value)}"], $"Find \"{f.Groups[1].Value}\"");
        }

        if (ClickRegex().Match(text) is { Success: true } click && ctx.Pointer is { } p)
        {
            var kind = click.Groups[1].Value;
            var line = kind switch
            {
                "double click" or "double-click" => $"double {p.X} {p.Y}",
                "right click" or "right-click" => $"click {p.X} {p.Y} right",
                _ => $"click {p.X} {p.Y}",
            };
            return new InstantMatch([line], char.ToUpperInvariant(kind[0]) + kind[1..] + " here");
        }

        if (PressRegex().Match(KeepCase(utterance)) is { Success: true } press
            && KeyChord.TryParse(press.Groups[1].Value.Trim().TrimEnd('.', '!'), out var chord))
            return new InstantMatch([$"press {chord}"], $"Press {chord.Display}");

        if (TypeRegex().Match(KeepCase(utterance)) is { Success: true } type)
        {
            var raw = type.Groups[1].Value.Trim();
            string value;
            if (raw.Length >= 2 && raw[0] == '"' && raw[^1] == '"') value = raw[1..^1];
            else if (ReadsLikeTask(raw)) return null;
            else value = raw.TrimEnd('.');
            if (value.Length == 0) return null;
            return new InstantMatch([$"type {Quote(value)}"], $"Type \"{value}\"");
        }

        if (OpenRegex().Match(KeepCase(utterance)) is { Success: true } open)
        {
            var target = open.Groups[1].Value.Trim().TrimEnd('.', '!');
            if (target.Length == 0 || target.Split(' ').Length > 5 || ReadsLikeTask(target)) return null;
            target = Regex.Replace(target, @"^(the|my)\s+", "", RegexOptions.IgnoreCase);
            target = Regex.Replace(target, @"\s+(app|application|folder|program|website|site)$", "", RegexOptions.IgnoreCase);
            if (DomainRegex().IsMatch(target) && !target.Contains("://", StringComparison.Ordinal)) target = "https://" + target;
            return new InstantMatch([$"open {Quote(target)}"], $"Open {target}");
        }

        return null;
    }

    private InstantMatch Scroll(ScrollCommand cmd, InstantContext ctx, string description)
    {
        _lastScroll = cmd;
        _lastScrollAt = ctx.Now;
        return new InstantMatch([$"scroll {cmd.At.X} {cmd.At.Y} {cmd.Dx} {cmd.Dy}"], description);
    }

    private static InstantMatch Keys(string chord, string description) => new([$"press {chord}"], description);

    private static string Quote(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    private static bool ReadsLikeTask(string s) =>
        TaskWordsRegex().IsMatch(s.ToLowerInvariant());

    /// <summary>Strips polite openers ("please", "can you") but keeps the user's capitals and quotes.</summary>
    private static string KeepCase(string s)
    {
        var t = s.Trim();
        var stripped = PoliteRegex().Match(t.ToLowerInvariant());
        return stripped.Success ? t[stripped.Length..].Trim() : t;
    }

    internal static string Clean(string s)
    {
        var t = s.Trim().ToLowerInvariant().TrimEnd('.', '!', '?', ',');
        t = PoliteRegex().Replace(t, "");
        t = TrailingPoliteRegex().Replace(t, "");
        return Regex.Replace(t, @"\s+", " ").Trim();
    }

    [GeneratedRegex(@"^(?:(?<little>a little|a bit|little) more|again|more|keep going|do it again|once more|another one)$")]
    private static partial Regex RepeatRegex();

    [GeneratedRegex(@"^scroll (?<dir>down|up|left|right)(?: (?:(?<n>\d{1,2})(?: times| notches| lines)?|(?<size>a bit|a little bit|a little|slightly|a lot|way)))?$")]
    private static partial Regex ScrollRegex();

    [GeneratedRegex(@"^(?:page|go a page) (down|up)$")]
    private static partial Regex PageRegex();

    [GeneratedRegex(@"^(?:find|search the page for|find on page) (.+)$")]
    private static partial Regex FindRegex();

    [GeneratedRegex(@"^(click|double click|double-click|right click|right-click)(?: (?:here|this|that|it))?$")]
    private static partial Regex ClickRegex();

    [GeneratedRegex(@"^press\s+(.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex PressRegex();

    [GeneratedRegex(@"^type\s+(.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex TypeRegex();

    [GeneratedRegex(@"^(?:open|launch|start|go to)\s+(.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex OpenRegex();

    [GeneratedRegex(@"^[a-z0-9-]+(\.[a-z0-9-]+)*\.(com|org|net|io|dev|ai|app|co|in|uk|de|fr|es|it|nl|edu|gov|me|tv|info|xyz)(/\S*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex DomainRegex();

    [GeneratedRegex(@"\b(and|then|into|in the|on the|field|box|button|after|before|from|with|email|message|search|reply|send|tell|write|my|for)\b")]
    private static partial Regex TaskWordsRegex();

    [GeneratedRegex(@"^(?:hey skyfall,?\s*|skyfall,?\s*|please\s+|can you\s+|could you\s+|would you\s+)+")]
    private static partial Regex PoliteRegex();

    [GeneratedRegex(@"\s*(?:,?\s*please)$")]
    private static partial Regex TrailingPoliteRegex();
}
