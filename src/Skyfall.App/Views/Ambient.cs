using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Skyfall.App.Controls;
using Skyfall.App.Services;
using Skyfall.Core.Agent;
using Skyfall.Core.Screen;
using Skyfall.Windows.Platform;
using Wpf.Ui.Controls;
using Button = Wpf.Ui.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Skyfall.App.Views;

/// <summary>Places small windows next to a point on screen, inside the monitor's work area, away from a spot to avoid.</summary>
public static class Placement
{
    /// <summary>Puts the window's top-left near <paramref name="anchor"/> (physical pixels), flipping sides to stay on screen.</summary>
    public static void Near(Window window, ScreenPoint anchor, int offsetX = 16, int offsetY = 20, ScreenPoint? avoid = null)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == 0) return;
        window.UpdateLayout();
        var scale = Win32Window.ScaleOfWindow(hwnd);
        var w = (int)Math.Ceiling(window.ActualWidth * scale);
        var h = (int)Math.Ceiling(window.ActualHeight * scale);
        var work = Displays.ForPoint(anchor.X, anchor.Y).WorkArea;

        var x = anchor.X + offsetX;
        var y = anchor.Y + offsetY;
        if (x + w > work.Right) x = anchor.X - offsetX - w;
        if (y + h > work.Bottom) y = anchor.Y - offsetY - h;

        // Keep clear of the spot Skyfall is acting on.
        if (avoid is { } a && a.X >= x - 40 && a.X <= x + w + 40 && a.Y >= y - 40 && a.Y <= y + h + 40)
            y = a.Y > anchor.Y ? a.Y - 60 - h : a.Y + 60;

        x = Math.Clamp(x, work.X + 8, Math.Max(work.X + 8, work.Right - w - 8));
        y = Math.Clamp(y, work.Y + 8, Math.Max(work.Y + 8, work.Bottom - h - 8));
        Win32Window.Place(hwnd, x, y, w, h, topmost: true);
    }

    public static ScreenRect Bounds(Window window) => Win32Window.Bounds(new WindowInteropHelper(window).Handle);
}

/// <summary>
/// The command bar that opens at the pointer when the shortcut is tapped. Type or talk on the
/// first line; the four modes sit on the second, one click (or Tab, or Ctrl+1 to Ctrl+4) away.
/// On Enter it disappears and hands focus straight back to your app.
/// </summary>
public sealed class CommandBar : Window
{
    private readonly Wpf.Ui.Controls.TextBox _input;
    private readonly Button _mic;
    private readonly TextBlock _talkTip;
    private readonly Dictionary<AgentMode, Button> _modes = [];
    private readonly TextBlock _hint;
    private readonly Button _hintAction;
    private readonly Border _hintRow;
    private IReadOnlyList<string> _recall = [];
    private int _recallIndex = -1;
    private Action? _hintHandler;
    private bool _submitting;

    public CommandBar()
    {
        Title = "Skyfall";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        Width = 580;
        SizeToContent = SizeToContent.Height;

        var mark = new System.Windows.Shapes.Path
        {
            Data = (Geometry)Application.Current.FindResource("Sky.Mark"), Width = 14, Height = 14, Stretch = Stretch.Uniform,
            Margin = new Thickness(8, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center,
        };
        mark.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Sky.Accent");

        _input = new Wpf.Ui.Controls.TextBox
        {
            PlaceholderText = "Say or type what you want done…", BorderThickness = new Thickness(0), Background = Brushes.Transparent,
            FontSize = 15, Padding = new Thickness(6, 8, 6, 8), ClearButtonEnabled = false, VerticalContentAlignment = VerticalAlignment.Center,
        };
        System.Windows.Automation.AutomationProperties.SetName(_input, "Tell Skyfall what to do");
        _input.PreviewKeyDown += OnInputKey;

        _mic = new Button { Icon = new SymbolIcon(SymbolRegular.Mic20), Appearance = ControlAppearance.Transparent, Padding = new Thickness(9, 6, 9, 6), Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
        _mic.Click += (_, _) => MicClicked?.Invoke();

        var run = new Button { Icon = new SymbolIcon(SymbolRegular.Send20), Appearance = ControlAppearance.Primary, Padding = new Thickness(10, 6, 10, 6), ToolTip = "Run (Enter)", VerticalAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetName(run, "Run");
        run.Click += (_, _) => Submit();

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(mark);
        Grid.SetColumn(_input, 1);
        row.Children.Add(_input);
        Grid.SetColumn(_mic, 2);
        row.Children.Add(_mic);
        Grid.SetColumn(run, 3);
        row.Children.Add(run);

        // The mode switch: all four modes visible, one click each.
        var modes = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetName(modes, "Mode");
        foreach (var m in Requests.Order)
        {
            var b = new Button
            {
                Content = ModeNames.Of(m), Icon = new SymbolIcon(ModeNames.Icon(m)), FontSize = 12,
                Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 4, 0),
                ToolTip = $"{ModeNames.Explain(m)} ({ModeNames.Shortcut(m)})",
            };
            var mode = m;
            b.Click += (_, _) => ModeChosen?.Invoke(mode);
            _modes[m] = b;
            modes.Children.Add(b);
        }
        _talkTip = new TextBlock { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8, 0, 6, 0) };
        _talkTip.SetResourceReference(StyleProperty, "Type.Caption");
        _talkTip.SetResourceReference(ForegroundProperty, "Sky.Text3");
        var modeRow = new Grid { Margin = new Thickness(4, 6, 0, 0) };
        modeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        modeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        modeRow.Children.Add(modes);
        Grid.SetColumn(_talkTip, 1);
        modeRow.Children.Add(_talkTip);

        _hint = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        _hint.SetResourceReference(StyleProperty, "Type.Caption");
        _hintAction = new Button { Appearance = ControlAppearance.Transparent, Padding = new Thickness(8, 2, 8, 2), FontSize = 12, Margin = new Thickness(8, 0, 0, 0) };
        _hintAction.SetResourceReference(ForegroundProperty, "Sky.AccentText");
        _hintAction.Click += (_, _) => _hintHandler?.Invoke();
        var hintGrid = new Grid { Margin = new Thickness(8, 8, 4, 2) };
        hintGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        hintGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        hintGrid.Children.Add(_hint);
        Grid.SetColumn(_hintAction, 1);
        hintGrid.Children.Add(_hintAction);
        _hintRow = new Border { Child = hintGrid, Visibility = Visibility.Collapsed };

        var panel = new StackPanel();
        panel.Children.Add(row);
        panel.Children.Add(modeRow);
        panel.Children.Add(_hintRow);
        var card = new Border
        {
            CornerRadius = new CornerRadius(14), Padding = new Thickness(8), BorderThickness = new Thickness(1), Margin = new Thickness(14),
            Child = panel,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, ShadowDepth = 6, Direction = 270, Opacity = 0.35 },
        };
        card.SetResourceReference(Border.BackgroundProperty, "Sky.Card");
        card.SetResourceReference(Border.BorderBrushProperty, "Sky.StrokeStrong");
        Content = card;

        SourceInitialized += (_, _) => Win32Window.ExcludeFromCapture(new WindowInteropHelper(this).Handle);
        Deactivated += (_, _) => { if (!_submitting) Hide(); };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Hide();
                e.Handled = true;
                return;
            }
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is >= Key.D1 and <= Key.D4)
            {
                ModeChosen?.Invoke(Requests.Order[e.Key - Key.D1]);
                e.Handled = true;
            }
            // Tab switches mode, except while a hint offers an action: then it moves focus to that button.
            else if (e.Key == Key.Tab && (Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Shift) && _hintAction.Visibility != Visibility.Visible)
            {
                ModeCycled?.Invoke(Keyboard.Modifiers == ModifierKeys.Shift ? -1 : 1);
                e.Handled = true;
            }
        };
        _mic.ToolTip = "Talk instead of typing (or hold the shortcut)";
        System.Windows.Automation.AutomationProperties.SetName(_mic, "Talk");
    }

    /// <summary>The request the user typed.</summary>
    public event Action<string>? Submitted;
    public event Action<AgentMode>? ModeChosen;
    /// <summary>Tab (+1) or Shift+Tab (-1).</summary>
    public event Action<int>? ModeCycled;
    public event Action? MicClicked;

    public void SetMode(AgentMode mode)
    {
        foreach (var (m, b) in _modes)
        {
            var on = m == mode;
            b.Appearance = on ? ControlAppearance.Primary : ControlAppearance.Transparent;
            System.Windows.Automation.AutomationProperties.SetName(b, on ? $"{ModeNames.Of(m)} mode, selected" : $"{ModeNames.Of(m)} mode");
        }
    }

    public void SetTalkShortcut(string display, bool voiceOn) =>
        _talkTip.Text = voiceOn ? $"Hold {display} to talk" : "Tab switches mode";

    public void SetRecall(IReadOnlyList<string> recall) => _recall = recall;

    /// <summary>One line under the input: a problem or tip, with an optional action.</summary>
    public void SetHint(string? text, string? action = null, Action? onAction = null)
    {
        _hint.Text = text ?? "";
        _hintRow.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
        _hintHandler = onAction;
        _hintAction.Content = action;
        _hintAction.Visibility = action is null ? Visibility.Collapsed : Visibility.Visible;
    }

    public void ShowAt(ScreenPoint pointer, string? text = null)
    {
        _submitting = false;
        if (text is not null)
        {
            _input.Text = text;
            _input.CaretIndex = text.Length;
        }
        if (!IsVisible) Show();
        Placement.Near(this, pointer, offsetX: -40, offsetY: 18);
        Activate();
        Win32Window.Activate(new WindowInteropHelper(this).Handle);
        _input.Focus();
        Keyboard.Focus(_input);
    }

    private void OnInputKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None)
        {
            Submit();
            e.Handled = true;
        }
        else if (e.Key == Key.Up && _input.Text.Length == 0 && _recall.Count > 0)
        {
            _recallIndex = _recallIndex <= 0 ? _recall.Count - 1 : _recallIndex - 1;
            _input.Text = _recall[_recallIndex];
            _input.CaretIndex = _input.Text.Length;
            e.Handled = true;
        }
    }

    private void Submit()
    {
        var text = _input.Text.Trim();
        if (text.Length == 0) return;
        _recallIndex = -1;
        _submitting = true;
        Submitted?.Invoke(text);
    }

    /// <summary>Clears and hides after a request was accepted.</summary>
    public void Accept()
    {
        _input.Clear();
        SetHint(null);
        Hide();
        _submitting = false;
    }

    /// <summary>Keeps the bar open (the request couldn't start yet).</summary>
    public void Reject() => _submitting = false;
}
