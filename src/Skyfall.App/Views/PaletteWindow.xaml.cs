using System.Collections.ObjectModel;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Skyfall.App.Controls;
using Skyfall.App.Services;
using Skyfall.Core.Agent;
using Skyfall.Core.Data;
using Skyfall.Core.Screen;
using Skyfall.Windows.Platform;
using Wpf.Ui.Controls;

namespace Skyfall.App.Views;

/// <summary>
/// The command palette: a conversation with Skyfall. Each request shows its live step timeline,
/// the answer (copy it or type it into the app), and a one-click fix when something is missing.
/// </summary>
public partial class PaletteWindow : FluentWindow
{
    private readonly Engine _engine;
    private readonly Shell _shell;
    private readonly Requests _requests;
    private readonly ObservableCollection<ThreadItem> _thread = [];
    private readonly Dictionary<Guid, AgentItem> _byTask = [];
    private AgentItem? _pending;
    private AgentItem? _current;
    private AgentMode _mode;
    private bool _settingMode;
    private ScreenRect? _region;
    private (string Text, bool Spoken)? _awaitingConsent;
    private int _recallIndex = -1;

    public PaletteWindow(Engine engine, Shell shell, Requests requests)
    {
        _engine = engine;
        _shell = shell;
        _requests = requests;
        InitializeComponent();
        Ui.FollowTheme(this);
        Thread.ItemsSource = _thread;
        _thread.CollectionChanged += (_, _) => EmptyState.Visibility = _thread.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var (label, text) in new[]
                 {
                     ("Scroll down", "scroll down"),
                     ("What's on my screen?", "What am I looking at? Answer in two sentences."),
                     ("Where's dark mode?", "Show me where to turn on dark mode in this app"),
                     ("Open Notepad", "open Notepad"),
                 })
        {
            var b = new Wpf.Ui.Controls.Button { Content = label, Appearance = ControlAppearance.Secondary, Margin = new Thickness(4), Padding = new Thickness(14, 7, 14, 7) };
            b.Click += (_, _) =>
            {
                if (text.StartsWith("Show me", StringComparison.Ordinal)) SetMode(AgentMode.Guide);
                Submit(text, spoken: false);
            };
            Suggestions.Children.Add(b);
        }

        SourceInitialized += (_, _) => Win32Window.ExcludeFromCapture(new WindowInteropHelper(this).Handle);
        _engine.Hub.Published += e => Dispatcher.BeginInvoke(() => OnAgentEvent(e));
        _engine.Settings.Changed += _ => Dispatcher.BeginInvoke(RefreshChrome);
        _engine.Foreground.Changed += _ => Dispatcher.BeginInvoke(RefreshChrome);
        _requests.ModeChanged += m => SetMode(m, save: false);
        _requests.Starting += OnStarting;
        _requests.Finished += OnFinished;
        SetMode(_requests.Mode, save: false);
        RefreshChrome();
    }

    public AgentMode Mode => _mode;

    // ---- showing -----------------------------------------------------------------------

    /// <summary>Shows the palette on the monitor the pointer is on, a third of the way down.</summary>
    public void ShowNear()
    {
        RefreshChrome();
        if (!IsVisible)
        {
            Show();
            var hwnd = new WindowInteropHelper(this).Handle;
            var cursor = Displays.Cursor();
            var display = Displays.ForPoint(cursor.X, cursor.Y);
            var scale = Win32Window.ScaleOf(display);
            var w = (int)(Width * scale);
            var h = (int)(Height * scale);
            var x = display.WorkArea.X + (display.WorkArea.Width - w) / 2;
            var y = display.WorkArea.Y + (int)(display.WorkArea.Height * 0.16);
            Win32Window.Place(hwnd, x, y, w, h, topmost: false);
        }
        ClampToScreen();
        Topmost = true;
        Activate();
        Win32Window.Activate(new WindowInteropHelper(this).Handle);
        Input.Focus();
        Keyboard.Focus(Input);
    }

    /// <summary>Brings an oversized or off-screen palette back to its normal size on the current monitor.</summary>
    private void ClampToScreen()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var bounds = Win32Window.Bounds(hwnd);
        var display = Displays.ForPoint(bounds.X + bounds.Width / 2, bounds.Y + 20);
        var work = display.WorkArea;
        var fits = bounds.Width <= work.Width && bounds.Height <= work.Height
                   && bounds.X >= work.X - 8 && bounds.Right <= work.Right + 8 && bounds.Y >= work.Y - 8 && bounds.Bottom <= work.Bottom + 8;
        if (fits) return;
        var scale = Win32Window.ScaleOf(display);
        var w = (int)(700 * scale);
        var h = (int)(600 * scale);
        Win32Window.Place(hwnd, work.X + (work.Width - w) / 2, work.Y + (int)(work.Height * 0.16), w, h, topmost: false);
    }

    public void Toggle()
    {
        if (IsVisible && IsActive) Hide();
        else ShowNear();
    }

    private void OnDeactivated(object? sender, EventArgs e) => Topmost = false;

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            AgentMode? mode = e.Key switch
            {
                >= Key.D1 and <= Key.D4 => Requests.Order[e.Key - Key.D1],
                >= Key.NumPad1 and <= Key.NumPad4 => Requests.Order[e.Key - Key.NumPad1],
                _ => null,
            };
            if (mode is { } m && ModeBar.IsEnabled)
            {
                (m switch { AgentMode.DryRun => ModeDry, AgentMode.Drive => ModeDrive, AgentMode.Guide => ModeGuide, _ => ModeBackground }).IsChecked = true;
                e.Handled = true;
                return;
            }
            if (e.Key == Key.H) { _shell.OpenHistory(); e.Handled = true; return; }
            if (e.Key == Key.OemComma) { _shell.OpenSettings(null); e.Handled = true; return; }
        }
        if (e.Key == Key.Escape)
        {
            if (Input.Text.Length > 0) Input.Clear();
            else Hide();
            e.Handled = true;
        }
    }

    // ---- chrome ------------------------------------------------------------------------

    private void RefreshChrome()
    {
        var s = _engine.Settings.Current;
        var spec = _engine.PlannerSpec;
        ModelText.Text = spec.Vendor.Id == "demo" ? "Demo model (offline)" : $"{spec.Vendor.DisplayName.Split(' ')[0]} · {spec.Model}";
        var target = _engine.Screen.TargetApp();
        TargetText.Text = s.Share == ShareScope.OneApp
            ? (target is null ? $"Only {s.SharedApp ?? "one app"} (not open)" : $"Only {target.DisplayName}")
            : target is null ? "No app yet: click into one" : $"Working in {target.DisplayName}";
        var recipients = _engine.Recipients();
        PrivacyText.Text = recipients.Count == 0 ? "Stays on this PC" : $"Shared with {string.Join(", ", recipients)} when you ask";
        ModeDrive.ToolTip = s.AllowDrive ? $"{ModeNames.Explain(AgentMode.Drive)} ({ModeNames.Shortcut(AgentMode.Drive)})" : "Drive mode is off. Choose it to allow it.";
        HintText.Text = $"Hold {Pretty(s.TalkShortcut)} to talk  ·  tap it to type  ·  Esc twice stops everything";
        ConsentCard.Visibility = _awaitingConsent is not null ? Visibility.Visible : Visibility.Collapsed;
        if (_awaitingConsent is not null) ConsentText.Text = ConsentSentence();

        // Say up front when the chosen model can't work yet, instead of failing on the first request.
        var missingKey = spec.Vendor.KeyName is { } keyName && _engine.Keys.Get(keyName) is null;
        KeyCard.Visibility = missingKey ? Visibility.Visible : Visibility.Collapsed;
        if (missingKey)
            KeyText.Text = $"No {spec.Vendor.DisplayName} key yet, so only instant commands like \"scroll down\" will work.";
        if (!_engine.IsBusy)
        {
            if (missingKey) SetStatus(AgentStatus.WaitingForYou, "Needs a key");
            else SetStatus(AgentStatus.Idle, "Ready");
        }
    }

    private void OnHeaderDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed && e.OriginalSource is not System.Windows.Controls.Primitives.ButtonBase)
        {
            try { DragMove(); } catch (InvalidOperationException) { }
        }
    }

    private void OnAddKey(object sender, RoutedEventArgs e) => _shell.OpenSettings("models");

    private string ConsentSentence()
    {
        var who = string.Join(" and ", _engine.MissingConsent());
        var scope = _engine.Settings.Current.Share == ShareScope.OneApp
            ? $"the windows of {_engine.Settings.Current.SharedApp ?? "the app you picked"}"
            : "your screen";
        return $"To work for you, Skyfall sends {scope}, the text of the app you're using, and your voice to {who} while a request runs. " +
               "Password fields are blacked out and never read. Nothing is sent while Skyfall is idle.";
    }

    private static string Pretty(string chord) =>
        Skyfall.Core.Commands.KeyChord.TryParse(chord, out var c) ? c.Display : chord;

    public void SetMode(AgentMode mode, bool save = true)
    {
        _settingMode = true;
        _mode = mode;
        ModeDry.IsChecked = mode == AgentMode.DryRun;
        ModeBackground.IsChecked = mode == AgentMode.Background;
        ModeDrive.IsChecked = mode == AgentMode.Drive;
        ModeGuide.IsChecked = mode == AgentMode.Guide;
        ModeHint.Text = $"{ModeNames.Of(mode)} mode. {ModeNames.Explain(mode)} Type a request, or hold {Pretty(_engine.Settings.Current.TalkShortcut)} and say it.";
        ModeDry.ToolTip = $"{ModeNames.Explain(AgentMode.DryRun)} ({ModeNames.Shortcut(AgentMode.DryRun)})";
        ModeBackground.ToolTip = $"{ModeNames.Explain(AgentMode.Background)} ({ModeNames.Shortcut(AgentMode.Background)})";
        ModeGuide.ToolTip = $"{ModeNames.Explain(AgentMode.Guide)} ({ModeNames.Shortcut(AgentMode.Guide)})";
        _settingMode = false;
        if (save && _requests.Mode != mode) _requests.SetMode(mode);
    }

    private void OnModeChecked(object sender, RoutedEventArgs e)
    {
        if (_settingMode) return;
        var mode = sender == ModeDry ? AgentMode.DryRun : sender == ModeDrive ? AgentMode.Drive : sender == ModeGuide ? AgentMode.Guide : AgentMode.Background;
        if (mode == AgentMode.Drive && !_engine.Settings.Current.AllowDrive)
        {
            DriveCard.Visibility = Visibility.Visible;
            SetMode(_mode, save: false);
            return;
        }
        DriveCard.Visibility = Visibility.Collapsed;
        SetMode(mode);
    }

    private void OnAllowDrive(object sender, RoutedEventArgs e)
    {
        _requests.AllowDrive();
        DriveCard.Visibility = Visibility.Collapsed;
        SetMode(AgentMode.Drive);
    }

    // ---- composing ---------------------------------------------------------------------

    private void OnInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            OnSend(sender, e);
        }
        else if (e.Key == Key.Up && Input.Text.Length == 0 && _requests.Recall.Count > 0)
        {
            _recallIndex = _recallIndex <= 0 ? _requests.Recall.Count - 1 : _recallIndex - 1;
            Input.Text = _requests.Recall[_recallIndex];
            Input.CaretIndex = Input.Text.Length;
            e.Handled = true;
        }
    }

    private void OnSend(object sender, RoutedEventArgs e)
    {
        var text = Input.Text.Trim();
        if (text.Length == 0) return;
        Input.Clear();
        Submit(text, spoken: false);
    }

    private void OnStop(object sender, RoutedEventArgs e) => _engine.Stop("Stopped");

    private void OnMic(object sender, RoutedEventArgs e) => _shell.ToggleListening();

    private async void OnRegion(object sender, RoutedEventArgs e)
    {
        Hide();
        var region = await _shell.SelectRegionAsync();
        ShowNear();
        _region = region;
        RegionText.Text = region is { } r ? $"Asking about a {r.Width}×{r.Height} area · press Enter" : "";
        if (region is not null && Input.Text.Length == 0) Input.Text = "What is this?";
    }

    /// <summary>Runs a request typed here (or run again from the timeline).</summary>
    public async void Submit(string text, bool spoken, AgentMode? modeOverride = null)
    {
        if (_engine.IsBusy)
        {
            ShowProblem("Skyfall is still working on the last request. Press Stop first.");
            return;
        }
        if (_requests.ConsentNeeded(text).Count > 0)
        {
            _awaitingConsent = (text, spoken);
            RefreshChrome();
            if (!IsVisible) ShowNear();
            return;
        }
        ProblemCard.Visibility = Visibility.Collapsed;
        _recallIndex = -1;
        var region = _region;
        _region = null;
        RegionText.Text = "";
        await _requests.RunAsync(text, spoken, region, modeOverride);
    }

    // The timeline records every request, whichever surface started it.
    private void OnStarting(string text, AgentMode mode, bool spoken)
    {
        _thread.Add(new UserItem(text, mode, spoken));
        var item = new AgentItem();
        _pending = item;
        _current = item;
        _thread.Add(item);
        ScrollToEnd();
        SetBusy(true);
    }

    private void OnFinished(string text, AgentMode mode, TaskResult result)
    {
        _pending = null;
        _current?.Finish(result);
        _current = null;
        SetBusy(false);
        ScrollToEnd();
    }

    private void SetBusy(bool busy)
    {
        SendButton.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
        StopButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        ModeBar.IsEnabled = !busy;
        if (!busy) RefreshChrome();
    }

    private void ScrollToEnd() => Dispatcher.BeginInvoke(() => ThreadScroll.ScrollToEnd(), System.Windows.Threading.DispatcherPriority.Background);

    // ---- agent events --------------------------------------------------------------------

    private void OnAgentEvent(AgentEvent e)
    {
        if (e is TaskStarted started && _pending is not null)
        {
            _pending.TaskId = started.TaskId;
            _pending.Request = started.Request;
            _byTask[started.TaskId] = _pending;
            _pending = null;
        }
        if (e is StatusChanged s) SetStatus(s.Status, s.Label);
        if (_byTask.TryGetValue(e.TaskId, out var item))
        {
            item.Apply(e);
            if (e is StepChanged) ScrollToEnd();
        }
    }

    public void SetStatus(AgentStatus status, string label)
    {
        StatusText.Text = label;
        var tone = status switch
        {
            AgentStatus.Idle or AgentStatus.Done => "Good",
            AgentStatus.Listening or AgentStatus.Thinking or AgentStatus.Working => "Accent",
            AgentStatus.WaitingForYou or AgentStatus.Paused => "Warn",
            _ => "Bad",
        };
        StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, $"Tone.{tone}");
    }

    public void ShowProblem(string message)
    {
        ProblemText.Text = message;
        ProblemCard.Visibility = Visibility.Visible;
    }

    private void OnDismissProblem(object sender, RoutedEventArgs e) => ProblemCard.Visibility = Visibility.Collapsed;

    // ---- consent, chips, fix-its -------------------------------------------------------

    private void OnAgree(object sender, RoutedEventArgs e)
    {
        var companies = _engine.MissingConsent();
        _engine.Settings.Update(s => { foreach (var c in companies) s.ConsentedCompanies.Add(c); });
        var pending = _awaitingConsent;
        _awaitingConsent = null;
        RefreshChrome();
        if (pending is { } p) Submit(p.Text, p.Spoken);
    }

    private void OnUseDemo(object sender, RoutedEventArgs e)
    {
        _engine.Settings.Update(s => s.Planner = "demo:scripted");
        var pending = _awaitingConsent;
        _awaitingConsent = null;
        RefreshChrome();
        if (pending is { } p) Submit(p.Text, p.Spoken);
    }

    private void OnModelChip(object sender, RoutedEventArgs e) => _shell.OpenSettings("models");

    private void OnTargetChip(object sender, RoutedEventArgs e) => _shell.OpenSettings("privacy");

    private void OnPrivacyChip(object sender, RoutedEventArgs e) => _shell.OpenSettings("privacy");

    private void OnHistory(object sender, RoutedEventArgs e) => _shell.OpenHistory();

    private void OnSettings(object sender, RoutedEventArgs e) => _shell.OpenSettings(null);

    private void OnFixIt(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not AgentItem item) return;
        switch (item.FixIt)
        {
            case "drive":
                DriveCard.Visibility = Visibility.Visible;
                break;
            case "consent":
                _awaitingConsent = (item.Request?.Text ?? "", false);
                RefreshChrome();
                break;
            default:
                _shell.OpenSettings(item.FixIt);
                break;
        }
    }

    private void OnCopyAnswer(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is AgentItem { Answer: { } answer })
        {
            try { Clipboard.SetText(answer); } catch { /* clipboard busy */ }
        }
    }

    private async void OnInsertAnswer(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not AgentItem { Answer: { } answer } || _engine.IsBusy) return;
        Hide();
        var result = await _requests.InsertTextAsync(answer);
        if (result is not null && result.Outcome is not (TaskOutcome.Completed or TaskOutcome.Answered))
        {
            ShowNear();
            ShowProblem(result.Summary + (result.Steps.LastOrDefault()?.Message is { } m ? $" ({m})" : ""));
        }
    }

    private void OnRunAgain(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is AgentItem { Request: { } r }) Submit(r.Text, spoken: false);
    }

    private void OnReplayDry(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not AgentItem { Request: { } r }) return;
        Submit(r.Text, spoken: false, AgentMode.DryRun);
    }
}
