using Skyfall.Core.Commands;
using Skyfall.Core.Screen;

namespace Skyfall.Core.Safety;

/// <summary>A risk question about one command, with what the screen shows around it.</summary>
public sealed record RiskQuestion(
    string TaskText,
    Command Command,
    ElementInfo? Target,
    AppInfo? App,
    Frame? Frame)
{
    public static RiskQuestion For(Command command, GateContext ctx)
    {
        var elements = ctx.Snapshot?.Elements ?? ElementTable.Empty;
        ElementInfo? target = command switch
        {
            ElementPressCommand ep => elements[ep.Element],
            TypeCommand { Element: { } n } => elements[n],
            TypeCommand => elements.Focused,
            ClickCommand c => elements.HitTest(c.At),
            DragCommand d => elements.HitTest(d.From),
            PressCommand => elements.Focused,
            _ => null,
        };
        return new RiskQuestion(ctx.TaskText, command, target, ctx.Snapshot?.App, ctx.Snapshot?.Frame);
    }
}

/// <summary>A question about whether the task is finished.</summary>
public sealed record DoneQuestion(string TaskText, string Summary, ScreenSnapshot Snapshot);

/// <summary>
/// A fast judge for bounded questions, so the planner model only plans.
/// Answers are probabilities in [0, 1].
/// </summary>
public interface IDecider
{
    string Name { get; }

    /// <summary>How likely the command does something the user could not easily undo.</summary>
    Task<double> RiskAsync(RiskQuestion question, CancellationToken ct);

    /// <summary>How likely the task is finished, judging by the screen.</summary>
    Task<double> StepDoneAsync(DoneQuestion question, CancellationToken ct);
}

/// <summary>Offline heuristics. Used with no key, and whenever a model decider fails or is slow.</summary>
public sealed class HeuristicDecider : IDecider
{
    public string Name => "offline";

    public Task<double> RiskAsync(RiskQuestion q, CancellationToken ct)
    {
        double risk = q.Command switch
        {
            TypeCommand t when RiskVocabulary.HasSensitiveWord(t.Text) => 0.7,
            TypeCommand => 0.15,
            ClickCommand or ElementPressCommand when q.Target is null => 0.35,
            ClickCommand or ElementPressCommand => 0.2,
            DragCommand => 0.4,
            HoldMouseCommand => 0.4,
            PressCommand => 0.3,
            RunCommand => 0.45,
            _ => 0.1,
        };
        if (q.Target is not null && SafetyGate.NamesAnAction(q.Target) && RiskVocabulary.HasRiskWord(q.Target.Naming)) risk = Math.Max(risk, 0.9);
        if (q.Target?.Has(ElementFlags.InDialog) == true) risk = Math.Max(risk, 0.5);
        // A click with nothing to identify it, during a task that talks about sending or paying, asks first.
        if (q.Target is null && q.Command is ClickCommand && RiskVocabulary.HasRiskWord(q.TaskText)) risk = Math.Max(risk, 0.65);
        return Task.FromResult(risk);
    }

    public Task<double> StepDoneAsync(DoneQuestion q, CancellationToken ct) => Task.FromResult(0.6);
}
