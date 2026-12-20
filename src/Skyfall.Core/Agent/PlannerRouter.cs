namespace Skyfall.Core.Agent;

/// <summary>Which planner a turn uses: the vendor's quick model, or the strong one the user picked.</summary>
public enum PlannerTier { Fast, Strong }

/// <summary>
/// Plans with the quick model first (a few times faster per turn) and moves to the strong model for the
/// rest of the request once the task shows it is hard: steps keep failing, it got stuck, the plan is long,
/// it has taken many turns, or the result didn't look finished. It never moves back down mid-request.
/// </summary>
public sealed class PlannerRouter(bool canEscalate)
{
    public const int LongPlanSteps = 5;
    public const int LongTaskTurns = 6;

    public PlannerTier Tier { get; private set; } = canEscalate ? PlannerTier.Fast : PlannerTier.Strong;

    /// <summary>Why it moved to the strong model, or null while it hasn't.</summary>
    public string? Reason { get; private set; }

    /// <summary>The reason to move up after a turn like this one, or null to stay.</summary>
    public static string? ReasonToEscalate(int turn, int failedTurnsInRow, int stuck, int planSteps, bool doneDoubted) =>
        doneDoubted ? "the result didn't look finished"
        : stuck > 0 ? "it repeated steps without effect"
        : failedTurnsInRow >= 2 ? "steps kept failing"
        : planSteps > LongPlanSteps ? "the plan is long"
        : turn >= LongTaskTurns ? "the task is taking many turns"
        : null;

    /// <summary>Moves to the strong model. True only when this call moved it.</summary>
    public bool Escalate(string? reason)
    {
        if (reason is null || Tier == PlannerTier.Strong) return false;
        Tier = PlannerTier.Strong;
        Reason = reason;
        return true;
    }
}
