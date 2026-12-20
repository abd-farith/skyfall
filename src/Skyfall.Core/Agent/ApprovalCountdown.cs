namespace Skyfall.Core.Agent;

public enum ApprovalAnswer { Pending, Yes, No }

/// <summary>
/// The clock behind an approval pill. Hovering pauses it. Only the user's Allow is a yes: the clock running out,
/// Don't allow, Esc, Stop and closing are all a no.
/// </summary>
public sealed class ApprovalCountdown(TimeSpan total)
{
    public TimeSpan Remaining { get; private set; } = total < TimeSpan.Zero ? TimeSpan.Zero : total;
    public bool Paused { get; private set; }
    public ApprovalAnswer Answer { get; private set; }

    /// <summary>Whole seconds left, as shown on the pill.</summary>
    public int SecondsLeft => (int)Math.Ceiling(Remaining.TotalSeconds);

    /// <summary>Lets <paramref name="elapsed"/> pass, unless the pointer is over the pill.</summary>
    public ApprovalAnswer Tick(TimeSpan elapsed, bool hovering)
    {
        Paused = hovering;
        if (Answer != ApprovalAnswer.Pending || hovering) return Answer;
        Remaining -= elapsed;
        if (Remaining <= TimeSpan.Zero)
        {
            Remaining = TimeSpan.Zero;
            Answer = ApprovalAnswer.No;
        }
        return Answer;
    }

    /// <summary>The user answered (Allow, or Don't allow / Esc). The first answer wins.</summary>
    public ApprovalAnswer Decide(bool yes)
    {
        if (Answer == ApprovalAnswer.Pending) Answer = yes ? ApprovalAnswer.Yes : ApprovalAnswer.No;
        return Answer;
    }
}
