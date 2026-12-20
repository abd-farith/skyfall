namespace Skyfall.Core.Commands;

/// <summary>A point in frame (screenshot) pixels.</summary>
public readonly record struct PixelPoint(int X, int Y)
{
    public override string ToString() => $"{X} {Y}";
}

/// <summary>A rectangle in frame (screenshot) pixels.</summary>
public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public PixelPoint Center => new(X + Width / 2, Y + Height / 2);
    public bool Contains(PixelPoint p) => p.X >= X && p.X < Right && p.Y >= Y && p.Y < Bottom;
    public long Area => (long)Width * Height;
    public override string ToString() => $"{X} {Y} {Width} {Height}";
}

public enum MouseButton { Left, Right, Middle }

public enum TaskOp { Add, Activate, Done }

public enum DrawShape { Circle, Box, Highlight, Arrow, Label, Step, Clear }

/// <summary>
/// One parsed command line. Every command the agent can run is one of these records,
/// whatever produced it (planner, instant command, routine, Live, MCP).
/// </summary>
public abstract record Command
{
    /// <summary>The normalized source line, used in logs, the timeline and feedback.</summary>
    public string Line { get; init; } = "";

    /// <summary>True when the command changes something on the computer (as opposed to looking, talking or waiting).</summary>
    public virtual bool Acts => false;

    /// <summary>A short plain-words description for the timeline.</summary>
    public abstract string Describe();
}

public sealed record MoveCommand(PixelPoint At) : Command
{
    public override bool Acts => true;
    public override string Describe() => $"Move the pointer to {At}";
}

public sealed record ClickCommand(PixelPoint At, MouseButton Button = MouseButton.Left, int Count = 1) : Command
{
    public override bool Acts => true;
    public override string Describe() => (Button, Count) switch
    {
        (MouseButton.Right, _) => $"Right-click at {At}",
        (MouseButton.Middle, _) => $"Middle-click at {At}",
        (_, 2) => $"Double-click at {At}",
        (_, 3) => $"Triple-click at {At}",
        _ => $"Click at {At}",
    };
}

public sealed record DragCommand(PixelPoint From, PixelPoint To) : Command
{
    public override bool Acts => true;
    public override string Describe() => $"Drag from {From} to {To}";
}

/// <summary>Scroll by wheel notches. Positive <paramref name="Dy"/> scrolls down, positive <paramref name="Dx"/> scrolls right.</summary>
public sealed record ScrollCommand(PixelPoint At, int Dx, int Dy) : Command
{
    public override string Describe() => Dy switch
    {
        > 0 => $"Scroll down {Dy}",
        < 0 => $"Scroll up {-Dy}",
        _ => Dx > 0 ? $"Scroll right {Dx}" : $"Scroll left {-Dx}",
    };
}

public sealed record TypeCommand(string Text, int? Element = null) : Command
{
    public override bool Acts => true;
    public override string Describe()
    {
        var shown = Text.Length > 40 ? Text[..40] + "…" : Text;
        shown = shown.Replace("\n", "⏎");
        return Element is { } n ? $"Type \"{shown}\" into #{n}" : $"Type \"{shown}\"";
    }
}

public sealed record PressCommand(KeyChord Chord) : Command
{
    public override bool Acts => true;
    public override string Describe() => $"Press {Chord.Display}";
}

/// <summary>Activate accessibility element #N (button press, link follow, checkbox toggle...).</summary>
public sealed record ElementPressCommand(int Element) : Command
{
    public override bool Acts => true;
    public override string Describe() => $"Press #{Element}";
}

public sealed record FocusCommand(int Element) : Command
{
    public override bool Acts => true;
    public override string Describe() => $"Focus #{Element}";
}

public sealed record HoldKeyCommand(string Key) : Command
{
    public override bool Acts => true;
    public override string Describe() => $"Hold {Key}";
}

public sealed record ReleaseKeyCommand(string Key) : Command
{
    public override bool Acts => true;
    public override string Describe() => $"Release {Key}";
}

public sealed record HoldMouseCommand(MouseButton Button) : Command
{
    public override bool Acts => true;
    public override string Describe() => $"Hold the {Button.ToString().ToLowerInvariant()} mouse button";
}

public sealed record ReleaseMouseCommand(MouseButton Button) : Command
{
    public override bool Acts => true;
    public override string Describe() => $"Release the {Button.ToString().ToLowerInvariant()} mouse button";
}

public sealed record WaitCommand(int Milliseconds) : Command
{
    public override string Describe() => $"Wait {Milliseconds} ms";
}

public sealed record OpenCommand(string Target) : Command
{
    public override bool Acts => true;
    public override string Describe() => $"Open {Target}";
}

/// <summary>Look closer at a region: the next turn receives a sharper crop of it.</summary>
public sealed record ZoomCommand(PixelRect Region) : Command
{
    public override string Describe() => $"Look closer at {Region}";
}

/// <summary>Copy a region of the screen to the clipboard as an image.</summary>
public sealed record CopyRegionCommand(PixelRect Region) : Command
{
    public override bool Acts => true;
    public override string Describe() => "Copy part of the screen as a picture";
}

public sealed record SayCommand(string Text) : Command
{
    public override string Describe() => $"Say \"{Text}\"";
}

/// <summary>Drive mode: run one PowerShell command line and read its output (for computer chores that need no app's screen).</summary>
public sealed record RunCommand(string Script) : Command
{
    public override bool Acts => true;
    public override string Describe() => $"Run: {(Script.Length > 160 ? Script[..160] + "…" : Script)}";
}

public sealed record NoteCommand(string Text) : Command
{
    public override string Describe() => $"Note: {Text}";
}

public sealed record DoneCommand(string Summary) : Command
{
    public override string Describe() => string.IsNullOrWhiteSpace(Summary) ? "Done" : $"Done: {Summary}";
}

public sealed record TaskCommand(TaskOp Op, string Argument) : Command
{
    public override string Describe() => $"Task {Op.ToString().ToLowerInvariant()}: {Argument}";
}

/// <summary>Guide mode: fly the companion to a spot (or element) with an optional label. Never acts.</summary>
public sealed record PointCommand(PixelPoint? At, int? Element, string? Label) : Command
{
    public override string Describe() => Label is { Length: > 0 } l ? $"Point: {l}" : "Point here";
}

/// <summary>Guide mode ink on the overlay. Never acts.</summary>
public sealed record DrawCommand(DrawShape Shape, int[] Numbers, string? Text, string? Color, bool Keep) : Command
{
    public override string Describe() => Shape switch
    {
        DrawShape.Clear => "Clear the drawings",
        DrawShape.Label or DrawShape.Step when Text is { Length: > 0 } => $"Draw {Shape.ToString().ToLowerInvariant()} \"{Text}\"",
        _ => $"Draw a {Shape.ToString().ToLowerInvariant()}",
    };
}
