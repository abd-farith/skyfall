using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Skyfall.Core.Agent;
using Skyfall.Core.Screen;

namespace Skyfall.Core.Automation;

/// <summary>A request from an AI tool, in the shape the app's request path takes.</summary>
public sealed record AutomationRequest(string Text, AgentMode Mode, IReadOnlyList<string>? Lines = null);

/// <summary>What a tool call answers: text, an optional JPEG, and whether it is an error.</summary>
public sealed record ToolReply(string Text, byte[]? Jpeg = null, bool IsError = false)
{
    public static ToolReply Error(string text) => new(text, IsError: true);
}

/// <summary>
/// The app side of the AI-tool connection. Every request goes through the app's ordinary request
/// path (and so through <see cref="AgentRunner"/>: safety gate, approval, executor) with
/// <see cref="RequestOrigin.Automation"/>. Nothing here may call an executor.
/// </summary>
public interface IAutomationBackend
{
    /// <summary>Something is running, including a request the user started themselves.</summary>
    bool IsBusy { get; }

    /// <summary>The mode the user has picked.</summary>
    AgentMode CurrentMode { get; }

    /// <summary>The target app as Skyfall sees it. While a request runs, the latest picture instead of a new one.</summary>
    Task<ScreenSnapshot> ObserveAsync(CancellationToken ct);

    /// <summary>Runs a request with <see cref="RequestOrigin.Automation"/>. Never called with Drive.</summary>
    Task<TaskResult> RunAsync(AutomationRequest request);

    void Stop(string reason);

    /// <summary>Switches the user's mode. Never called with Drive.</summary>
    void SetMode(AgentMode mode);
}

/// <summary>
/// Turns AI-tool calls (observe, run_task, task_status, stop, set_mode, act, point) into Skyfall
/// requests, and their results into plain replies. Free of any protocol library so it can be tested
/// on its own. The rules that make it safe to expose:
/// <list type="bullet">
/// <item>AI tools never get Drive (the real mouse and keyboard), not even when the user has allowed it.</item>
/// <item>One request at a time: a call made while anything runs gets "busy".</item>
/// <item><c>act</c> and <c>point</c> are single command lines sent as <see cref="TaskRequest.Lines"/>, so they still go through the gate.</item>
/// </list>
/// </summary>
public sealed class AutomationBridge(IAutomationBackend backend)
{
    public const int MaxTextLength = 2000;
    public const int MaxLineLength = 500;
    public const int MaxLabelLength = 120;
    private const int KeepTasks = 20;
    private const int MaxStepsShown = 40;

    public const string DriveRefusal =
        "AI tools can't use Drive mode: it moves the real mouse and keyboard. Use background, guide or dry_run.";
    public const string BusyReply = "busy: Skyfall is already working on something. Wait for it to finish, or call stop if an AI tool started it.";

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
        WriteIndented = false,
    };

    private readonly object _lock = new();
    private readonly Dictionary<string, Entry> _tasks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> _order = new();
    private Entry? _running;
    private bool _claimed;

    private sealed class Entry(string id, string text, AgentMode mode)
    {
        public string Id { get; } = id;
        public string Text { get; } = text;
        public AgentMode Mode { get; } = mode;
        public Guid? EngineId { get; set; }
        public SortedDictionary<int, StepInfo> Steps { get; } = [];
        public IReadOnlyList<PlanStep> Plan { get; set; } = [];
        public TaskResult? Result { get; set; }
    }

    // ---- modes ---------------------------------------------------------------------------

    /// <summary>
    /// The mode an AI-tool request runs in. No mode means the user's current one, except that Drive
    /// falls back to Background. Asking for Drive is refused.
    /// </summary>
    public static bool TryResolveMode(string? requested, AgentMode current, out AgentMode mode, out string? problem)
    {
        problem = null;
        if (string.IsNullOrWhiteSpace(requested))
        {
            mode = current == AgentMode.Drive ? AgentMode.Background : current;
            return true;
        }
        var key = requested.Trim().ToLowerInvariant().Replace('-', '_').Replace(' ', '_');
        switch (key)
        {
            case "background":
                mode = AgentMode.Background;
                return true;
            case "guide":
                mode = AgentMode.Guide;
                return true;
            case "dry_run" or "dryrun" or "preview":
                mode = AgentMode.DryRun;
                return true;
            case "drive":
                mode = current;
                problem = DriveRefusal;
                return false;
            default:
                mode = current;
                problem = $"Unknown mode '{requested}'. Use background, guide or dry_run.";
                return false;
        }
    }

    public static string ModeName(AgentMode mode) => mode switch
    {
        AgentMode.DryRun => "dry_run",
        _ => mode.ToString().ToLowerInvariant(),
    };

    // ---- tools ---------------------------------------------------------------------------

    public async Task<ToolReply> ObserveAsync(bool screenshot, CancellationToken ct)
    {
        var snap = await backend.ObserveAsync(ct).ConfigureAwait(false);
        var sb = new StringBuilder();
        var app = snap.App;
        sb.Append("App: ").AppendLine(app is null ? "(none)" : $"{app.DisplayName} ({app.ProcessName})");
        if (app?.WindowTitle is { Length: > 0 } title) sb.Append("Window: ").AppendLine(title);
        sb.Append("Mode: ").Append(ModeName(backend.CurrentMode)).Append(" · busy: ").AppendLine(backend.IsBusy ? "yes" : "no");
        if (snap.HeldReason is { } held)
        {
            // Held frames may show something that must not leave the PC: no picture, no elements.
            sb.Append("Screen held back: ").AppendLine(held);
            return new ToolReply(sb.ToString());
        }
        sb.Append("Screenshot: ").Append(snap.Frame.Width).Append('x').Append(snap.Frame.Height)
          .AppendLine(" pixels. Coordinates for act and point are in this space; elements are addressed as #N.");
        if (snap.Pointer is { } p) sb.Append("Pointer: ").Append(p.X).Append(',').Append(p.Y).AppendLine();
        sb.AppendLine("Elements:");
        sb.Append(snap.Elements.ToPrompt());
        return new ToolReply(sb.ToString(), screenshot ? snap.Frame.Jpeg : null);
    }

    /// <summary>Starts a request in the background and returns its id at once.</summary>
    public ToolReply RunTask(string? text, string? mode)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text)) return ToolReply.Error("Say what to do: text is empty.");
        if (text.Length > MaxTextLength) return ToolReply.Error($"The request is too long (over {MaxTextLength} characters).");
        if (!TryResolveMode(mode, backend.CurrentMode, out var resolved, out var problem)) return ToolReply.Error(problem!);

        var entry = new Entry(NewId(), text, resolved);
        if (!TryClaim(entry)) return ToolReply.Error(BusyReply);
        Remember(entry);
        _ = Task.Run(() => RunClaimedAsync(entry, new AutomationRequest(text, resolved)));
        return new ToolReply(Serialize(new
        {
            TaskId = entry.Id,
            State = "running",
            Mode = ModeName(resolved),
            Note = "Call task_status with this id to follow it. The user may be asked to approve steps on their screen.",
        }));
    }

    public ToolReply TaskStatus(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return ToolReply.Error("Give the task_id that run_task returned.");
        lock (_lock)
        {
            if (!_tasks.TryGetValue(id.Trim(), out var e)) return ToolReply.Error($"No task with id '{id}'. Only the last {KeepTasks} are kept.");
            var steps = (e.Result?.Steps ?? (IReadOnlyCollection<StepInfo>)e.Steps.Values).ToList();
            return new ToolReply(Serialize(new
            {
                TaskId = e.Id,
                State = e.Result is null ? "running" : "finished",
                Mode = ModeName(e.Mode),
                Request = e.Text,
                Outcome = e.Result?.Outcome,
                Summary = e.Result?.Summary,
                Answer = e.Result?.Answer,
                Plan = e.Plan.Count == 0 ? null : e.Plan.Select(p => new { p.Text, p.Done }),
                Steps = StepsOf(steps),
            }));
        }
    }

    /// <summary>Stops the request an AI tool started. A request the user started is theirs to stop.</summary>
    public ToolReply Stop()
    {
        lock (_lock)
        {
            if (_running is null)
                return new ToolReply(backend.IsBusy ? "The running request was started by the user, so only they can stop it." : "Nothing is running.");
        }
        backend.Stop("Stopped by an AI tool");
        return new ToolReply("Stopping.");
    }

    public ToolReply SetMode(string? mode)
    {
        if (string.IsNullOrWhiteSpace(mode)) return ToolReply.Error("Give a mode: background, guide or dry_run.");
        if (!TryResolveMode(mode, backend.CurrentMode, out var resolved, out var problem)) return ToolReply.Error(problem!);
        backend.SetMode(resolved);
        return new ToolReply($"Mode is now {ModeName(resolved)}.");
    }

    /// <summary>Runs one command line through the gate, in the current mode (never Drive), and waits for it.</summary>
    public async Task<ToolReply> ActAsync(string? line)
    {
        line = line?.Trim();
        if (string.IsNullOrEmpty(line)) return ToolReply.Error("Give one command line, like: click #3");
        if (line.Contains('\n') || line.Contains('\r')) return ToolReply.Error("act takes one command line. Call it once per line.");
        if (line.Length > MaxLineLength) return ToolReply.Error($"The line is too long (over {MaxLineLength} characters).");
        TryResolveMode(null, backend.CurrentMode, out var mode, out _);
        return await RunLinesAsync(line, mode, line).ConfigureAwait(false);
    }

    /// <summary>Points at a spot on the screen (Guide: draws, never acts).</summary>
    public async Task<ToolReply> PointAsync(int x, int y, string? label)
    {
        if (x < 0 || y < 0) return ToolReply.Error("x and y are screenshot pixels and can't be negative.");
        label = label?.Trim();
        if (label is { Length: > MaxLabelLength }) label = label[..MaxLabelLength];
        var line = string.IsNullOrEmpty(label) ? $"point {x} {y}" : $"point {x} {y} \"{Escape(label)}\"";
        return await RunLinesAsync(string.IsNullOrEmpty(label) ? "Point here" : $"Point at {label}", AgentMode.Guide, line).ConfigureAwait(false);
    }

    /// <summary>Feed every agent event here: it keeps the running task's steps for task_status.</summary>
    public void Observe(AgentEvent e)
    {
        lock (_lock)
        {
            if (_running is not { } entry) return;
            if (e is TaskStarted && entry.EngineId is null) entry.EngineId = e.TaskId;
            if (entry.EngineId != e.TaskId) return;
            switch (e)
            {
                case StepChanged s:
                    entry.Steps[s.Step.Index] = s.Step;
                    break;
                case PlanChanged p:
                    entry.Plan = p.Steps;
                    break;
            }
        }
    }

    // ---- running -------------------------------------------------------------------------

    private async Task<ToolReply> RunLinesAsync(string text, AgentMode mode, string line)
    {
        var entry = new Entry(NewId(), text, mode);
        if (!TryClaim(entry)) return ToolReply.Error(BusyReply);
        var result = await RunClaimedAsync(entry, new AutomationRequest(text, mode, [line])).ConfigureAwait(false);
        var failed = result.Outcome is TaskOutcome.Failed or TaskOutcome.Refused;
        return new ToolReply(Serialize(new
        {
            Mode = ModeName(mode),
            Outcome = result.Outcome,
            Summary = result.Summary,
            Answer = result.Answer,
            Steps = StepsOf(result.Steps),
        }), IsError: failed);
    }

    private async Task<TaskResult> RunClaimedAsync(Entry entry, AutomationRequest request)
    {
        TaskResult result;
        try
        {
            // Belt and braces: TryResolveMode never yields Drive, and this keeps it that way.
            result = request.Mode == AgentMode.Drive
                ? new TaskResult(TaskOutcome.Refused, DriveRefusal, [], TimeSpan.Zero)
                : await backend.RunAsync(request).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            result = new TaskResult(TaskOutcome.Failed, "Something went wrong: " + ex.Message, [], TimeSpan.Zero);
        }
        lock (_lock)
        {
            entry.Result = result;
            if (ReferenceEquals(_running, entry)) _running = null;
            _claimed = false;
        }
        return result;
    }

    private bool TryClaim(Entry entry)
    {
        lock (_lock)
        {
            if (_claimed || backend.IsBusy) return false;
            _claimed = true;
            _running = entry;
            return true;
        }
    }

    private void Remember(Entry entry)
    {
        lock (_lock)
        {
            _tasks[entry.Id] = entry;
            _order.Enqueue(entry.Id);
            while (_order.Count > KeepTasks) _tasks.Remove(_order.Dequeue());
        }
    }

    private static string NewId() => Guid.NewGuid().ToString("N")[..12];

    private static object[] StepsOf(IReadOnlyCollection<StepInfo> steps) =>
        steps.OrderBy(s => s.Index).TakeLast(MaxStepsShown)
             .Select(s => (object)new { N = s.Index + 1, s.Line, s.Description, State = s.State, s.Message })
             .ToArray();

    internal static string Escape(string text) =>
        text.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "").Replace("\n", " ");

    private static string Serialize(object value) => JsonSerializer.Serialize(value, Json);
}
