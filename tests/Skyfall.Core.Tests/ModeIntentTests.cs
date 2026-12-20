using Skyfall.Core.Agent;

namespace Skyfall.Core.Tests;

public class ModeIntentTests
{
    [Theory]
    [InlineData("How do I turn on dark mode?", AgentMode.Guide)]
    [InlineData("where is the export button", AgentMode.Guide)]
    [InlineData("show me how to add a column", AgentMode.Guide)]
    [InlineData("walk me through setting up a filter", AgentMode.Guide)]
    [InlineData("which menu has page setup", AgentMode.Guide)]
    [InlineData("what would you do to book this flight", AgentMode.DryRun)]
    [InlineData("dry run: delete the old drafts", AgentMode.DryRun)]
    [InlineData("show me what you would do", AgentMode.DryRun)]
    public void Wording_picks_the_mode_for_this_request(string text, AgentMode expected)
    {
        Assert.Equal(expected, ModeIntent.For(text, AgentMode.Background));
    }

    [Theory]
    [InlineData("turn on dark mode")]
    [InlineData("search for flights to Goa")]
    [InlineData("what's on my screen?")]   // a question to answer, not a how-to
    [InlineData("show me the weather")]    // "show me" alone is an action
    public void Ordinary_requests_keep_the_chosen_mode(string text)
    {
        Assert.Null(ModeIntent.For(text, AgentMode.Background));
    }

    [Fact]
    public void Never_moves_into_an_acting_mode_or_away_from_guide_and_dry_run()
    {
        Assert.Null(ModeIntent.For("how do I export", AgentMode.Guide));
        Assert.Null(ModeIntent.For("how do I export", AgentMode.DryRun));
        Assert.Equal(AgentMode.Guide, ModeIntent.For("how do I export", AgentMode.Drive));
    }
}
