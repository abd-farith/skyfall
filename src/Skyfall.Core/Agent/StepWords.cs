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
            // The approval card shows the command itself, so you see exactly what would run.
            RunCommand run => $"Run this command: {(run.Script.Length > 600 ? run.Script[..600] + "…" : run.Script)}",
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
