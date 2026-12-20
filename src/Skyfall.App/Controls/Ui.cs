using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Wpf.Ui.Controls;
using Button = Wpf.Ui.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;

namespace Skyfall.App.Controls;

/// <summary>Small builders so settings, history and onboarding share one look.</summary>
public static class Ui
{
    /// <summary>Page title (Title, 28) or, with <paramref name="sub"/>, a subtitle (20).</summary>
    public static TextBlock Title(string text, bool sub = false)
    {
        var t = new TextBlock { Text = text, Margin = new Thickness(0, 0, 0, 8) };
        t.SetResourceReference(FrameworkElement.StyleProperty, sub ? "Type.Subtitle" : "Type.Title");
        return t;
    }

    public static TextBlock Text(string text, bool strong = false)
    {
        var t = new TextBlock { Text = text };
        t.SetResourceReference(FrameworkElement.StyleProperty, strong ? "Type.BodyStrong" : "Type.Body");
        return t;
    }

    /// <summary>Repaint this window when Windows switches between light and dark.</summary>
    public static void FollowTheme(Window window)
    {
        if (Environment.GetEnvironmentVariable("SKYFALL_THEME") is { Length: > 0 }) return; // a forced theme stays put
        window.SourceInitialized += (_, _) => Wpf.Ui.Appearance.SystemThemeWatcher.Watch(window, WindowBackdropType.None, updateAccents: false);
    }

    public static TextBlock Caption(string text)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        t.SetResourceReference(FrameworkElement.StyleProperty, "Caption");
        return t;
    }

    public static TextBlock Section(string text)
    {
        var t = new TextBlock { Text = text };
        t.SetResourceReference(FrameworkElement.StyleProperty, "SectionTitle");
        return t;
    }

    public static Border Card(params UIElement[] children)
    {
        var panel = new StackPanel();
        foreach (var c in children) panel.Children.Add(c);
        var b = new Border { Child = panel, Margin = new Thickness(0, 0, 0, 8) };
        b.SetResourceReference(FrameworkElement.StyleProperty, "Card");
        return b;
    }

    /// <summary>A settings row: title and explanation on the left, the control on the right.</summary>
    public static Border Row(string title, string? description, FrameworkElement control)
    {
        var grid = new Grid();
        // The title always keeps room; the control column can't squeeze it into a sliver.
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 220 });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MaxWidth = 420 });
        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        left.Children.Add(Text(title));
        if (description is not null) left.Children.Add(Caption(description));
        grid.Children.Add(left);
        control.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(control, 1);
        grid.Children.Add(control);
        return Card(grid);
    }

    public static Button Button(string text, Action onClick, ControlAppearance appearance = ControlAppearance.Secondary, SymbolRegular? icon = null)
    {
        var b = new Button { Content = text, Appearance = appearance, Margin = new Thickness(0, 0, 6, 0) };
        if (icon is { } i) b.Icon = new SymbolIcon(i);
        b.Click += (_, _) => onClick();
        return b;
    }

    public static ToggleSwitch Toggle(bool on, Action<bool> changed)
    {
        var t = new ToggleSwitch { IsChecked = on };
        t.Checked += (_, _) => changed(true);
        t.Unchecked += (_, _) => changed(false);
        return t;
    }

    public static ComboBox Combo<T>(IEnumerable<(string Label, T Value)> items, T selected, Action<T> changed, double width = 220)
    {
        var c = new ComboBox { Width = width };
        foreach (var (label, value) in items)
        {
            var item = new ComboBoxItem { Content = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis }, Tag = value, ToolTip = label };
            System.Windows.Automation.AutomationProperties.SetName(item, label);
            c.Items.Add(item);
            if (EqualityComparer<T>.Default.Equals(value, selected)) c.SelectedItem = item;
        }
        c.SelectionChanged += (_, _) =>
        {
            if (c.SelectedItem is ComboBoxItem { Tag: T v }) changed(v);
        };
        return c;
    }

    public static TextBox Input(string text, double width = 260, string? tooltip = null) =>
        new() { Text = text, MinWidth = width, ToolTip = tooltip, Padding = new Thickness(6, 4, 6, 4) };

    public static StackPanel Horizontal(params UIElement[] children)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var c in children) p.Children.Add(c);
        return p;
    }

    /// <summary>
    /// A text or key box that fills the remaining width, with buttons kept at their own size on the
    /// right. Unlike a horizontal StackPanel, the box never grows with long input and pushes the
    /// buttons out of view.
    /// </summary>
    public static Grid FieldRow(FrameworkElement field, params FrameworkElement[] buttons)
    {
        var grid = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 160 });
        field.HorizontalAlignment = HorizontalAlignment.Stretch;
        field.VerticalAlignment = VerticalAlignment.Center;
        field.Margin = new Thickness(0, 0, 8, 0);
        grid.Children.Add(field);
        for (var i = 0; i < buttons.Length; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            buttons[i].VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(buttons[i], i + 1);
            grid.Children.Add(buttons[i]);
        }
        return grid;
    }

    public static StackPanel Vertical(params UIElement[] children)
    {
        var p = new StackPanel();
        foreach (var c in children) p.Children.Add(c);
        return p;
    }

    public static Brush Tone(string tone) =>
        Application.Current.TryFindResource($"Tone.{tone}") as Brush ?? Brushes.Gray;

    /// <summary>The icon that carries a tone's meaning, so status is never colour alone.</summary>
    public static SymbolRegular ToneIcon(string tone) => tone switch
    {
        "Good" => SymbolRegular.CheckmarkCircle16,
        "Warn" => SymbolRegular.Warning16,
        "Bad" => SymbolRegular.ErrorCircle16,
        "Info" => SymbolRegular.Info16,
        "Accent" => SymbolRegular.Sparkle16,
        _ => SymbolRegular.Circle16,
    };

    /// <summary>A status line: a meaningful icon in the tone's colour, then the text.</summary>
    public static Grid Status(string text, string tone)
    {
        var g = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var icon = new SymbolIcon(ToneIcon(tone)) { FontSize = 16, Margin = new Thickness(0, 2, 10, 0), VerticalAlignment = VerticalAlignment.Top };
        icon.SetResourceReference(Control.ForegroundProperty, $"Tone.{tone}");
        g.Children.Add(icon);
        var t = Text(text);
        Grid.SetColumn(t, 1);
        g.Children.Add(t);
        return g;
    }
}
