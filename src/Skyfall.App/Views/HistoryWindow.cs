using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using Skyfall.App.Controls;
using Skyfall.App.Services;
using Skyfall.Core.Agent;
using Skyfall.Core.Data;
using Wpf.Ui.Controls;
using ListBox = System.Windows.Controls.ListBox;
using ListBoxItem = System.Windows.Controls.ListBoxItem;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;

namespace Skyfall.App.Views;

/// <summary>Every finished request: search it, see each step and where the time went, run it again.</summary>
public sealed class HistoryWindow : FluentWindow
{
    private readonly Engine _engine;
    private readonly Shell _shell;
    private readonly Wpf.Ui.Controls.TextBox _search = new() { Margin = new Thickness(12, 12, 12, 8), PlaceholderText = "Search requests, answers and steps", Icon = new SymbolIcon(SymbolRegular.Search16) };
    private readonly ListBox _list = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(8, 0, 8, 8) };
    private readonly ContentControl _detail = new();

    public HistoryWindow(Engine engine, Shell shell)
    {
        _engine = engine;
        _shell = shell;
        Title = "Skyfall history";
        Width = 980;
        Height = 640;
        WindowBackdropType = WindowBackdropType.None;
        SetResourceReference(BackgroundProperty, "Sky.Ground");
        ExtendsContentIntoTitleBar = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Icon = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/skyfall.ico"));
        Ui.FollowTheme(this);

        System.Windows.Automation.AutomationProperties.SetName(_search, "Search history");
        _search.TextChanged += (_, _) => Load();
        _list.SelectionChanged += (_, _) =>
        {
            if (_list.SelectedItem is ListBoxItem { Tag: TaskRecord r }) ShowDetail(r);
        };

        var left = new DockPanel { Width = 320 };
        left.SetResourceReference(Panel.BackgroundProperty, "Sky.Rail");
        DockPanel.SetDock(_search, Dock.Top);
        var footer = Ui.Horizontal(Ui.Button("Export…", Export, ControlAppearance.Transparent), Ui.Button("Delete all", DeleteAll, ControlAppearance.Transparent));
        footer.Margin = new Thickness(8, 8, 8, 12);
        DockPanel.SetDock(footer, Dock.Bottom);
        left.Children.Add(_search);
        left.Children.Add(footer);
        left.Children.Add(_list);

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        body.Children.Add(left);
        var scroll = new ScrollViewer { Content = _detail, Padding = new Thickness(32, 16, 32, 32) };
        Grid.SetColumn(scroll, 1);
        body.Children.Add(scroll);

        var root = new Grid();
        root.SetResourceReference(Panel.BackgroundProperty, "Sky.Ground");
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.Children.Add(new TitleBar { Title = "Skyfall history" });
        Grid.SetRow(body, 1);
        root.Children.Add(body);
        Content = root;
        Load();
    }

    private void Load()
    {
        _list.Items.Clear();
        var records = _search.Text.Trim().Length == 0 ? _engine.History.Recent(200) : _engine.History.Search(_search.Text.Trim(), 200);
        string? lastDay = null;
        foreach (var r in records)
        {
            var day = DayLabel(r.Started);
            if (day != lastDay)
            {
                var header = Ui.Caption(day);
                header.FontWeight = FontWeights.SemiBold;
                header.Margin = new Thickness(12, lastDay is null ? 4 : 16, 0, 4);
                _list.Items.Add(new ListBoxItem { Content = header, IsEnabled = false, Focusable = false, Background = Brushes.Transparent, BorderThickness = new Thickness(0) });
                lastDay = day;
            }
            var title = Ui.Text(r.Request);
            title.TextWrapping = TextWrapping.NoWrap;
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            var meta = Ui.Caption($"{r.Started:t} · {ModeNames.Of(r.Mode)} · {OutcomeWord(r.Outcome)} · {r.Duration.TotalSeconds:0.0} s");
            var tone = ToneOf(r.Outcome);
            var icon = new SymbolIcon(Ui.ToneIcon(tone)) { FontSize = 16, Margin = new Thickness(0, 2, 10, 0), VerticalAlignment = VerticalAlignment.Top };
            icon.SetResourceReference(Control.ForegroundProperty, $"Tone.{tone}");
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(icon);
            var texts = Ui.Vertical(title, meta);
            Grid.SetColumn(texts, 1);
            row.Children.Add(texts);
            var item = new ListBoxItem { Content = row, Tag = r };
            item.SetResourceReference(StyleProperty, "NavItem");
            System.Windows.Automation.AutomationProperties.SetName(item, $"{r.Request}, {OutcomeWord(r.Outcome)}, {r.Started:t}");
            _list.Items.Add(item);
        }
        if (records.Count == 0) _detail.Content = Ui.Vertical(Ui.Title("Nothing here yet"), Ui.Caption("Requests you run appear here, with every step they took."));
        else if (_list.Items.OfType<ListBoxItem>().FirstOrDefault(i => i.Tag is TaskRecord) is { } first) _list.SelectedItem = first;
    }

    private static string DayLabel(DateTimeOffset t) =>
        t.Date == DateTime.Today ? "Today" : t.Date == DateTime.Today.AddDays(-1) ? "Yesterday" : t.ToString("dddd d MMMM");

    private static string OutcomeWord(TaskOutcome o) => o switch
    {
        TaskOutcome.Completed => "Done",
        TaskOutcome.Answered => "Answered",
        TaskOutcome.Stopped => "Stopped",
        TaskOutcome.NeedsYou => "Needs you",
        TaskOutcome.Refused => "Not started",
        _ => "Didn't work",
    };

    private static string ToneOf(TaskOutcome o) => o switch
    {
        TaskOutcome.Completed or TaskOutcome.Answered => "Good",
        TaskOutcome.Stopped or TaskOutcome.NeedsYou => "Warn",
        _ => "Bad",
    };

    private void ShowDetail(TaskRecord r)
    {
        var waited = r.Steps.Sum(s => s.WaitForYou) / 1000.0;
        var panel = Ui.Vertical(
            Ui.Title(r.Request, sub: true),
            Ui.Caption($"{r.Started:f} · {ModeNames.Of(r.Mode)} · {Plural(r.Steps.Count, "step")} · {r.Duration.TotalSeconds:0.0} s" +
                       (waited > 0 ? $", {waited:0.0} s of it waiting for you" : "") + $" · {r.Provider}"));
        // Say the outcome once: the answer if there was one, otherwise the summary.
        if (r.Answer is { Length: > 0 } answer)
        {
            panel.Children.Add(Ui.Status(OutcomeWord(r.Outcome), ToneOf(r.Outcome)));
            var a = Ui.Text(answer);
            a.Margin = new Thickness(26, 4, 0, 0);
            panel.Children.Add(a);
        }
        else panel.Children.Add(Ui.Status(r.Summary, ToneOf(r.Outcome)));
        var actions = Ui.Horizontal(
            Ui.Button("Run again", () => _shell.RunFromHistory(r.Request, r.Mode), ControlAppearance.Primary, SymbolRegular.ArrowClockwise20),
            Ui.Button("Copy log", () => CopyLog(r), ControlAppearance.Secondary, SymbolRegular.Copy20),
            Ui.Button("Delete", () => { _engine.History.Delete(r.Id); Load(); }, ControlAppearance.Transparent, SymbolRegular.Delete20));
        actions.Margin = new Thickness(0, 16, 0, 0);
        panel.Children.Add(actions);
        if (r.Steps.Count == 0)
        {
            _detail.Content = panel;
            return;
        }

        panel.Children.Add(Ui.Section("Steps"));
        // Bars share one scale with a floor of two seconds, so a 1 ms check stays a sliver instead of filling the row.
        var scale = Math.Max(2000, r.Steps.Select(s => s.Check + s.WaitForYou + s.Act).DefaultIfEmpty(0).Max());
        var list = new StackPanel();
        foreach (var s in r.Steps)
        {
            var tone = Tone(s.State);
            var icon = new SymbolIcon(StepIcon(s.State)) { FontSize = 16, Margin = new Thickness(0, 2, 12, 0), VerticalAlignment = VerticalAlignment.Top, ToolTip = StateWord(s.State) };
            icon.SetResourceReference(Control.ForegroundProperty, $"Tone.{tone}");
            System.Windows.Automation.AutomationProperties.SetName(icon, StateWord(s.State));

            var desc = Ui.Text(s.Description);
            desc.ToolTip = $"Command: {s.Line}";
            var body = Ui.Vertical(desc);
            if (!string.IsNullOrWhiteSpace(s.Message)) body.Children.Add(Ui.Caption(s.Message));

            var bar = new StackPanel { Orientation = Orientation.Horizontal, Height = 4, Margin = new Thickness(0, 6, 0, 0) };
            void Segment(int ms, string key)
            {
                if (ms <= 0) return;
                var seg = new Border { Width = Math.Max(2, 280.0 * ms / scale), CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 2, 0) };
                seg.SetResourceReference(Border.BackgroundProperty, key);
                bar.Children.Add(seg);
            }
            Segment(s.Check, "Tone.Info");
            Segment(s.WaitForYou, "Tone.Warn");
            Segment(s.Act, "Sky.Accent");
            if (bar.Children.Count > 0) body.Children.Add(bar);
            var parts = new List<string>();
            if (s.Check > 0) parts.Add($"safety check {Ms(s.Check)}");
            if (s.WaitForYou > 0) parts.Add($"waited for you {Ms(s.WaitForYou)}");
            if (s.Act > 0) parts.Add($"doing it {Ms(s.Act)}");
            if (parts.Count > 0)
            {
                var timing = Ui.Caption(string.Join(" · ", parts));
                timing.SetResourceReference(TextBlock.ForegroundProperty, "Sky.Text3");
                timing.Margin = new Thickness(0, 4, 0, 0);
                body.Children.Add(timing);
            }

            var row = new Grid { Margin = new Thickness(0, 0, 0, 14) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(icon);
            Grid.SetColumn(body, 1);
            row.Children.Add(body);
            list.Children.Add(row);
        }
        panel.Children.Add(Ui.Card(list));
        _detail.Content = panel;
    }

    private static string Plural(int n, string word) => n == 1 ? $"1 {word}" : $"{n} {word}s";

    private static string Ms(int ms) => ms >= 1000 ? $"{ms / 1000.0:0.0} s" : $"{ms} ms";

    private static SymbolRegular StepIcon(StepState s) => s switch
    {
        StepState.Done => SymbolRegular.CheckmarkCircle16,
        StepState.WouldRun => SymbolRegular.Eye16,
        StepState.Failed => SymbolRegular.ErrorCircle16,
        StepState.Refused => SymbolRegular.ShieldError16,
        StepState.Declined => SymbolRegular.ArrowUndo16,
        _ => SymbolRegular.Circle16,
    };

    private static string StateWord(StepState s) => s switch
    {
        StepState.Done => "Done",
        StepState.WouldRun => "Would do (dry run)",
        StepState.Failed => "Didn't work",
        StepState.Refused => "Refused by safety rules",
        StepState.Declined => "You said no",
        _ => s.ToString(),
    };

    private static string Tone(StepState s) => s switch
    {
        StepState.Done => "Good", StepState.WouldRun => "Info", StepState.Failed or StepState.Refused => "Bad",
        StepState.Declined => "Warn", _ => "Muted",
    };

    private void CopyLog(TaskRecord r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{r.Started:O}  {r.Mode}  {r.Provider}");
        sb.AppendLine($"> {r.Request}");
        foreach (var s in r.Steps) sb.AppendLine($"[{StateWord(s.State)}] {s.Line}{(s.Message is { } m ? "  — " + m : "")}");
        sb.AppendLine($"= {r.Outcome}: {r.Summary}");
        try { Clipboard.SetText(sb.ToString()); } catch { }
    }

    private void Export()
    {
        var dialog = new SaveFileDialog { FileName = "skyfall-history.json", Filter = "JSON|*.json" };
        if (dialog.ShowDialog(this) == true) _engine.History.ExportJson(dialog.FileName);
    }

    private void DeleteAll()
    {
        if (System.Windows.MessageBox.Show(this, "Delete every saved request? This can't be undone.", "Delete history", System.Windows.MessageBoxButton.YesNo) != System.Windows.MessageBoxResult.Yes) return;
        _engine.History.Clear();
        Load();
    }
}
