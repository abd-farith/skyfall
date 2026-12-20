using Skyfall.Core.Commands;
using Skyfall.Core.Safety;
using Skyfall.Core.Screen;

namespace Skyfall.Core.Agent;

public enum AgentMode
{
    /// <summary>Plans and shows where it would act. Posts nothing.</summary>
    DryRun,
    /// <summary>Acts inside the target app through accessibility; your pointer never moves.</summary>
    Background,
    /// <summary>Uses the real mouse and keyboard. Touching them takes over.</summary>
    Drive,
    /// <summary>Explains, points and draws. Never clicks or types.</summary>
    Guide,
}

public enum AgentStatus { Idle, Listening, Thinking, Working, WaitingForYou, Paused, Error, Done }

public enum StepState { Planned, Checking, WaitingForYou, Running, Done, WouldRun, Failed, Refused, Declined, Skipped }

public enum TaskOutcome { Completed, Answered, Stopped, Failed, NeedsYou, Refused }

/// <summary>Where a request came from. Only <see cref="User"/> requests may ask for things like Drive mode.</summary>
public enum RequestOrigin { User, Voice, Routine, Replay, Automation }

public sealed record TaskRequest(
    string Text,
    AgentMode Mode,
    RequestOrigin Origin = RequestOrigin.User,
    /// <summary>Where the pointer was when the user asked (for "click here", "scroll down").</summary>
    ScreenPoint? Pointer = null,
    /// <summary>Earlier turns of the conversation, for follow-ups like "now the next one".</summary>
    string? Conversation = null,
    /// <summary>Limit attention to this part of the screen (region select & ask).</summary>
    ScreenRect? Region = null,
    /// <summary>Command lines to run as they are (insert an answer, replay, routines). They still go through the gate.</summary>
    IReadOnlyList<string>? Lines = null)
{
    public Guid Id { get; init; } = Guid.NewGuid();
}

/// <summary>Timings for one step, in milliseconds.</summary>
public sealed record StepTiming(int See = 0, int Think = 0, int Check = 0, int WaitForYou = 0, int Act = 0);

public sealed record StepInfo(
    Guid TaskId,
    int Index,
    string Line,
    string Description,
    StepState State,
    string? Message = null,
    StepTiming? Timing = null,
    ScreenPoint? Target = null,
    byte[]? Thumbnail = null,
    GateDecision? Gate = null);

/// <summary>Everything the UI hears about a running task.</summary>
public abstract record AgentEvent(Guid TaskId)
{
    public DateTimeOffset At { get; init; } = DateTimeOffset.Now;
}

public sealed record TaskStarted(Guid TaskId, TaskRequest Request, string Provider) : AgentEvent(TaskId);
public sealed record StatusChanged(Guid TaskId, AgentStatus Status, string Label) : AgentEvent(TaskId);
public sealed record StepChanged(Guid TaskId, StepInfo Step) : AgentEvent(TaskId);
public sealed record ModelText(Guid TaskId, string Text) : AgentEvent(TaskId);
public sealed record Spoken(Guid TaskId, string Text) : AgentEvent(TaskId);
public sealed record PlanStep(string Text, bool Done);
/// <summary>The screen was checked after "done" and the result is there ("landed and checked").</summary>
public sealed record TaskVerified(Guid TaskId) : AgentEvent(TaskId);
/// <summary>The model's checklist for the request changed.</summary>
public sealed record PlanChanged(Guid TaskId, IReadOnlyList<PlanStep> Steps) : AgentEvent(TaskId);
/// <summary>The companion should fly here. <see cref="Preview"/> means "about to act, waiting for the safety check".</summary>
public sealed record CompanionTarget(Guid TaskId, ScreenPoint Point, bool Preview, string? Label) : AgentEvent(TaskId);
public sealed record InkRequested(Guid TaskId, Command Ink, Frame Frame, ElementTable Elements) : AgentEvent(TaskId);
public sealed record TaskFinished(Guid TaskId, TaskOutcome Outcome, string Summary, TimeSpan Duration) : AgentEvent(TaskId);
public sealed record FramesHeld(Guid TaskId, string Reason) : AgentEvent(TaskId);
/// <summary>The picture the planner looked at for one turn (for the step timeline's thumbnails).</summary>
public sealed record FrameSeen(Guid TaskId, int Turn, Frame Frame) : AgentEvent(TaskId);

public sealed record TaskResult(TaskOutcome Outcome, string Summary, IReadOnlyList<StepInfo> Steps, TimeSpan Duration, string? Answer = null)
{
    /// <summary>Where the time went, one line for the log: per turn the planner tier and milliseconds spent looking, planning and settling.</summary>
    public string? Trace { get; init; }
}

/// <summary>Has the user agreed to share their screen with this company?</summary>
public interface IConsentChecker
{
    bool HasConsent(string company);
}

public sealed class AgentEventHub
{
    public event Action<AgentEvent>? Published;

    public void Publish(AgentEvent e)
    {
        var handlers = Published;
        if (handlers is null) return;
        foreach (var h in handlers.GetInvocationList().Cast<Action<AgentEvent>>())
        {
            try { h(e); }
            catch { /* a broken subscriber must never stop the agent */ }
        }
    }
}

/// <summary>Captures what the agent sees.</summary>
public interface IScreenSource
{
    /// <summary>The newest picture of the target, with its accessibility elements.</summary>
    Task<ScreenSnapshot> SnapshotAsync(SnapshotOptions options, CancellationToken ct);

    /// <summary>Waits until the screen changes, or the timeout passes. Returns true on a change.</summary>
    Task<bool> WaitForChangeAsync(TimeSpan timeout, CancellationToken ct);
}

/// <param name="MayReuseElements">Nothing has acted since the last snapshot, so if the screen is unchanged the element list can be reused.</param>
public sealed record SnapshotOptions(bool WithElements = true, PixelRect? Zoom = null, ScreenRect? Region = null, bool MayReuseElements = false);

public sealed record ExecResult(bool Ok, string? Message = null, string? Via = null)
{
    /// <summary>Background mode could not do it without real input; Drive mode could.</summary>
    public bool NeedsDrive { get; init; }
    /// <summary>The element changed since the model saw it.</summary>
    public bool Stale { get; init; }
    public static ExecResult Success(string? via = null, string? message = null) => new(true, message, via);
    public static ExecResult Fail(string message) => new(false, message);
}

public sealed record ExecContext(AgentMode Mode, ScreenSnapshot Snapshot, TaskRequest Request);

/// <summary>Turns commands into effects on the computer. One per mode.</summary>
public interface IExecutor
{
    Task<ExecResult> ExecuteAsync(Command command, ExecContext context, CancellationToken ct);

    /// <summary>Lets go of every held key and mouse button.</summary>
    void ReleaseAll();
}

/// <summary>
/// One approval. With <see cref="ProceedOnTimeout"/> the step goes ahead when <see cref="Countdown"/> ends unless
/// the user cancels; without it (critical steps) it waits for an explicit Allow and the end of the countdown means no.
/// </summary>
public sealed record ConfirmRequest(
    Guid TaskId,
    string Summary,
    string Reason,
    ScreenPoint? Target,
    TimeSpan Countdown,
    bool ProceedOnTimeout = false);

/// <summary>
/// Asks the user to approve one action. Cancelling, stopping or having no UI always means no; a countdown
/// running out means yes only for a <see cref="ConfirmRequest.ProceedOnTimeout"/> request.
/// </summary>
public interface IConfirmationBroker
{
    Task<bool> ConfirmAsync(ConfirmRequest request, CancellationToken ct);
}

/// <summary>Says no to everything. Used when there is nobody to ask.</summary>
public sealed class DenyAllBroker : IConfirmationBroker
{
    public Task<bool> ConfirmAsync(ConfirmRequest request, CancellationToken ct) => Task.FromResult(false);
}
