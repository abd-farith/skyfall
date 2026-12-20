using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Skyfall.App.Controls;
using Skyfall.Core.Agent;
using Skyfall.Core.Commands;
using Skyfall.Core.Screen;
using Frame = Skyfall.Core.Screen.Frame;
using Skyfall.Windows.Platform;

namespace Skyfall.App.Views;

/// <summary>
/// Guide-mode ink: circles, boxes, highlights, arrows, labels and numbered steps drawn over one
/// monitor. Click-through and never captured. Drawings stay while you read (cleared by Esc or the next request, or after two minutes).
/// </summary>
public sealed class InkWindow : Window
{
    private readonly Canvas _canvas = new();
    private readonly Displays.Display _display;
    private double _scale = 1;

    public InkWindow(Displays.Display display)
    {
        _display = display;
        Title = "Skyfall drawings";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = false;
        IsHitTestVisible = false;
        Content = _canvas;
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Win32Window.MakeOverlay(hwnd);
            Win32Window.ExcludeFromCapture(hwnd);
            Place();
        };
    }

    public Displays.Display Display => _display;

    private void Place()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var b = _display.Bounds;
        Win32Window.Place(hwnd, b.X, b.Y, b.Width, b.Height, topmost: true);
        _scale = Win32Window.ScaleOfWindow(hwnd);
    }

    private Point Local(ScreenPoint p) => new((p.X - _display.Bounds.X) / _scale, (p.Y - _display.Bounds.Y) / _scale);

    private double Len(int framePixels, Frame f) => framePixels * (double)f.Region.Width / f.Width / _scale;

    private readonly List<Point> _stepSpots = [];

    public void Clear()
    {
        _stepSpots.Clear();
        _typing?.Stop();
        _answer = null;
        _canvas.Children.Clear();
    }

    private Border? _answer;
    private DispatcherTimer? _typing;

    /// <summary>True when something is drawn that an answer can be written under.</summary>
    public bool HasDrawings => Occupied().Count > 0;

    /// <summary>
    /// Types the answer out letter by letter in a night-sky card (the companion's style) just below the
    /// latest drawing, or above it when there's no room below. It goes
    /// with the drawings (Esc, the next request, scrolling) or after <paramref name="stay"/>.
    /// Returns false when nothing is drawn to write under.
    /// </summary>
    public bool WriteBelowLatest(string text, TimeSpan stay)
    {
        var latest = _canvas.Children.OfType<UIElement>().LastOrDefault(c => !ReferenceEquals(c, _answer) && c is Visual && c.Opacity > 0.05);
        if (latest is not Visual v) return false;
        var local = VisualTreeHelper.GetDescendantBounds(v);
        if (local.IsEmpty) return false;
        var r = v.TransformToAncestor(_canvas).TransformBounds(local);

        _typing?.Stop();
        if (_answer is not null) _canvas.Children.Remove(_answer);
        var block = new TextBlock
        {
            FontSize = 14, LineHeight = 20, TextWrapping = TextWrapping.Wrap, MaxWidth = 400,
            Foreground = new SolidColorBrush(ThemeTokens.Night.Text),
        };
        var star = ThemeTokens.Night.Starlight;
        var dot = new Ellipse { Width = 7, Height = 7, Fill = new SolidColorBrush(star), Margin = new Thickness(0, 7, 9, 0), VerticalAlignment = VerticalAlignment.Top };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(dot);
        row.Children.Add(block);
        var card = new Border
        {
            CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 8, 14, 9), BorderThickness = new Thickness(1),
            Background = new SolidColorBrush(ThemeTokens.Night.Surface),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, star.R, star.G, star.B)),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 14, ShadowDepth = 3, Direction = 270, Opacity = 0.35 },
            Child = row,
        };
        _answer = card;

        // Where it goes: measured with the whole text so the card doesn't grow or jump as it types.
        block.Text = text;
        card.Measure(new Size(460, double.PositiveInfinity));
        var w = card.DesiredSize.Width;
        var h = card.DesiredSize.Height;
        card.Width = w;
        card.Height = h;
        var width = _display.Bounds.Width / _scale;
        var height = _display.Bounds.Height / _scale;
        var x = Math.Clamp(r.Left, 12, Math.Max(12, width - w - 12));
        var y = r.Bottom + 12;
        if (y + h > height - 12) y = Math.Max(12, r.Top - 12 - h);
        Canvas.SetLeft(card, x);
        Canvas.SetTop(card, y);
        block.Text = "";
        _canvas.Children.Add(card);

        var started = DateTime.UtcNow;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _typing = timer;
        timer.Tick += (_, _) =>
        {
            var elapsed = DateTime.UtcNow - started;
            var chars = (int)Math.Min(text.Length, elapsed.TotalSeconds * 70 + 1);
            if (block.Text.Length != chars) block.Text = text[..chars];
            if (elapsed > stay && ReferenceEquals(_answer, card))
            {
                timer.Stop();
                _canvas.Children.Remove(card);
                _answer = null;
            }
            else if (!ReferenceEquals(_answer, card)) timer.Stop();
        };
        timer.Start();
        return true;
    }

    /// <summary>The screen areas (physical pixels) the current drawings cover, so the companion's card can keep clear of them.</summary>
    /// <param name="withAnswer">Count the answer card written under a drawing too (for the other surfaces to keep clear of it).</param>
    public List<Rect> Occupied(bool withAnswer = false)
    {
        var list = new List<Rect>();
        if (!IsVisible) return list;
        foreach (UIElement child in _canvas.Children)
        {
            if (child is not Visual v || child.Opacity < 0.05 || (!withAnswer && ReferenceEquals(child, _answer))) continue;
            var local = VisualTreeHelper.GetDescendantBounds(v);
            if (local.IsEmpty) continue;
            var r = v.TransformToAncestor(_canvas).TransformBounds(local);
            list.Add(new Rect(_display.Bounds.X + r.X * _scale, _display.Bounds.Y + r.Y * _scale, r.Width * _scale, r.Height * _scale));
        }
        return list;
    }

    private bool _suspended;

    /// <summary>Out of sight while you work in another app; the drawings are kept for when you come back.</summary>
    public bool Suspended
    {
        get => _suspended;
        set
        {
            _suspended = value;
            if (value) Hide();
            else if (_canvas.Children.Count > 0) Show();
        }
    }

    public void Draw(Command ink, Frame frame, ElementTable elements)
    {
        if (!IsVisible && !_suspended) Show();
        Place();
        var color = ColorFor(ink is DrawCommand d ? d.Color : null);
        var brush = new SolidColorBrush(color);
        var keep = ink is DrawCommand { Keep: true };
        UIElement? shape = null;

        switch (ink)
        {
            case PointCommand point:
            {
                PixelPoint? at = point.At ?? (point.Element is { } n ? elements[n]?.Bounds.Center : null);
                if (at is null) return;
                var c = Local(frame.ToScreen(at.Value));
                var group = new Canvas();
                var ring = new Ellipse { Width = 34, Height = 34, Stroke = brush, StrokeThickness = 3 };
                Canvas.SetLeft(ring, c.X - 17);
                Canvas.SetTop(ring, c.Y - 17);
                group.Children.Add(ring);
                if (point.Label is { Length: > 0 } label) group.Children.Add(Pill(label, c.X + 22, c.Y - 14, color));
                if (point.Element is { } en && elements[en] is { } el)
                {
                    var r = frame.ToScreen(el.Bounds);
                    var tl = Local(new ScreenPoint(r.X, r.Y));
                    var box = new Rectangle { Width = r.Width / _scale + 8, Height = r.Height / _scale + 8, Stroke = brush, StrokeThickness = 2, RadiusX = 6, RadiusY = 6 };
                    Canvas.SetLeft(box, tl.X - 4);
                    Canvas.SetTop(box, tl.Y - 4);
                    group.Children.Add(box);
                }
                shape = group;
                break;
            }
            case DrawCommand { Shape: DrawShape.Clear }:
                Clear();
                return;
            case DrawCommand { Shape: DrawShape.Circle } dc:
            {
                var c = Local(frame.ToScreen(new PixelPoint(dc.Numbers[0], dc.Numbers[1])));
                var r = Len(dc.Numbers[2], frame);
                var e = new Ellipse { Width = r * 2, Height = r * 2, Stroke = brush, StrokeThickness = 3.5 };
                Canvas.SetLeft(e, c.X - r);
                Canvas.SetTop(e, c.Y - r);
                shape = e;
                break;
            }
            case DrawCommand { Shape: DrawShape.Box or DrawShape.Highlight } dc:
            {
                var tl = Local(frame.ToScreen(new PixelPoint(dc.Numbers[0], dc.Numbers[1])));
                var rect = new Rectangle
                {
                    Width = Len(dc.Numbers[2], frame), Height = Len(dc.Numbers[3], frame), RadiusX = 6, RadiusY = 6,
                    Stroke = brush, StrokeThickness = dc.Shape == DrawShape.Box ? 3 : 0,
                    Fill = dc.Shape == DrawShape.Highlight ? new SolidColorBrush(Color.FromArgb(70, color.R, color.G, color.B)) : null,
                };
                Canvas.SetLeft(rect, tl.X);
                Canvas.SetTop(rect, tl.Y);
                shape = rect;
                if (dc.Text is { Length: > 0 } t)
                {
                    var g = new Canvas();
                    g.Children.Add(rect);
                    g.Children.Add(Pill(t, tl.X, tl.Y - 30, color));
                    shape = g;
                }
                break;
            }
            case DrawCommand { Shape: DrawShape.Arrow } dc:
            {
                var a = Local(frame.ToScreen(new PixelPoint(dc.Numbers[0], dc.Numbers[1])));
                var b = Local(frame.ToScreen(new PixelPoint(dc.Numbers[2], dc.Numbers[3])));
                var angle = Math.Atan2(b.Y - a.Y, b.X - a.X);
                const double head = 16;
                var p1 = new Point(b.X - head * Math.Cos(angle - 0.45), b.Y - head * Math.Sin(angle - 0.45));
                var p2 = new Point(b.X - head * Math.Cos(angle + 0.45), b.Y - head * Math.Sin(angle + 0.45));
                var geo = new PathGeometry([
                    new PathFigure(a, [new LineSegment(b, true)], false),
                    new PathFigure(p1, [new LineSegment(b, true), new LineSegment(p2, true)], false),
                ]);
                shape = new System.Windows.Shapes.Path { Data = geo, Stroke = brush, StrokeThickness = 4, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round };
                break;
            }
            case DrawCommand { Shape: DrawShape.Label } dc:
            {
                var at = Local(frame.ToScreen(new PixelPoint(dc.Numbers[0], dc.Numbers[1])));
                shape = Pill(dc.Text ?? "", at.X, at.Y, color);
                break;
            }
            case DrawCommand { Shape: DrawShape.Step } dc:
            {
                var at = Local(frame.ToScreen(new PixelPoint(dc.Numbers[1], dc.Numbers[2])));
                // Two steps at the same spot (click a line, then format it) sit side by side, not on top of each other.
                while (_stepSpots.Any(p => Math.Abs(p.X - at.X) < 26 && Math.Abs(p.Y - at.Y) < 26)) at = new Point(at.X + 30, at.Y);
                _stepSpots.Add(at);
                var g = new Grid { Width = 28, Height = 28 };
                g.Children.Add(new Ellipse { Fill = brush, Stroke = Brushes.White, StrokeThickness = 2 });
                g.Children.Add(new TextBlock { Text = dc.Numbers[0].ToString(), Foreground = Brushes.White, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
                Canvas.SetLeft(g, at.X - 14);
                Canvas.SetTop(g, at.Y - 14);
                shape = g;
                if (dc.Text is { Length: > 0 } t)
                {
                    var c = new Canvas();
                    c.Children.Add(g);
                    c.Children.Add(Pill(t, at.X + 20, at.Y - 13, color));
                    shape = c;
                }
                break;
            }
        }
        if (shape is null) return;
        shape.Opacity = 0;
        _canvas.Children.Add(shape);
        shape.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
        if (!keep)
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(2) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(400));
                fade.Completed += (_, _) => _canvas.Children.Remove(shape);
                shape.BeginAnimation(OpacityProperty, fade);
            };
            timer.Start();
        }
    }

    /// <summary>The Skyfall star mark, drawn as a vector so it matches the app's icon at any size.</summary>
    public static System.Windows.Shapes.Path Mark(Color color, double size) => new()
    {
        Data = (Geometry)Application.Current.FindResource("Sky.Mark"),
        Fill = new SolidColorBrush(color),
        Width = size,
        Height = size,
        Stretch = Stretch.Uniform,
        Margin = new Thickness(0, 0, 7, 0),
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>Every drawn word carries the Skyfall mark, so it can't pass for Windows' own UI.</summary>
    private static Border Pill(string text, double x, double y, Color color)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(Mark(color, 11));
        panel.Children.Add(new TextBlock { Text = text.Length > 120 ? text[..120] : text, Foreground = new SolidColorBrush(ThemeTokens.Night.Text), FontSize = 13, TextWrapping = TextWrapping.Wrap, MaxWidth = 280 });
        var b = new Border
        {
            Background = new SolidColorBrush(ThemeTokens.Night.Surface),
            BorderBrush = new SolidColorBrush(color),
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(10, 5, 10, 5),
            Child = panel,
        };
        Canvas.SetLeft(b, x);
        Canvas.SetTop(b, y);
        return b;
    }

    private static Color ColorFor(string? name) => name?.ToLowerInvariant() switch
    {
        "red" => Color.FromRgb(239, 68, 68),
        "green" => Color.FromRgb(34, 197, 94),
        "yellow" or "amber" => Color.FromRgb(245, 158, 11),
        "blue" => Color.FromRgb(59, 130, 246),
        "purple" or "violet" => Color.FromRgb(168, 85, 247),
        "orange" => Color.FromRgb(249, 115, 22),
        "pink" => Color.FromRgb(236, 72, 153),
        "white" => Colors.White,
        { Length: 7 } hex when hex[0] == '#' && TryHex(hex, out var c) => c,
        _ => ThemeTokens.Night.Starlight,
    };

    private static bool TryHex(string hex, out Color c)
    {
        try
        {
            c = (Color)ColorConverter.ConvertFromString(hex);
            c.A = 255; // never invisible
            return true;
        }
        catch
        {
            c = default;
            return false;
        }
    }
}

/// <summary>
/// The approval pill, next to where the step will happen. Two kinds:
/// <list type="bullet">
/// <item>Go-ahead (ordinary risky steps): "Press “Search” in 8 s · Cancel · Now". The step goes ahead when the
/// countdown ends unless you cancel.</item>
/// <item>Critical (sending, deleting, paying, signing in, closing, passwords, risky commands): "Press “Send”? ·
/// Allow · Don't allow". It never goes ahead by itself; the end of its countdown means no.</item>
/// </list>
/// Hovering pauses either countdown. Esc (wired by the shell) means Cancel. It never takes focus, there is no
/// Enter shortcut, and clicks in the first half second are ignored so a stray click can't approve.
/// </summary>
public sealed class ConfirmWindow : Window
{
    private static readonly TimeSpan StrayClickGuard = TimeSpan.FromMilliseconds(500);
    // A critical pill only shows its clock near the end, so it reads as a question, not a race.
    private const int CriticalClockShownBelow = 15;

    private readonly TaskCompletionSource<bool> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly DispatcherTimer _timer;
    private readonly DateTime _shownAt = DateTime.UtcNow;
    private readonly System.Diagnostics.Stopwatch _clock = new();
    private readonly ApprovalCountdown _countdown;
    private readonly TextBlock _clockText;
    private readonly ScreenPoint? _target;

    private readonly Func<IReadOnlyList<Rect>>? _avoid;

    public ConfirmWindow(ConfirmRequest request, Func<IReadOnlyList<Rect>>? avoid = null)
    {
        _avoid = avoid;
        Title = "Skyfall asks";
        _target = request.Target;
        _countdown = new ApprovalCountdown(request.Countdown, request.ProceedOnTimeout);
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = false;
        Focusable = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;

        _clockText = new TextBlock { Foreground = new SolidColorBrush(ThemeTokens.Night.TextMuted), FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        Content = request.ProceedOnTimeout ? GoAheadPill(request) : CriticalPill(request);
        UpdateClock();

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _timer.Tick += (_, _) =>
        {
            var elapsed = _clock.Elapsed;
            _clock.Restart();
            var answer = _countdown.Tick(elapsed, IsMouseOver);
            UpdateClock();
            if (answer != ApprovalAnswer.Pending) Finish(answer == ApprovalAnswer.Yes);
        };
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Win32Window.MakeNoActivate(hwnd);
            Win32Window.ExcludeFromCapture(hwnd);
        };
        Loaded += (_, _) => Position();
        Closed += (_, _) =>
        {
            _timer.Stop();
            _result.TrySetResult(false); // closed without an answer: no
        };
    }

    public Task<bool> Result => _result.Task;

    public bool ProceedOnTimeout => _countdown.ProceedOnTimeout;

    public void Start()
    {
        Show();
        _clock.Start();
        _timer.Start();
    }

    /// <summary>The user's answer. A yes in the first half second is ignored; a no always counts.</summary>
    public void Answer(bool yes)
    {
        if (yes && DateTime.UtcNow - _shownAt < StrayClickGuard) return;
        Finish(_countdown.Decide(yes) == ApprovalAnswer.Yes);
    }

    /// <summary>Esc, Stop, or the task going away: always no, whichever kind of pill this is.</summary>
    public void Cancel() => Answer(false);

    private void Finish(bool yes)
    {
        _result.TrySetResult(yes);
        Close();
    }

    private void UpdateClock()
    {
        var s = _countdown.SecondsLeft;
        if (_countdown.ProceedOnTimeout)
            _clockText.Text = _countdown.Paused ? "paused" : $"in {s} s";
        else
            _clockText.Text = _countdown.Paused ? "Paused while you decide"
                : s <= CriticalClockShownBelow ? $"No in {s} s" : "";
        _clockText.Visibility = _clockText.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    // "Press “Search” in 8 s · Cancel · Now", one line. Why it's asking is on hover.
    private UIElement GoAheadPill(ConfirmRequest request)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(InkWindow.Mark(ThemeTokens.Night.Starlight, 11));
        row.Children.Add(new TextBlock
        {
            Text = request.Summary,
            Foreground = new SolidColorBrush(ThemeTokens.Night.Text),
            FontSize = 14,
            MaxWidth = 320,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
        });
        _clockText.Margin = new Thickness(0, 0, 12, 0);
        _clockText.MinWidth = 34;
        row.Children.Add(_clockText);
        var cancel = MakeButton("Cancel", Colors.Transparent, ThemeTokens.Night.Text, ThemeTokens.Night.Stroke);
        var now = MakeButton("Now", ThemeTokens.Night.Starlight, ThemeTokens.Night.OnStarlight, null);
        cancel.Click += (_, _) => Answer(false);
        now.Click += (_, _) => Answer(true);
        row.Children.Add(cancel);
        row.Children.Add(now);
        return PillBorder(row, ThemeTokens.Night.Stroke, new Thickness(14, 6, 6, 6), request.Reason);
    }

    // "Press “Send”? · Allow · Don't allow", with the reason underneath. Wraps, so a command is shown in full.
    private UIElement CriticalPill(ConfirmRequest request)
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
        text.Children.Add(new TextBlock
        {
            Text = Question(request.Summary),
            Foreground = new SolidColorBrush(ThemeTokens.Night.Text),
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 420,
        });
        var detail = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
        detail.Children.Add(new TextBlock { Text = request.Reason, Foreground = new SolidColorBrush(ThemeTokens.Night.TextMuted), FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxWidth = 320 });
        _clockText.Margin = new Thickness(10, 0, 0, 0);
        detail.Children.Add(_clockText);
        text.Children.Add(detail);

        var allow = MakeButton("Allow", ThemeTokens.Night.Starlight, ThemeTokens.Night.OnStarlight, null);
        var deny = MakeButton("Don't allow", Colors.Transparent, ThemeTokens.Night.Text, ThemeTokens.Night.Stroke);
        allow.Click += (_, _) => Answer(true);
        deny.Click += (_, _) => Answer(false);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        buttons.Children.Add(allow);
        buttons.Children.Add(deny);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var mark = InkWindow.Mark(ThemeTokens.Night.Ember, 12);
        mark.VerticalAlignment = VerticalAlignment.Top;
        mark.Margin = new Thickness(0, 4, 9, 0);
        Grid.SetColumn(text, 1);
        Grid.SetColumn(buttons, 2);
        grid.Children.Add(mark);
        grid.Children.Add(text);
        grid.Children.Add(buttons);
        // Ember: this one is waiting for you and won't go ahead by itself.
        return PillBorder(grid, ThemeTokens.Night.Ember, new Thickness(14, 8, 8, 8), null);
    }

    private static Border PillBorder(UIElement child, Color stroke, Thickness padding, string? tip) => new()
    {
        Background = new SolidColorBrush(ThemeTokens.Night.Surface),
        BorderBrush = new SolidColorBrush(stroke),
        BorderThickness = new Thickness(1.5),
        CornerRadius = new CornerRadius(20),
        Padding = padding,
        Margin = new Thickness(12),
        Child = child,
        ToolTip = string.IsNullOrWhiteSpace(tip) ? null : tip,
        Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 16, ShadowDepth = 2, Opacity = 0.4 },
    };

    /// <summary>"Press “Send” button" → "Press “Send” button?". Long text (a command) is left as it is.</summary>
    internal static string Question(string summary)
    {
        var s = summary.TrimEnd();
        if (s.Length == 0 || s.Length > 90 || s.EndsWith('…') || s.EndsWith('?')) return s;
        return s.TrimEnd('.') + "?";
    }

    private void Position()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var scale = Win32Window.ScaleOfWindow(hwnd);
        var w = (int)(ActualWidth * scale);
        var h = (int)(ActualHeight * scale);
        var anchor = _target ?? Displays.Cursor();
        var display = Displays.ForPoint(anchor.X, anchor.Y).WorkArea;
        var (x, y) = Spot(anchor, w, h, scale, display, _avoid?.Invoke() ?? []);
        Win32Window.Place(hwnd, x, y, w, h, topmost: true);
    }

    /// <summary>
    /// Beside the target so it points at it without covering it: below-right first, then the other corners,
    /// whichever stays on screen and covers least of what Skyfall already shows (the spark's card, drawings).
    /// </summary>
    internal static (int X, int Y) Spot(ScreenPoint anchor, int w, int h, double scale, ScreenRect display, IReadOnlyList<Rect> avoid)
    {
        var gap = (int)(14 * scale);
        (int X, int Y)[] spots =
        [
            (anchor.X + gap, anchor.Y + gap),          // below right
            (anchor.X + gap, anchor.Y - h - gap),      // above right
            (anchor.X - w - gap, anchor.Y + gap),      // below left
            (anchor.X - w - gap, anchor.Y - h - gap),  // above left
            (anchor.X - w / 2, anchor.Y + 3 * gap),    // further below
            (anchor.X - w / 2, anchor.Y - h - 3 * gap),// further above
        ];
        var best = spots[0];
        var bestCost = double.MaxValue;
        foreach (var (sx, sy) in spots)
        {
            var x = Math.Clamp(sx, display.X, Math.Max(display.X, display.Right - w));
            var y = Math.Clamp(sy, display.Y, Math.Max(display.Y, display.Bottom - h));
            var r = new Rect(x, y, w, h);
            // Being pushed back on screen may cover the target itself; that counts against the spot.
            var cost = x != sx || y != sy ? 1 : 0.0;
            if (r.Contains(new Point(anchor.X, anchor.Y))) cost += 1e8;
            foreach (var o in avoid)
            {
                var hit = Rect.Intersect(r, Rect.Inflate(o, 6 * scale, 6 * scale));
                if (!hit.IsEmpty) cost += hit.Width * hit.Height;
            }
            if (cost < bestCost)
            {
                best = (x, y);
                bestCost = cost;
            }
            if (cost == 0) break;
        }
        return best;
    }

    /// <summary>Where the pill is on screen (physical pixels).</summary>
    public Rect Bounds
    {
        get
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == 0 || !IsVisible) return Rect.Empty;
            var scale = Win32Window.ScaleOfWindow(hwnd);
            var p = PointToScreen(new Point(0, 0));
            return new Rect(p.X, p.Y, ActualWidth * scale, ActualHeight * scale);
        }
    }

    private static Button MakeButton(string text, Color fill, Color foreground, Color? stroke)
    {
        var b = new Button
        {
            Content = text,
            Padding = new Thickness(14, 5, 14, 5),
            Margin = new Thickness(0, 0, 6, 0),
            Cursor = Cursors.Hand,
            Foreground = new SolidColorBrush(foreground),
            Background = new SolidColorBrush(fill),
            BorderBrush = new SolidColorBrush(stroke ?? fill),
            BorderThickness = new Thickness(1),
            FontWeight = FontWeights.SemiBold,
            Focusable = false, // the pill never takes focus, so no key can press these
        };
        var template = new ControlTemplate(typeof(Button));
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(14));
        border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        border.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        border.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding("BorderThickness") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        border.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        border.AppendChild(content);
        template.VisualTree = border;
        b.Template = template;
        return b;
    }
}

/// <summary>
/// Shows approval pills on the UI thread for the agent, which runs elsewhere. Pills live apart from the
/// companion, so they show even while the rest of Skyfall steps aside in another app.
/// </summary>
public sealed class ConfirmPresenter(Dispatcher dispatcher) : IConfirmationBroker
{
    private readonly List<ConfirmWindow> _open = []; // UI thread only

    public event Action<bool>? Showing;

    /// <summary>What a new pill should keep clear of (physical pixels): the spark's card, the drawings.</summary>
    public Func<IReadOnlyList<Rect>>? Avoid { get; set; }

    /// <summary>Where the open pills are (physical pixels), for the card to keep clear of. UI thread.</summary>
    public IEnumerable<Rect> OpenBounds() => _open.Select(w => w.Bounds).Where(b => !b.IsEmpty).ToList();

    public async Task<bool> ConfirmAsync(ConfirmRequest request, CancellationToken ct)
    {
        var window = await dispatcher.InvokeAsync(() =>
        {
            var w = new ConfirmWindow(request, Avoid);
            _open.Add(w);
            w.Closed += (_, _) => _open.Remove(w);
            w.Start();
            Showing?.Invoke(true);
            return w;
        });
        await using var reg = ct.Register(() => dispatcher.BeginInvoke(window.Cancel));
        try
        {
            return await window.Result.ConfigureAwait(false);
        }
        finally
        {
            Showing?.Invoke(false);
        }
    }

    /// <summary>Esc: cancels any open pill (a no, for either kind). Returns true when one was open.</summary>
    public bool CancelOpen()
    {
        if (_open.Count == 0) return false;
        foreach (var w in _open.ToList()) w.Cancel();
        return true;
    }
}

/// <summary>Drag a box over part of the screen to ask about it. Esc cancels.</summary>
public sealed class RegionSelectWindow : Window
{
    private readonly Canvas _canvas = new() { Background = new SolidColorBrush(Color.FromArgb(70, 0, 0, 0)) };
    private readonly Rectangle _box = new() { Stroke = new SolidColorBrush(ThemeTokens.Night.Starlight), StrokeThickness = 2, Fill = new SolidColorBrush(Color.FromArgb(36, 0xF4, 0xC1, 0x5D)), Visibility = Visibility.Collapsed };
    private readonly Displays.Display _display;
    private readonly TaskCompletionSource<ScreenRect?> _result = new();
    private Point? _start;
    private double _scale = 1;

    public RegionSelectWindow()
    {
        var c = Displays.Cursor();
        _display = Displays.ForPoint(c.X, c.Y);
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        Topmost = true;
        Cursor = Cursors.Cross;
        _canvas.Children.Add(_box);
        var hint = new Border
        {
            Background = new SolidColorBrush(ThemeTokens.Night.Surface), CornerRadius = new CornerRadius(10), Padding = new Thickness(16, 10, 16, 10),
            BorderBrush = new SolidColorBrush(ThemeTokens.Night.Stroke), BorderThickness = new Thickness(1),
            Child = new TextBlock { Text = "Drag over the part of the screen to ask about  ·  Esc cancels", Foreground = new SolidColorBrush(ThemeTokens.Night.Text), FontSize = 14 },
        };
        Canvas.SetLeft(hint, 24);
        Canvas.SetTop(hint, 24);
        _canvas.Children.Add(hint);
        Content = _canvas;
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Win32Window.ExcludeFromCapture(hwnd);
            var b = _display.Bounds;
            Win32Window.Place(hwnd, b.X, b.Y, b.Width, b.Height, topmost: true);
            _scale = Win32Window.ScaleOfWindow(hwnd);
        };
        MouseLeftButtonDown += (_, e) =>
        {
            _start = e.GetPosition(_canvas);
            _box.Visibility = Visibility.Visible;
            CaptureMouse();
        };
        MouseMove += (_, e) =>
        {
            if (_start is not { } s) return;
            var p = e.GetPosition(_canvas);
            Canvas.SetLeft(_box, Math.Min(s.X, p.X));
            Canvas.SetTop(_box, Math.Min(s.Y, p.Y));
            _box.Width = Math.Abs(p.X - s.X);
            _box.Height = Math.Abs(p.Y - s.Y);
        };
        MouseLeftButtonUp += (_, e) =>
        {
            ReleaseMouseCapture();
            if (_start is not { } s) return;
            var p = e.GetPosition(_canvas);
            var x = Math.Min(s.X, p.X) * _scale;
            var y = Math.Min(s.Y, p.Y) * _scale;
            var w = Math.Abs(p.X - s.X) * _scale;
            var h = Math.Abs(p.Y - s.Y) * _scale;
            _result.TrySetResult(w < 16 || h < 16 ? null
                : new ScreenRect(_display.Bounds.X + (int)x, _display.Bounds.Y + (int)y, (int)w, (int)h));
            Close();
        };
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            _result.TrySetResult(null);
            Close();
        };
        Closed += (_, _) => _result.TrySetResult(null);
    }

    public Task<ScreenRect?> PickAsync()
    {
        Show();
        Activate();
        return _result.Task;
    }
}
