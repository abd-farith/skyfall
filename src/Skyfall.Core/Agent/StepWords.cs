using Skyfall.Core.Commands;
using Skyfall.Core.Screen;

namespace Skyfall.Core.Agent;

/// <summary>
/// Describes a step in the words a person would use: the control's name rather than its #N
/// number from the model's element list. Falls back to the command's own description.
/// </summary>
public static class StepWords
{
    public static string Describe(Command command, ScreenSnapshot? snapshot)
    {
        var elements = snapshot?.Elements ?? ElementTable.Empty;
        string? Name(int n) => elements[n] is { } e ? Label(e) : null;

        return command switch
        {
            ElementPressCommand ep when Name(ep.Element) is { } name => $"Press {name}",
            FocusCommand f when Name(f.Element) is { } name => $"Go to {name}",
            TypeCommand { Element: { } n } t when Name(n) is { } name => $"Type \"{Short(t.Text)}\" into {name}",
            PointCommand { Element: { } n, Label: var label } when Name(n) is { } name =>
                string.IsNullOrWhiteSpace(label) ? $"Point at {name}" : $"Point at {name}: {label}",
            ClickCommand c when elements.HitTest(c.At) is { } hit && Label(hit) is { } name => $"{Verb(c)} {name}",
            // No coordinates on screen: they mean nothing to you. The spark shows where.
            ClickCommand c => $"{Verb(c)} here",
            MoveCommand => "Move the pointer here",
            DragCommand => "Drag across",
            ElementPressCommand => "Press it",
            FocusCommand => "Go there",
            TypeCommand t => $"Type \"{Short(t.Text)}\"",
            // Commands are shown in plain words; only an approval shows the command itself (AgentRunner).
            RunCommand run => ForRun(run.Script),
            _ => command.Describe(),
        };
    }

    /// <summary>"the “Send” button", or null when the element has no usable name.</summary>
    private static string? Label(ElementInfo e)
    {
        var name = e.Name.Trim();
        if (name.Length == 0) return null;
        if (name.Length > 40) name = name[..40] + "…";
        var kind = e.Role switch
        {
            "button" => " button",
            "link" => " link",
            "edit" or "search" => " field",
            "checkbox" => " checkbox",
            "tab" => " tab",
            "menuitem" => " menu item",
            "listitem" or "treeitem" or "dataitem" => "",
            "combobox" => " list",
            _ => "",
        };
        return $"“{name}”{kind}";
    }

    /// <summary>
    /// What a PowerShell command is doing, in a few plain words ("Creating a folder", "Opening Notepad"), from its
    /// first real step. Never the command itself: that's shown only when it needs your OK.
    /// </summary>
    public static string ForRun(string script)
    {
        foreach (var raw in script.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var statement = System.Text.RegularExpressions.Regex.Replace(raw, @"^\$\w+\s*=\s*", "");
            var words = statement.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) continue;
            var verb = words[0].Trim('(', ')').ToLowerInvariant();
            var lower = statement.ToLowerInvariant();
            var said = verb switch
            {
                "get-childitem" or "gci" or "dir" or "ls" => "Looking through files",
                "get-content" or "gc" or "cat" or "type" or "select-string" or "sls" => "Reading a file",
                "test-path" or "get-item" or "gi" or "resolve-path" or "get-filehash" => "Checking files",
                "new-item" or "ni" when lower.Contains("directory") => "Creating a folder",
                "new-item" or "ni" => "Creating a file",
                "mkdir" or "md" => "Creating a folder",
                "out-file" or "set-content" or "add-content" or "ac" => "Writing a file",
                "copy-item" or "copy" or "cp" or "cpi" => "Copying files",
                "move-item" or "move" or "mv" or "mi" => "Moving files",
                "rename-item" or "ren" or "rni" => "Renaming files",
                "compress-archive" => "Zipping files",
                "expand-archive" => "Unzipping files",
                "remove-item" or "ri" or "rm" or "del" or "erase" or "rmdir" or "rd" => "Deleting files",
                "start-process" or "start" or "saps" or "invoke-item" or "ii" => Opening(words.Skip(1)),
                "invoke-webrequest" or "iwr" or "invoke-restmethod" or "irm" or "curl" or "wget" => "Fetching from the web",
                "get-process" or "gps" or "ps" or "get-service" or "gsv" or "get-ciminstance" or "get-computerinfo" or "systeminfo"
                    or "get-volume" or "get-psdrive" or "gdr" or "get-netipaddress" or "get-netadapter" or "ipconfig" or "get-uptime"
                    or "tasklist" or "get-printer" or "get-appxpackage" or "winver" or "hostname" or "whoami" => "Checking the system",
                "winget" or "choco" or "scoop" or "msiexec" => "Installing software",
                "set-clipboard" or "scb" => "Copying to the clipboard",
                "get-clipboard" => "Reading the clipboard",
                "stop-process" or "kill" or "taskkill" => "Closing a program",
                "get-date" => null, // just a value for what comes next
                _ when verb.StartsWith('$') || verb.StartsWith('[') => null,
                _ => "Working in PowerShell",
            };
            if (said is not null) return said;
        }
        return "Working in PowerShell";
    }

    // "Opening Notepad", "Opening a web page", "Opening a file": the thing, never a path.
    private static string Opening(IEnumerable<string> args)
    {
        var target = args.FirstOrDefault(a => !a.StartsWith('-'))?.Trim('\'', '"') ?? "";
        if (target.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return "Opening a web page";
        if (target.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase)) return "Opening Settings";
        if (target.Length is > 0 and <= 24 && target.All(c => char.IsLetterOrDigit(c) || c is ' ' or '.' or '-')
            && !target.Contains('.')) return $"Opening {char.ToUpperInvariant(target[0])}{target[1..]}";
        return target.Contains('.') && !target.EndsWith('\\') ? "Opening a file" : "Opening a folder";
    }

    private static string Verb(ClickCommand c) => (c.Button, c.Count) switch
    {
        (MouseButton.Right, _) => "Right-click",
        (MouseButton.Middle, _) => "Middle-click",
        (_, 2) => "Double-click",
        (_, 3) => "Triple-click",
        _ => "Click",
    };

    private static string Short(string text)
    {
        var t = text.Replace("\n", "⏎");
        return t.Length > 40 ? t[..40] + "…" : t;
    }
}
