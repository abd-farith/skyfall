namespace Skyfall.Core.Agent;

/// <summary>
/// Decides when real mouse and keyboard input should NOT stop a Drive task: while an approval card
/// is open (answering it means moving and clicking) and for a short grace period after it's answered,
/// while the hand comes back. Esc twice always stops, whatever this says.
/// </summary>
public sealed class TakeoverGuard(TimeSpan grace)
{
    private int _asking;
    private long _graceUntilTicks;

    public TakeoverGuard() : this(TimeSpan.FromSeconds(1.5)) { }

    public void BeginAsking() => Interlocked.Increment(ref _asking);

    public void EndAsking(DateTimeOffset now)
    {
        Interlocked.Exchange(ref _graceUntilTicks, (now + grace).UtcTicks);
        Interlocked.Decrement(ref _asking);
    }

    /// <summary>True when input at <paramref name="now"/> comes from answering a card, not from taking over.</summary>
    public bool Ignore(DateTimeOffset now) =>
        Volatile.Read(ref _asking) > 0 || now.UtcTicks < Interlocked.Read(ref _graceUntilTicks);
}
