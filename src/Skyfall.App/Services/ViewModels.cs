using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Skyfall.Core.Agent;
using Skyfall.Core.Screen;

namespace Skyfall.App.Services;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }

    protected void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>One step in the timeline under a request.</summary>
public sealed class StepVm : Observable
{
    private StepState _state;
    private string _description = "";
    private string? _message;
    private string _timing = "";
    private ImageSource? _thumbnail;

    public int Index { get; init; }
    public string Line { get; set; } = "";

    public StepState State
    {
        get => _state;
        set
        {
            if (Set(ref _state, value))
            {
                Raise(nameof(Icon));
                Raise(nameof(StateLabel));
                Raise(nameof(Tone));
                Raise(nameof(IsActive));
            }
        }
    }

    public string Description { get => _description; set => Set(ref _description, value); }
    public string? Message { get => _message; set { Set(ref _message, value); Raise(nameof(HasMessage)); } }
    public bool HasMessage => !string.IsNullOrWhiteSpace(Message);
    public string Timing { get => _timing; set { Set(ref _timing, value); Raise(nameof(HasTiming)); } }
    public bool HasTiming => !string.IsNullOrWhiteSpace(Timing);
    public ImageSource? Thumbnail { get => _thumbnail; set { Set(ref _thumbnail, value); Raise(nameof(HasThumbnail)); } }
    public bool HasThumbnail => Thumbnail is not null;
    public bool IsActive => State is StepState.Checking or StepState.Running or StepState.WaitingForYou;

    /// <summary>A Fluent icon for the step's state (never a text symbol).</summary>
    public Wpf.Ui.Controls.SymbolRegular Icon => State switch
    {
        StepState.Done => Wpf.Ui.Controls.SymbolRegular.CheckmarkCircle16,
        StepState.WouldRun => Wpf.Ui.Controls.SymbolRegular.Eye16,
        StepState.Checking or StepState.Running => Wpf.Ui.Controls.SymbolRegular.ArrowSync16,
        StepState.WaitingForYou => Wpf.Ui.Controls.SymbolRegular.PauseCircle16,
        StepState.Declined => Wpf.Ui.Controls.SymbolRegular.ArrowUndo16,
        StepState.Refused => Wpf.Ui.Controls.SymbolRegular.ShieldError16,
        StepState.Failed => Wpf.Ui.Controls.SymbolRegular.ErrorCircle16,
        StepState.Skipped => Wpf.Ui.Controls.SymbolRegular.ArrowForward16,
        _ => Wpf.Ui.Controls.SymbolRegular.Circle16,
    };

    /// <summary>The state in words, for screen readers and tooltips.</summary>
    public string StateLabel => State switch
    {
        StepState.Done => "Done",
        StepState.WouldRun => "Would do (dry run)",
        StepState.Checking => "Checking",
        StepState.Running => "Doing it",
        StepState.WaitingForYou => "Waiting for your OK",
        StepState.Declined => "You said no",
        StepState.Refused => "Refused by safety rules",
        StepState.Failed => "Didn't work",
        StepState.Skipped => "Skipped",
        _ => "Planned",
    };

    /// <summary>A brush key for the glyph colour.</summary>
    public string Tone => State switch
    {
        StepState.Done => "Good",
        StepState.WouldRun => "Info",
        StepState.Checking or StepState.Running => "Accent",
        StepState.WaitingForYou or StepState.Declined => "Warn",
        StepState.Failed or StepState.Refused => "Bad",
        _ => "Muted",
    };

    /// <summary>The raw command, shown only on request.</summary>
    public string CommandTip => $"Command: {Line}";

    public void Apply(StepInfo s)
    {
        Line = s.Line;
        Description = s.Description;
        State = s.State;
        Message = s.Message;
        if (s.Timing is { } t)
        {
            var parts = new List<string>();
            if (t.Check > 0) parts.Add($"check {t.Check} ms");
            if (t.WaitForYou > 0) parts.Add($"you {t.WaitForYou / 1000.0:0.0} s");
            if (t.Act > 0) parts.Add($"act {t.Act} ms");
            Timing = string.Join(" · ", parts);
        }
    }
}

public abstract class ThreadItem : Observable;

public sealed class UserItem(string text, AgentMode mode, bool spoken) : ThreadItem
{
    public string Text { get; } = text;
    public string ModeLabel { get; } = spoken ? $"🎙 {ModeNames.Of(mode)}" : ModeNames.Of(mode);
}

/// <summary>Skyfall's side of one request: live status, the step timeline, and the outcome.</summary>
public sealed class AgentItem : ThreadItem
{
    private string _status = "Starting";
    private bool _running = true;
    private string? _answer;
    private string? _summary;
    private string _outcomeTone = "Accent";
    private string? _thought;
    private string? _fixIt;
    private Frame? _frame;

    public Guid TaskId { get; set; }

    public TaskRequest? Request
    {
        get => _request;
        set { Set(ref _request, value); Raise(nameof(CanReplayDry)); }
    }
    private TaskRequest? _request;

    /// <summary>Offer a dry-run replay only for requests that actually acted.</summary>
    public bool CanReplayDry => Request is { Mode: not (AgentMode.DryRun or AgentMode.Guide) };
    public ObservableCollection<StepVm> Steps { get; } = [];

    public string Status { get => _status; set => Set(ref _status, value); }
    public bool Running { get => _running; set { Set(ref _running, value); Raise(nameof(Finished)); } }
    public bool Finished => !Running;
    public string? Answer { get => _answer; set { Set(ref _answer, value); Raise(nameof(HasAnswer)); } }
    public bool HasAnswer => !string.IsNullOrWhiteSpace(Answer);
    public string? Summary { get => _summary; set { Set(ref _summary, value); Raise(nameof(HasSummary)); } }
    public bool HasSummary => !string.IsNullOrWhiteSpace(Summary) && Summary != Answer;
    public string OutcomeTone
    {
        get => _outcomeTone;
        set { Set(ref _outcomeTone, value); Raise(nameof(OutcomeIcon)); }
    }

    public Wpf.Ui.Controls.SymbolRegular OutcomeIcon => Skyfall.App.Controls.Ui.ToneIcon(OutcomeTone);
    public string? Thought { get => _thought; set { Set(ref _thought, value); Raise(nameof(HasThought)); } }
    public bool HasThought => !string.IsNullOrWhiteSpace(Thought);
    /// <summary>A one-click fix for a problem (opens the right settings page), when there is one.</summary>
    public string? FixIt { get => _fixIt; set { Set(ref _fixIt, value); Raise(nameof(HasFixIt)); } }
    public bool HasFixIt => !string.IsNullOrWhiteSpace(FixIt);
    public bool HasSteps => Steps.Count > 0;
    public string StepCount => Steps.Count == 1 ? "1 step" : $"{Steps.Count} steps";

    public void Apply(AgentEvent e)
    {
        switch (e)
        {
            case StatusChanged s when Running:
                Status = s.Label;
                break;
            case ModelText t:
                Thought = Thought is null ? t.Text : Thought + " " + t.Text;
                break;
            case FrameSeen f:
                _frame = f.Frame;
                break;
            case StepChanged sc:
            {
                var vm = Steps.FirstOrDefault(x => x.Index == sc.Step.Index);
                if (vm is null)
                {
                    vm = new StepVm { Index = sc.Step.Index };
                    Steps.Add(vm);
                    Raise(nameof(HasSteps));
                    Raise(nameof(StepCount));
                }
                vm.Apply(sc.Step);
                if (vm.Thumbnail is null && sc.Step.Target is { } target && _frame is { } frame)
                    vm.Thumbnail = Thumbnails.Around(frame, target);
                break;
            }
        }
    }

    public void Finish(TaskResult result)
    {
        Running = false;
        Answer = result.Answer;
        Summary = result.Summary;
        OutcomeTone = result.Outcome switch
        {
            TaskOutcome.Completed or TaskOutcome.Answered => "Good",
            TaskOutcome.Stopped => "Warn",
            TaskOutcome.NeedsYou => "Warn",
            _ => "Bad",
        };
        Status = result.Outcome switch
        {
            TaskOutcome.Completed => $"Done in {result.Duration.TotalSeconds:0.0} s",
            TaskOutcome.Answered => "Answered",
            TaskOutcome.Stopped => "Stopped",
            TaskOutcome.NeedsYou => "Needs you",
            TaskOutcome.Refused => "Not started",
            _ => "Didn't work",
        };
        FixIt = FixFor(result.Summary);
    }

    private static string? FixFor(string summary)
    {
        var s = summary.ToLowerInvariant();
        if (s.Contains("key") && (s.Contains("no ") || s.Contains("accept") || s.Contains("refused this key"))) return "models";
        if (s.Contains("drive mode is off")) return "drive";
        if (s.Contains("ok before sending")) return "consent";
        if (s.Contains("not answering")) return "models";
        if (s.Contains("microphone")) return "voice";
        return null;
    }
}

public static class ModeNames
{
    public static string Of(AgentMode m) => m switch
    {
        AgentMode.DryRun => "Dry run",
        AgentMode.Background => "Background",
        AgentMode.Drive => "Drive",
        AgentMode.Guide => "Guide",
        _ => m.ToString(),
    };

    public static string Explain(AgentMode m) => m switch
    {
        AgentMode.DryRun => "Shows what it would do. Touches nothing.",
        AgentMode.Background => "Works inside the app while you keep working. Your pointer stays put.",
        AgentMode.Drive => "Uses your real mouse and keyboard. Move the mouse to take over.",
        AgentMode.Guide => "Points and explains. Never clicks or types.",
        _ => "",
    };

    /// <summary>"Ctrl+1" to "Ctrl+4", in the order of <see cref="Requests.Order"/>.</summary>
    public static string Shortcut(AgentMode m) => $"Ctrl+{Array.IndexOf(Requests.Order, m) + 1}";

    public static Wpf.Ui.Controls.SymbolRegular Icon(AgentMode m) => m switch
    {
        AgentMode.Background => Wpf.Ui.Controls.SymbolRegular.Flash20,
        AgentMode.Guide => Wpf.Ui.Controls.SymbolRegular.Lightbulb20,
        AgentMode.Drive => Wpf.Ui.Controls.SymbolRegular.CursorClick20,
        _ => Wpf.Ui.Controls.SymbolRegular.Eye20,
    };
}

public static class Thumbnails
{
    /// <summary>A small crop of the frame around the step's target, for the timeline.</summary>
    public static ImageSource? Around(Frame frame, ScreenPoint target)
    {
        try
        {
            if (frame.ToFrame(target) is not { } p) return null;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.StreamSource = new MemoryStream(frame.Jpeg);
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            const int w = 220, h = 124;
            var x = Math.Clamp(p.X - w / 2, 0, Math.Max(0, bmp.PixelWidth - w));
            var y = Math.Clamp(p.Y - h / 2, 0, Math.Max(0, bmp.PixelHeight - h));
            var crop = new CroppedBitmap(bmp, new Int32Rect(x, y, Math.Min(w, bmp.PixelWidth), Math.Min(h, bmp.PixelHeight)));
            crop.Freeze();
            return crop;
        }
        catch
        {
            return null;
        }
    }
}
