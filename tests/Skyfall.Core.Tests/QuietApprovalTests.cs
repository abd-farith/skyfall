using Skyfall.Core.Agent;
using Skyfall.Core.Providers;
using Skyfall.Core.Safety;

namespace Skyfall.Core.Tests;

/// <summary>Only important actions ask: saving, submitting, paying, sending, deleting, signing in. Ordinary clicks never do.</summary>
public class QuietApprovalTests
{
    private static GateDecision Assess(string line, Skyfall.Core.Screen.ScreenSnapshot snap, IDecider decider) =>
        new SafetyGate(decider, new HeuristicDecider()).AssessAsync(Fake.Cmd(line), Fake.Ctx(snap: snap), CancellationToken.None).GetAwaiter().GetResult();

    [Theory]
    [InlineData("button", "Next")]
    [InlineData("button", "Open")]
    [InlineData("button", "OK")]
    [InlineData("link", "Pricing")]
    [InlineData("menuitem", "View")]
    [InlineData("button", "Settings")]
    public void Ordinary_clicks_never_ask_even_if_the_risk_check_is_nervous(string role, string name)
    {
        var snap = Fake.Snapshot(Fake.El(1, role, name));
        Assert.Equal(Verdict.Allow, Assess("press #1", snap, new FixedDecider(0.99)).Verdict);
        Assert.Equal(Verdict.Allow, Assess("click 100 100", snap, new FixedDecider(0.99)).Verdict);
    }

    [Theory]
    [InlineData("Save")]
    [InlineData("Save changes")]
    [InlineData("Submit")]
    [InlineData("Pay now")]
    [InlineData("Place order")]
    [InlineData("Send")]
    [InlineData("Delete")]
    [InlineData("Sign in")]
    public void Important_actions_wait_for_an_explicit_allow(string name)
    {
        var d = Assess("press #1", Fake.Snapshot(Fake.El(1, "button", name)), new FixedDecider(0.0));
        Assert.Equal(Verdict.Confirm, d.Verdict);
        Assert.True(d.Critical, $"{name} should need an explicit Allow");
    }

    [Theory]
    [InlineData("press ctrl+s")]
    [InlineData("press ctrl+shift+s")]
    public void Saving_by_shortcut_asks(string line)
    {
        var d = Assess(line, Fake.Snapshot(), new FixedDecider(0.0));
        Assert.Equal(Verdict.Confirm, d.Verdict);
        Assert.True(d.Critical);
    }

    [Fact]
    public void An_unreadable_risk_answer_falls_back_instead_of_asking()
    {
        // A quick model that answers with no JSON (it thought and ran out of room) used to count as maximum risk.
        var decider = new ModelDecider(new ScriptedProvider(["I think this is probably fine"]));
        var d = Assess("click 500 500", Fake.Snapshot(), decider);
        Assert.Equal(Verdict.Allow, d.Verdict);
    }
}
