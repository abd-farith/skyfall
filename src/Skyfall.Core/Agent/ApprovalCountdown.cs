namespace Skyfall.Core.Agent;

public enum ApprovalAnswer { Pending, Yes, No }

/// <summary>
/// The clock behind an approval pill. Hovering pauses it. When it runs out, a go-ahead step
/// (<see cref="ConfirmRequest.ProceedOnTimeout"/>) is a yes and a critical step is a no.
/// Cancel, Esc, Stop and closing are always a no; only the user's click or the clock gives a yes.
/// </summary>
public sealed class ApprovalCountdown(TimeSpan total, bool proceedOnTimeout)
{
    public TimeSpan Remaining { get; private set; } = total < TimeSpan.Zero ? TimeSpan.Zero : total;
    public bool ProceedOnTimeout { get; } = proceedOnTimeout;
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
            Answer = ProceedOnTimeout ? ApprovalAnswer.Yes : ApprovalAnswer.No;
        }
        return Answer;
    }

    /// <summary>The user answered (Allow / Now, or Cancel / Don't allow / Esc). The first answer wins.</summary>
    public ApprovalAnswer Decide(bool yes)
    {
        if (Answer == ApprovalAnswer.Pending) Answer = yes ? ApprovalAnswer.Yes : ApprovalAnswer.No;
        return Answer;
    }
}
