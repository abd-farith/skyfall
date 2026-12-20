using System.Windows;
using System.Windows.Controls;
using Skyfall.App.Controls;

namespace Skyfall.Windows.Tests;

/// <summary>Layout checks that need no screen: controls are measured and arranged off-screen.</summary>
public sealed class LayoutTests
{
    private const double Width = 520;

    [Fact]
    public void Long_key_keeps_the_buttons_inside_the_row() => OnSta(() =>
    {
        var (box, save, remove) = KeyControls();
        var row = Ui.FieldRow(box, save, remove);
        Layout(row);
        Assert.True(RightEdge(remove, row) <= Width + 0.5, $"Remove ends at {RightEdge(remove, row):0} px, past the {Width} px row");
        Assert.True(RightEdge(box, row) < Left(save, row), "The key box overlaps the Check and save button");
        Assert.True(box.ActualWidth >= 160, "The key box collapsed");
    });

    [Fact]
    public void A_plain_horizontal_row_would_push_the_buttons_out() => OnSta(() =>
    {
        // The layout the bug came from: proves the test above would have caught it.
        var (box, save, remove) = KeyControls();
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(box);
        row.Children.Add(save);
        row.Children.Add(remove);
        Layout(row);
        Assert.True(RightEdge(remove, row) > Width);
    });

    private static (PasswordBox, Button, Button) KeyControls()
    {
        var box = new PasswordBox { Password = "test-not-a-real-key-" + new string('0', 300) };
        return (box, new Button { Content = "Check and save", Width = 140 }, new Button { Content = "Remove", Width = 80 });
    }

    private static void Layout(FrameworkElement row)
    {
        var host = new Border { Width = Width, Child = row };
        host.Measure(new Size(Width, double.PositiveInfinity));
        host.Arrange(new Rect(0, 0, Width, host.DesiredSize.Height));
        host.UpdateLayout();
    }

    private static double Left(FrameworkElement e, FrameworkElement root) => e.TranslatePoint(new Point(0, 0), root).X;

    private static double RightEdge(FrameworkElement e, FrameworkElement root) => Left(e, root) + e.ActualWidth;

    private static void OnSta(Action test)
    {
        Exception? error = null;
        var t = new Thread(() =>
        {
            try { test(); }
            catch (Exception ex) { error = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (error is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }
}
