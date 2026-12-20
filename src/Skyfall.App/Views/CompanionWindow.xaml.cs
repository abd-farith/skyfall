using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using Skyfall.App.Controls;
using Skyfall.Core.Agent;
using Skyfall.Core.Data;
using Skyfall.Core.Screen;
using Skyfall.Windows.Platform;

namespace Skyfall.App.Views;

public enum CompanionState { Hidden, Idle, Listening, Thinking, Working, Waiting, Paused, Error, Done }

/// <summary>
/// The spark that shows what Skyfall is doing, and the only thing Skyfall puts at your pointer:
/// it rings while listening, shows what it heard, shimmers while thinking, flies along an arc to
/// where it is about to act, and writes the answer beside your pointer, where it stays until you
/// press Esc or ask the next thing. A click-through window that moves with it; never captured, never focused.
/// </summary>
public partial class CompanionWindow : Window
{
    private const double AnchorX = 380, AnchorY = 280;
    private readonly Func<SkyfallSettings> _settings;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private nint _hwnd;

    private CompanionState _state = CompanionState.Hidden;
    private double _x, _y;                      // spark position, physical pixels
    private (double X, double Y)? _from, _to, _control;
    private double _flightStart, _flightDuration;
    private double _stateSince;
    private double _shakeUntil;
    private double _micLevel;
    private double _hideAt = double.MaxValue;
    private readonly Queue<(double X, double Y)> _trail = new();
    private readonly List<Ellipse> _trailDots = [];
    private double _textUntil;   // how long the card's current text should stay readable
    private string _typeFull = ""; // the answer being typed out letter by letter
    private double _typeStart;
    private double _answerUntil;
    private bool _suspended;
    private int _lastWx = int.MinValue, _lastWy = int.MinValue;
    private double _landedAt = double.MinValue;  // you're in another app: stay out of sight until you come back
    private double _answerDuration;
    private bool _landed;   // has flown to a spot in this task: from then on it stays where it acted

    public CompanionWindow(Func<SkyfallSettings> settings)
    {
        _settings = settings;
        InitializeComponent();
        for (var i = 0; i < 10; i++)
        {
            var dot = new Ellipse { Width = 8, Height = 8, Fill = new SolidColorBrush(Color.FromArgb(160, 0xF4, 0xC1, 0x5D)), Opacity = 0 };
            _trailDots.Add(dot);
            Trail.Children.Add(dot);
        }
        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            Win32Window.MakeOverlay(_hwnd);
            Win32Window.ExcludeFromCapture(_hwnd);
        };
        var cursor = Displays.Cursor();
        _x = cursor.X;
        _y = cursor.Y;
        CompositionTarget.Rendering += OnFrame;
    }

    private double Now => _clock.Elapsed.TotalSeconds;

    public CompanionState State => _state;

    // ---- public controls -----------------------------------------------------------------

    public void SetState(CompanionState state, string? label = null)
    {
        // The "done" that comes with an answer must not relabel it or put it away early.
        if (state == CompanionState.Done && Now < _answerUntil) return;
        if (!_settings().ShowCompanion && state != CompanionState.Hidden) state = CompanionState.Hidden;
        if (state == CompanionState.Hidden)
        {
            _state = state;
            Hide();
            return;
        }
        if (_state == CompanionState.Hidden)
        {
            _landed = false;
            // Appear next to the pointer.
            var c = Displays.Cursor();
            _x = c.X + 24;
            _y = c.Y + 24;
            _trail.Clear();
        }
        _state = state;
        _stateSince = Now;
        // A result stays as long as an answer would (at least 20 seconds), so there's time to read it.
        _hideAt = state is CompanionState.Done or CompanionState.Error or CompanionState.Paused
            ? Now + (string.IsNullOrWhiteSpace(label) ? (state == CompanionState.Error ? 15 : 8) : ReadingTime(label))
            : double.MaxValue;
        // An answer on screen outlasts the "done" that arrives with it.
        if (Now < _answerUntil) _hideAt = Math.Max(_hideAt, _answerUntil);
        if (state == CompanionState.Error) _shakeUntil = Now + 0.45;
        if (label is not null) Show(label, italic: false);
        ApplyLook();
        if (!IsVisible && !_suspended) Show();
    }

    /// <summary>
    /// While you work in another app, the spark and its card stay out of sight (the request carries on);
    /// when you come back they reappear, and an answer that arrived meanwhile gets its full reading time.
    /// </summary>
    public void Suspend(bool on)
    {
        if (_suspended == on) return;
        _suspended = on;
        if (on)
        {
            Hide();
            return;
        }
        if (_answerUntil > 0)
        {
            _answerUntil = Now + _answerDuration;
            _hideAt = Math.Max(_hideAt, _answerUntil);
        }
        else if (_state is CompanionState.Done or CompanionState.Error or CompanionState.Paused)
            _hideAt = Math.Max(_hideAt, Now + 5);
        if (_state != CompanionState.Hidden) Show();
    }

    /// <summary>
    /// The shortcut was pressed: the spark appears at the pointer at once, breathing, so there's never a dead
    /// moment between asking and seeing Skyfall respond. Does nothing if it's already showing.
    /// </summary>
    public void Appear()
    {
        if (_state != CompanionState.Hidden || !_settings().ShowCompanion) return;
        SetState(CompanionState.Idle, "");
    }

    /// <summary>The bar closed without a request: put away a spark that only appeared for it.</summary>
    public void Disappear()
    {
        if (_live) return;
        if (_state == CompanionState.Idle && Now >= _answerUntil) SetState(CompanionState.Hidden);
    }

    private bool _live;

    /// <summary>Live mode on or off: while on, the spark stays at the pointer with a faint listening ring.</summary>
    public void SetLive(bool on)
    {
        _live = on;
        if (on && _state == CompanionState.Hidden) SetState(CompanionState.Idle, "");
        else if (!on && _state == CompanionState.Idle && Now >= _answerUntil) SetState(CompanionState.Hidden);
    }

    /// <summary>"Landed and checked": the result was confirmed on screen, so it lands with a green check and a ripple.</summary>
    public void Landed()
    {
        if (_state == CompanionState.Hidden) return;
        _state = CompanionState.Done;
        _stateSince = Now;
        ApplyLook();
        Ripple();
    }

    /// <summary>Brings the spark to the pointer and keeps it there (to report a result where you are).</summary>
    public void MoveToPointer()
    {
        var c = Displays.Cursor();
        _x = c.X + 26;
        _y = c.Y + 26;
        _from = _to = _control = null;
        _trail.Clear();
        _landed = false;
    }

    /// <summary>The current step. Ignored while an answer is up.</summary>
    public void SetLabel(string text)
    {
        if (Now < _answerUntil) return;
        Show(text, italic: false);
    }

    private IReadOnlyList<PlanStep> _plan = [];

    /// <summary>Most plan steps shown at once; a longer plan shows a window around the current step.</summary>
    private const int PlanRowsShown = 6;

    /// <summary>
    /// The plan, in the card: done steps ticked, the current one bright, the rest waiting. The current action
    /// shows under it in smaller words. An empty plan (a one-step job) leaves just the action line.
    /// </summary>
    public void SetPlan(IReadOnlyList<PlanStep> steps)
    {
        if (Now < _answerUntil) return;
        _plan = steps;
        PlanList.Children.Clear();
        if (steps.Count < 2)
        {
            PlanList.Visibility = Visibility.Collapsed;
            StyleActionLine(plan: false);
            UpdateCardVisibility();
            return;
        }
        var current = steps.Select((st, i) => (st, i)).FirstOrDefault(x => !x.st.Done).i;
        if (steps.All(st => st.Done)) current = steps.Count; // all ticked: nothing is "now"
        var first = Math.Clamp(current - 2, 0, Math.Max(0, steps.Count - PlanRowsShown));
        var last = Math.Min(steps.Count, first + PlanRowsShown);
        if (first > 0) PlanList.Children.Add(MoreRow($"{first} done"));
        for (var i = first; i < last; i++)
            PlanList.Children.Add(PlanRow(steps[i].Text, steps[i].Done ? RowKind.Done : i == current ? RowKind.Now : RowKind.Next));
        if (last < steps.Count) PlanList.Children.Add(MoreRow($"{steps.Count - last} more"));
        PlanList.Visibility = Visibility.Visible;
        StyleActionLine(plan: true);
        UpdateCardVisibility();
        if (_state == CompanionState.Hidden) SetState(CompanionState.Working);
    }

    private enum RowKind { Done, Now, Next }

    private static UIElement PlanRow(string text, RowKind kind)
    {
        var row = new Grid { Margin = new Thickness(0, 1, 0, 1) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        FrameworkElement mark = kind switch
        {
            RowKind.Done => new Wpf.Ui.Controls.SymbolIcon
            {
                Symbol = Wpf.Ui.Controls.SymbolRegular.Checkmark16, FontSize = 12,
                Foreground = new SolidColorBrush(ThemeTokens.Night.Good),
            },
            RowKind.Now => new Ellipse { Width = 7, Height = 7, Fill = new SolidColorBrush(ThemeTokens.Night.Starlight) },
            _ => new Ellipse { Width = 7, Height = 7, Stroke = new SolidColorBrush(ThemeTokens.Night.TextMuted), StrokeThickness = 1.2 },
        };
        mark.HorizontalAlignment = HorizontalAlignment.Left;
        mark.VerticalAlignment = VerticalAlignment.Top;
        mark.Margin = kind == RowKind.Done ? new Thickness(-1, 3, 0, 0) : new Thickness(1, 6, 0, 0);
        var label = new TextBlock
        {
            Text = text.Length > 90 ? text[..90] + "\u2026" : text,
            FontSize = 13,
            LineHeight = 19,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 300,
            Foreground = new SolidColorBrush(kind == RowKind.Now ? ThemeTokens.Night.Text : ThemeTokens.Night.TextMuted),
            FontWeight = kind == RowKind.Now ? FontWeights.SemiBold : FontWeights.Normal,
        };
        Grid.SetColumn(label, 1);
        row.Children.Add(mark);
        row.Children.Add(label);
        return row;
    }

    private static UIElement MoreRow(string text) => new TextBlock
    {
        Text = text, FontSize = 12, Margin = new Thickness(16, 0, 0, 1),
        Foreground = new SolidColorBrush(ThemeTokens.Night.TextMuted),
    };

    // Under a plan the action line is the detail of the current step: smaller, indented, quieter.
    private void StyleActionLine(bool plan)
    {
        LabelText.FontSize = plan ? 12 : 13;
        LabelText.Margin = plan ? new Thickness(16, 2, 0, 0) : new Thickness(0);
        LabelText.MaxWidth = plan ? 304 : 320; // indented, so narrower: it must never run past the card
    }

    private void ClearPlan()
    {
        _plan = [];
        PlanList.Children.Clear();
        PlanList.Visibility = Visibility.Collapsed;
        StyleActionLine(plan: false);
    }

    /// <summary>Where the card is on screen (physical pixels), with the spark, or empty when nothing shows.</summary>
    public Rect Bounds
    {
        get
        {
            if (!IsVisible || _state == CompanionState.Hidden || _suspended || _hwnd == 0) return Rect.Empty;
            var scale = Win32Window.ScaleOfWindow(_hwnd);
            var spark = new Rect(_x - 20 * scale, _y - 20 * scale, 40 * scale, 40 * scale);
            if (Label.Visibility != Visibility.Visible) return spark;
            var l = Canvas.GetLeft(Callout);
            var t = Canvas.GetTop(Callout);
            if (double.IsNaN(l) || double.IsNaN(t)) return spark;
            var card = new Rect(_x + (l - AnchorX) * scale, _y + (t - AnchorY) * scale,
                Callout.ActualWidth * scale, Callout.ActualHeight * scale);
            spark.Union(card);
            return spark;
        }
    }

    // One card beside the spark. Its text changes in place (heard words, steps, the answer);
    // it never disappears and comes back as a different card.
    private void Show(string text, bool italic, bool typing = false)
    {
        if (!typing) _typeFull = ""; // any other text stops an answer that was typing out
        LabelText.Text = text.Length > 900 ? text[..900] + "\u2026" : text;
        LabelText.FontStyle = italic ? FontStyles.Italic : FontStyles.Normal;
        LabelText.Foreground = new SolidColorBrush(italic ? ThemeTokens.Night.TextMuted : ThemeTokens.Night.Text);
        LabelText.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
        UpdateCardVisibility();
    }

    private void UpdateCardVisibility() =>
        Label.Visibility = LabelText.Visibility == Visibility.Visible || HeardText.Visibility == Visibility.Visible
                           || PlanList.Visibility == Visibility.Visible
            ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>What the user said, shown on its own line at the top of the card while the steps change below it.</summary>
    public void SetHeard(string? text)
    {
        HeardText.Text = string.IsNullOrWhiteSpace(text) ? "" : $"\u201C{text}\u201D";
        HeardText.Visibility = HeardText.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        UpdateCardVisibility();
        if (HeardText.Text.Length > 0 && _state == CompanionState.Hidden) SetState(CompanionState.Thinking);
    }

    /// <summary>Flies to a screen point along an upward arc.</summary>
    public void FlyTo(ScreenPoint target)
    {
        if (_state == CompanionState.Hidden) SetState(CompanionState.Working);
        _landed = true;
        // It perches just below and right of the spot, like a pointer, so the thing it points at stays readable.
        var perch = 14 * (_hwnd == 0 ? 1 : Win32Window.ScaleOfWindow(_hwnd));
        target = new ScreenPoint((int)(target.X + perch), (int)(target.Y + perch));
        var dx = target.X - _x;
        var dy = target.Y - _y;
        var dist = Math.Sqrt(dx * dx + dy * dy);
        if (dist < 3) return;
        var lift = Math.Min(dist * 0.25, 120);
        _from = (_x, _y);
        _to = (target.X, target.Y);
        _control = ((_x + target.X) / 2, Math.Min(_y, target.Y) - lift);
        var speed = _settings().CompanionSpeed switch { CompanionSpeed.Slow => 0.65, CompanionSpeed.Fast => 1.6, _ => 1.0 };
        _flightDuration = Math.Clamp(0.4 + dist / 1800.0, 0.4, 1.0) / speed;
        _flightStart = Now;
    }

    public void SetMicLevel(double level) => _micLevel = Math.Max(_micLevel * 0.6, level);

    /// <summary>A line from Skyfall (or, with <paramref name="transcript"/>, the words it heard), in the same card.</summary>
    public void Say(string text, bool transcript = false)
    {
        if (Now < _answerUntil) return; // never replace the answer with a mid-task line
        if (_state is CompanionState.Hidden) SetState(CompanionState.Idle);
        Show(text, italic: transcript);
        _textUntil = transcript ? double.MaxValue : Now + ReadingTime(text);
        if (_hideAt < _textUntil) _hideAt = _textUntil;
    }

    /// <summary>
    /// Types the answer out letter by letter beside the spark and keeps it there: at least 20 seconds,
    /// longer for long answers, until Esc or the next request. With <paramref name="writtenElsewhere"/>
    /// (it's typed under a highlight instead) only the spark stays, for as long. Shown even when the
    /// spark itself is turned off.
    /// </summary>
    public void Answer(string text, bool writtenElsewhere = false)
    {
        if (_state == CompanionState.Hidden || !_settings().ShowCompanion)
        {
            var c = Displays.Cursor();
            _x = c.X + 26;
            _y = c.Y + 26;
            _trail.Clear();
        }
        _state = CompanionState.Done;
        _stateSince = Now;
        ApplyLook();
        ClearPlan(); // the answer takes the plan's place
        _typeFull = writtenElsewhere ? "" : (text.Length > 900 ? text[..900] + "\u2026" : text);
        _typeStart = Now;
        Show(_typeFull.Length > 0 ? _typeFull[..1] : "", italic: false, typing: true);
        _answerDuration = ReadingTime(text);
        _answerUntil = Now + _answerDuration;
        _textUntil = _answerUntil;
        _hideAt = _answerUntil;
        if (!IsVisible && !_suspended) Show();
    }

    /// <summary>Esc: put away the answer and the spark now.</summary>
    public void Dismiss()
    {
        _landed = false;
        _answerUntil = 0;
        ClearText();
        if (_state is CompanionState.Done or CompanionState.Error or CompanionState.Paused or CompanionState.Idle)
            _hideAt = Now;
    }

    /// <summary>How long an answer stays: at least 20 seconds, longer for long answers, at most two minutes.</summary>
    public static TimeSpan AnswerTime(string text) => TimeSpan.FromSeconds(ReadingTime(text));

    private static double ReadingTime(string text) => Math.Clamp(8 + text.Split(' ').Length * 0.45, 20, 120);

    public void ClearText()
    {
        _textUntil = 0;
        HeardText.Text = "";
        HeardText.Visibility = Visibility.Collapsed;
        ClearPlan();
        Show("", italic: false);
    }

    // ---- look ----------------------------------------------------------------------------

    private void ApplyLook()
    {
        // Starlight while it works for you; ember when it needs you; green and red only for done and error.
        var (color, icon) = _state switch
        {
            CompanionState.Thinking => (ThemeTokens.Night.StarlightSoft, (Wpf.Ui.Controls.SymbolRegular?)null),
            CompanionState.Waiting or CompanionState.Paused => (ThemeTokens.Night.Ember, Wpf.Ui.Controls.SymbolRegular.Pause16),
            CompanionState.Error => (ThemeTokens.Night.Bad, Wpf.Ui.Controls.SymbolRegular.Important16),
            CompanionState.Done => (ThemeTokens.Night.Good, Wpf.Ui.Controls.SymbolRegular.Checkmark16),
            _ => (ThemeTokens.Night.Starlight, null),
        };
        GlowInner.Color = Color.FromArgb(0xAA, color.R, color.G, color.B);
        GlowOuter.Color = Color.FromArgb(0, color.R, color.G, color.B);
        CoreEdge.Color = color;
        CoreShadow.Color = color;
        LabelDot.Fill = new SolidColorBrush(color);
        Label.BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, color.R, color.G, color.B));
        Glyph.Visibility = icon is null ? Visibility.Collapsed : Visibility.Visible;
        if (icon is { } symbol) Glyph.Symbol = symbol;
        Ring1.Stroke = new SolidColorBrush(Color.FromArgb(0x99, color.R, color.G, color.B));
        Ring2.Stroke = new SolidColorBrush(Color.FromArgb(0x55, color.R, color.G, color.B));
        foreach (var d in _trailDots) d.Fill = new SolidColorBrush(Color.FromArgb(150, color.R, color.G, color.B));
    }

    // ---- animation -----------------------------------------------------------------------

    private void OnFrame(object? sender, EventArgs e)
    {
        if (_state == CompanionState.Hidden || _hwnd == 0 || _suspended) return;
        var t = Now;

        if (t > _hideAt && _from is null)
        {
            if (_settings().CompanionFollowsCursor || _live) SetState(CompanionState.Idle, "");
            else SetState(CompanionState.Hidden);
            ClearText();
            return;
        }

        // Position: flying, following the pointer, or resting.
        var flying = false;
        if (_from is { } from && _to is { } to && _control is { } ctl)
        {
            var p = Math.Min(1, (t - _flightStart) / _flightDuration);
            var e2 = p < 0.5 ? 4 * p * p * p : 1 - Math.Pow(-2 * p + 2, 3) / 2; // ease in-out
            var u = 1 - e2;
            _x = u * u * from.X + 2 * u * e2 * ctl.X + e2 * e2 * to.X;
            _y = u * u * from.Y + 2 * u * e2 * ctl.Y + e2 * e2 * to.Y;
            flying = p < 1;
            if (!flying)
            {
                _from = _to = _control = null;
                _landedAt = t;
                Ripple();
            }
        }
        // Listening happens at your pointer. Thinking and answering do too, until it has flown somewhere in
        // this task: then it stays where it acted (and answers there) instead of snapping back to you.
        else if (_state is CompanionState.Idle or CompanionState.Listening
                 || (!_landed && (_state == CompanionState.Thinking || (_state == CompanionState.Done && Now < _answerUntil))))
        {
            var c = Displays.Cursor();
            _x += (c.X + 26 - _x) * 0.22;
            _y += (c.Y + 26 - _y) * 0.22;
        }

        // Trail while moving.
        _trail.Enqueue((_x, _y));
        while (_trail.Count > _trailDots.Count) _trail.Dequeue();
        var scale = Win32Window.ScaleOfWindow(_hwnd);
        var i = 0;
        foreach (var (tx, ty) in _trail.Reverse())
        {
            var dot = _trailDots[i];
            var lx = AnchorX + (tx - _x) / scale;
            var ly = AnchorY + (ty - _y) / scale;
            var size = 8 - i * 0.6;
            Canvas.SetLeft(dot, lx - size / 2);
            Canvas.SetTop(dot, ly - size / 2);
            dot.Width = dot.Height = Math.Max(1.5, size);
            // The trail fades out over a quarter second after landing instead of vanishing.
            var fade = flying ? 1 : Math.Max(0, 1 - (t - _landedAt) / 0.25);
            dot.Opacity = Math.Max(0, 0.7 - i * 0.07) * fade;
            i++;
        }

        // State animation.
        var since = t - _stateSince;
        var breathe = 1 + 0.08 * Math.Sin(t * Math.PI * 2 / 3.2);
        GlowScale.ScaleX = GlowScale.ScaleY = _state switch
        {
            CompanionState.Working when flying => 1.25,
            CompanionState.Working => 1.12,
            CompanionState.Done => 1 + 0.5 * Math.Max(0, 1 - since * 2.5),
            _ => breathe,
        };
        Arc.Opacity = _state == CompanionState.Thinking ? 0.95 : 0;
        ArcRotate.Angle = (t * 360 * 1.2) % 360;
        var listening = _state == CompanionState.Listening;
        _micLevel *= 0.92;
        // Live mode: a faint ring keeps breathing with your voice while it listens hands-free.
        var live = _live && !listening && _state is CompanionState.Idle or CompanionState.Done;
        Ring1.Opacity = listening ? 0.8 : live ? 0.3 + _micLevel * 0.5 : 0;
        Ring2.Opacity = listening ? 0.5 : 0;
        Ring1Scale.ScaleX = Ring1Scale.ScaleY = 1 + _micLevel * 1.4 + 0.1 * Math.Sin(t * 6);
        Ring2Scale.ScaleX = Ring2Scale.ScaleY = 1.3 + _micLevel * 2.2 + 0.1 * Math.Sin(t * 5 + 1);
        var shake = t < _shakeUntil ? Math.Sin((t - _shakeUntil) * 60) * 5 : 0;

        // The answer types out letter by letter.
        if (_typeFull.Length > 0 && LabelText.Text.Length < _typeFull.Length)
        {
            var chars = (int)Math.Min(_typeFull.Length, (t - _typeStart) * 70 + 1);
            if (LabelText.Text.Length != chars) LabelText.Text = _typeFull[..chars];
        }

        PlaceCallout(scale);

        // Move only when the spot changed, and without reordering windows each frame (that made the screen pop).
        var wx = (int)Math.Round(_x - AnchorX * scale + shake * scale);
        var wy = (int)Math.Round(_y - AnchorY * scale);
        if (wx != _lastWx || wy != _lastWy)
        {
            Win32Window.MoveOnly(_hwnd, wx, wy);
            _lastWx = wx;
            _lastWy = wy;
        }
    }

    /// <summary>
    /// Areas on screen (physical pixels) the card must not cover: the drawings that point at things.
    /// </summary>
    public Func<IReadOnlyList<Rect>>? Obstacles { get; set; }

    private int _calloutSpot = -1;

    // Spots for the card around the spark (window-local, before the card's size is applied):
    // right-below, right-above, left-below, left-above, then the same a little further out.
    private static readonly (bool Left, bool Up, double Push)[] Spots =
        [(false, false, 0), (false, true, 0), (true, false, 0), (true, true, 0),
         (false, false, 70), (false, true, 70), (true, false, 70), (true, true, 70)];

    /// <summary>
    /// Puts the card on screen and clear of the drawings. It stays where it is unless that spot
    /// covers a drawing or leaves the screen, so it doesn't hop around while following the pointer.
    /// </summary>
    private void PlaceCallout(double scale)
    {
        if (Label.Visibility != Visibility.Visible) return;
        var display = Displays.ForPoint((int)_x, (int)_y);
        var work = display.WorkArea;
        // Measured with the whole answer while it types, so the card doesn't change sides as it grows.
        var shown = LabelText.Text;
        if (_typeFull.Length > shown.Length) LabelText.Text = _typeFull;
        Callout.Measure(new Size(360, 560));
        var w = Callout.DesiredSize.Width;
        var h = Callout.DesiredSize.Height;
        if (!ReferenceEquals(LabelText.Text, shown)) LabelText.Text = shown;
        var obstacles = Obstacles?.Invoke() ?? [];

        (double Left, double Top) Local(int i)
        {
            var (left, up, push) = Spots[i];
            return (left ? AnchorX - 22 - w - push : AnchorX + 22 + push,
                    up ? AnchorY - 10 - h - push : AnchorY - 18 + push);
        }
        double Cost(int i)
        {
            var (l, t) = Local(i);
            if (l < 0 || t < 0 || l + w > Root.Width || t + h > Root.Height) return double.MaxValue; // outside the window
            var r = new Rect(_x + (l - AnchorX) * scale, _y + (t - AnchorY) * scale, w * scale, h * scale);
            var cost = 0.0;
            // Off screen is worst, then covering a drawing (with a little breathing room), then distance from the spark.
            if (r.Left < work.X || r.Top < work.Y || r.Right > work.Right || r.Bottom > work.Bottom) cost += 1e9;
            foreach (var o in obstacles)
            {
                var hit = Rect.Intersect(r, Rect.Inflate(o, 10 * scale, 10 * scale));
                if (!hit.IsEmpty) cost += hit.Width * hit.Height;
            }
            return cost;
        }

        var current = _calloutSpot >= 0 ? Cost(_calloutSpot) : double.MaxValue;
        if (current > 0)
        {
            var best = _calloutSpot;
            var bestCost = current;
            for (var i = 0; i < Spots.Length; i++)
            {
                var c = Cost(i);
                if (c < bestCost) { best = i; bestCost = c; }
            }
            _calloutSpot = best < 0 ? 0 : best;
        }
        var (x, y) = Local(_calloutSpot);
        Canvas.SetLeft(Callout, x);
        Canvas.SetTop(Callout, y);
    }

    private void Ripple()
    {
        var ring = new Ellipse
        {
            Width = 20, Height = 20, Stroke = new SolidColorBrush(CoreEdge.Color), StrokeThickness = 2,
            RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform(1, 1),
        };
        Canvas.SetLeft(ring, AnchorX - 10);
        Canvas.SetTop(ring, AnchorY - 10);
        Root.Children.Insert(0, ring);
        var start = Now;
        void Step(object? s, EventArgs e)
        {
            var p = (Now - start) / 0.45;
            if (p >= 1)
            {
                CompositionTarget.Rendering -= Step;
                Root.Children.Remove(ring);
                return;
            }
            var st = (ScaleTransform)ring.RenderTransform;
            st.ScaleX = st.ScaleY = 1 + p * 2.2;
            ring.Opacity = 1 - p;
        }
        CompositionTarget.Rendering += Step;
    }
}
