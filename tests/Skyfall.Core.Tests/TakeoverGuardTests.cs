using Skyfall.Core.Agent;

namespace Skyfall.Core.Tests;

public class TakeoverGuardTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Input_counts_as_takeover_when_no_card_is_open()
    {
        var guard = new TakeoverGuard(TimeSpan.FromSeconds(1.5));
        Assert.False(guard.Ignore(T0));
    }

    [Fact]
    public void Moving_and_clicking_to_answer_a_card_is_not_a_takeover()
    {
        var guard = new TakeoverGuard(TimeSpan.FromSeconds(1.5));
        guard.BeginAsking();
        Assert.True(guard.Ignore(T0));
        Assert.True(guard.Ignore(T0.AddMinutes(1)));
    }

    [Fact]
    public void A_short_grace_after_answering_then_input_counts_again()
    {
        var guard = new TakeoverGuard(TimeSpan.FromSeconds(1.5));
        guard.BeginAsking();
        guard.EndAsking(T0);
        Assert.True(guard.Ignore(T0.AddSeconds(1)));
        Assert.False(guard.Ignore(T0.AddSeconds(2)));
    }

    [Fact]
    public void Overlapping_cards_keep_input_ignored_until_the_last_closes()
    {
        var guard = new TakeoverGuard(TimeSpan.Zero);
        guard.BeginAsking();
        guard.BeginAsking();
        guard.EndAsking(T0);
        Assert.True(guard.Ignore(T0.AddSeconds(5)));
        guard.EndAsking(T0.AddSeconds(5));
        Assert.False(guard.Ignore(T0.AddSeconds(6)));
    }
}
