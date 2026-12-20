using Skyfall.Core.Commands;

namespace Skyfall.Core.Tests;

public class ParserTests
{
    private static Command Ok(string line, ParseOptions? o = null)
    {
        var r = CommandParser.Parse(line, o);
        Assert.True(r.Outcome == ParseOutcome.Command, $"'{line}' -> {r.Outcome} {r.Error}");
        return r.Command!;
    }

    [Theory]
    [InlineData("click 100 200")]
    [InlineData("- click 100 200")]
    [InlineData("1. click 100 200")]
    [InlineData("`click 100 200`")]
    [InlineData("click(100, 200)")]
    [InlineData("click(x=100, y=200)")]
    [InlineData("CLICK 100 200")]
    public void Click_tolerates_decoration(string line)
    {
        var c = Assert.IsType<ClickCommand>(Ok(line));
        Assert.Equal(new PixelPoint(100, 200), c.At);
        Assert.Equal(MouseButton.Left, c.Button);
    }

    [Fact]
    public void Click_options()
    {
        var c = Assert.IsType<ClickCommand>(Ok("click 5 6 right"));
        Assert.Equal(MouseButton.Right, c.Button);
        Assert.Equal(2, Assert.IsType<ClickCommand>(Ok("click 5 6 x2")).Count);
        Assert.Equal(2, Assert.IsType<ClickCommand>(Ok("double 5 6")).Count);
        Assert.Equal(2, Assert.IsType<ClickCommand>(Ok("double click 5 6")).Count);
        Assert.Equal(MouseButton.Right, Assert.IsType<ClickCommand>(Ok("right click 5 6")).Button);
    }

    [Fact]
    public void Element_commands()
    {
        Assert.Equal(7, Assert.IsType<ElementPressCommand>(Ok("press #7")).Element);
        Assert.Equal(7, Assert.IsType<ElementPressCommand>(Ok("click #7")).Element);
        var t = Assert.IsType<TypeCommand>(Ok("type #3 \"hello world\""));
        Assert.Equal(3, t.Element);
        Assert.Equal("hello world", t.Text);
        Assert.Equal(4, Assert.IsType<FocusCommand>(Ok("focus #4")).Element);
    }

    [Fact]
    public void Type_handles_quotes_and_escapes()
    {
        Assert.Equal("say \"hi\"", Assert.IsType<TypeCommand>(Ok("type \"say \\\"hi\\\"\"")).Text);
        Assert.Equal("a\nb", Assert.IsType<TypeCommand>(Ok("type \"a\\nb\"")).Text);
        Assert.Equal("smart quotes", Assert.IsType<TypeCommand>(Ok("type “smart quotes”")).Text);
        Assert.Equal(@"C:\Users", Assert.IsType<TypeCommand>(Ok(@"type ""C:\\Users""")).Text);
    }

    [Fact]
    public void Unclosed_quote_is_invalid()
    {
        Assert.Equal(ParseOutcome.Invalid, CommandParser.Parse("type \"oops").Outcome);
    }

    [Theory]
    [InlineData("press ctrl+t", "ctrl+t")]
    [InlineData("press Ctrl + Shift + T", "ctrl+shift+t")]
    [InlineData("press cmd+w", "ctrl+w")]
    [InlineData("press Return", "enter")]
    [InlineData("press ctrl++", "ctrl+plus")]
    [InlineData("press ctrl+-", "ctrl+minus")]
    [InlineData("press shift+ctrl+tab", "ctrl+shift+tab")]
    [InlineData("press win", "win")]
    [InlineData("press F5", "f5")]
    public void Press_normalizes_keys(string line, string chord)
    {
        Assert.Equal(chord, Assert.IsType<PressCommand>(Ok(line)).Chord.ToString());
    }

    [Theory]
    [InlineData("I'll click the save button now.")]
    [InlineData("Let me open the menu.")]
    [InlineData("Press the button that says OK to continue")]
    [InlineData("Right, the dialog is open.")]
    [InlineData("```")]
    [InlineData("")]
    public void Prose_is_ignored(string line)
    {
        Assert.Equal(ParseOutcome.Ignored, CommandParser.Parse(line).Outcome);
    }

    [Theory]
    [InlineData("click 100")]
    [InlineData("drag 1 2 3")]
    [InlineData("press ctrl+nonsense")]
    [InlineData("focus 3")]
    public void Malformed_commands_are_invalid(string line)
    {
        Assert.Equal(ParseOutcome.Invalid, CommandParser.Parse(line).Outcome);
    }

    [Fact]
    public void Points_outside_the_frame_are_refused()
    {
        var o = new ParseOptions(1000, 500);
        Assert.Equal(ParseOutcome.Invalid, CommandParser.Parse("click 2000 100", o).Outcome);
        // A small overshoot is clamped, not refused.
        Assert.Equal(new PixelPoint(999, 100), Assert.IsType<ClickCommand>(Ok("click 1005 100", o)).At);
    }

    [Fact]
    public void Grid_coordinates_are_scaled()
    {
        var o = new ParseOptions(1920, 1080, CoordinateSpace.Grid1000);
        Assert.Equal(new PixelPoint(960, 540), Assert.IsType<ClickCommand>(Ok("click 500 500", o)).At);
        var box = Assert.IsType<DrawCommand>(Ok("box 0 0 500 500", o));
        Assert.Equal([0, 0, 960, 540], box.Numbers);
    }

    [Fact]
    public void Scroll_forms()
    {
        var s = Assert.IsType<ScrollCommand>(Ok("scroll 10 20 0 5"));
        Assert.Equal((0, 5), (s.Dx, s.Dy));
        var d = Assert.IsType<ScrollCommand>(Ok("scroll down 3"));
        Assert.Equal(3, d.Dy);
        Assert.Equal(ParseOutcome.Invalid, CommandParser.Parse("scroll 1 2 0 0").Outcome);
    }

    [Fact]
    public void Talking_and_task_commands()
    {
        Assert.Equal("Hello", Assert.IsType<SayCommand>(Ok("say \"Hello\"")).Text);
        Assert.Equal("all set", Assert.IsType<DoneCommand>(Ok("done \"all set\"")).Summary);
        Assert.Equal("", Assert.IsType<DoneCommand>(Ok("done")).Summary);
        Assert.Equal(1500, Assert.IsType<WaitCommand>(Ok("wait 1500")).Milliseconds);
        Assert.Equal(CommandParser.MaxWaitMs, Assert.IsType<WaitCommand>(Ok("wait 99999")).Milliseconds);
        Assert.Equal(2000, Assert.IsType<WaitCommand>(Ok("wait 2 seconds")).Milliseconds);
        Assert.Equal("Notepad", Assert.IsType<OpenCommand>(Ok("open \"Notepad\"")).Target);
        Assert.Equal("https://example.com", Assert.IsType<OpenCommand>(Ok("open https://example.com")).Target);
    }

    [Fact]
    public void Draw_commands()
    {
        var c = Assert.IsType<DrawCommand>(Ok("circle 100 100 30 color=red keep"));
        Assert.Equal(DrawShape.Circle, c.Shape);
        Assert.Equal("red", c.Color);
        Assert.True(c.Keep);
        var s = Assert.IsType<DrawCommand>(Ok("step 2 50 60"));
        Assert.Equal([2, 50, 60], s.Numbers);
        Assert.Equal(ParseOutcome.Invalid, CommandParser.Parse("arrow 5 5 5 5").Outcome);
        Assert.Equal("Save", Assert.IsType<PointCommand>(Ok("point #3 \"Save\"")).Label);
    }

    [Fact]
    public void Line_splitter_streams_whole_lines()
    {
        var s = new LineSplitter();
        Assert.Empty(s.Push("click 1"));
        Assert.Equal(["click 1 2"], s.Push(" 2\npre"));
        Assert.Equal(["press enter"], s.Push("ss enter\n"));
        Assert.Empty(s.Push("```\n"));
        s.Push("type \"cut");
        Assert.Equal(["type \"cut"], s.Flush());
        s.Push("type \"cut");
        Assert.Empty(s.Flush(truncated: true));
    }

    [Theory]
    [InlineData("ctrl+t", true)]
    [InlineData("hyper+t", false)]
    [InlineData("ctrl+a+b", false)]
    public void KeyChord_parsing(string spec, bool ok)
    {
        Assert.Equal(ok, KeyChord.TryParse(spec, out _));
    }
}
