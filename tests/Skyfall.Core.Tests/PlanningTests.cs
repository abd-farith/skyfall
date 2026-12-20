using Skyfall.Core.Agent;
using Skyfall.Core.Commands;

namespace Skyfall.Core.Tests;

public class TaskPlanTests
{
    [Fact]
    public void Steps_are_numbered_ticked_and_rendered()
    {
        var plan = new TaskPlan();
        Assert.Equal(1, plan.Add("Open settings"));
        Assert.Equal(2, plan.Add("Turn on dark mode"));
        Assert.Equal(1, plan.Add("open settings")); // already listed
        Assert.Equal(1, plan.Complete("1"));
        Assert.Equal([2], plan.Open);
        var text = plan.Render();
        Assert.Contains("[x] 1. Open settings", text);
        Assert.Contains("[ ] 2. Turn on dark mode   <- now", text);
    }

    [Fact]
    public void Steps_can_be_named_by_their_text()
    {
        var plan = new TaskPlan();
        plan.Add("Search for flights to Goa");
        plan.Add("Pick the cheapest");
        Assert.Equal(2, plan.Complete("Pick the cheapest"));
        Assert.Equal(1, plan.Complete("Search for flights"));
        Assert.Null(plan.Complete("7"));
        Assert.Null(plan.Complete("Book a hotel"));
    }
}

public class PlanningTests
{
    [Fact]
    public async Task The_plan_comes_back_every_turn_with_its_ticks()
    {
        var provider = new ScriptedProvider(
            ["task add \"Click the first thing\"", "task add \"Click the second thing\"", "click 10 10", "task done 1"],
            ["click 20 20", "task done 2"],
            ["done \"Both clicked\""]);
        var h = new Harness(provider);
        var r = await h.Run("click both things");
        Assert.Equal(TaskOutcome.Completed, r.Outcome);
        Assert.Contains("[x] 1. Click the first thing", provider.Prompts[1]);
        Assert.Contains("[ ] 2. Click the second thing   <- now", provider.Prompts[1]);
        Assert.Contains("[x] 2. Click the second thing", provider.Prompts[2]);
        Assert.Contains(h.Events, e => e is PlanChanged { Steps.Count: 2 });
    }

    [Fact]
    public async Task Done_with_unticked_steps_is_sent_back_once()
    {
        var provider = new ScriptedProvider(
            ["task add \"First\"", "task add \"Second\"", "click 10 10", "task done 1", "done \"All done\""],
            ["click 20 20", "task done 2"],
            ["done \"All done\""]);
        var h = new Harness(provider);
        var r = await h.Run("do both");
        Assert.Equal(TaskOutcome.Completed, r.Outcome);
        Assert.Contains("isn't ticked off", provider.Prompts[1]);
        Assert.Equal(2, h.Executor.Ran.Count);
    }

    [Fact]
    public async Task Asking_instead_of_acting_is_sent_back_once()
    {
        var provider = new ScriptedProvider(
            ["say \"Which file do you want me to open?\"", "done"],
            ["click 10 10", "done \"Opened the newest file\""],
            ["done \"Opened the newest file\""]);
        var h = new Harness(provider);
        var r = await h.Run("open my latest report");
        Assert.Equal(TaskOutcome.Completed, r.Outcome);
        Assert.Contains("Don't ask the user", provider.Prompts[1]);
        Assert.Single(h.Executor.Ran);
    }

    [Fact]
    public async Task A_question_from_the_user_can_still_be_answered_with_a_question()
    {
        var provider = new ScriptedProvider(["say \"Do you mean the left or the right panel?\"", "done"]);
        var h = new Harness(provider);
        var r = await h.Run("what does this panel do?");
        Assert.Equal(1, provider.Calls);
        Assert.Equal(TaskOutcome.Answered, r.Outcome);
    }

    [Fact]
    public async Task Its_own_reasoning_is_kept_for_the_next_turn()
    {
        var provider = new ScriptedProvider(
            ["The search box is at the top; I'll click it first.", "click 10 10"],
            ["done \"Clicked\""]);
        var h = new Harness(provider);
        await h.Run("click the search box");
        Assert.Contains("→ (you) The search box is at the top; I'll click it first.", provider.Prompts[1]);
    }

    [Fact]
    public async Task Plan_lines_dont_use_up_the_actions_per_reply()
    {
        var lines = Enumerable.Range(1, 6).Select(i => $"task add \"Step {i}\"")
            .Concat(Enumerable.Range(1, 6).Select(i => $"click {i * 10} 10"))
            .ToArray();
        var provider = new ScriptedProvider(lines, ["done \"ok\""]);
        var h = new Harness(provider);
        await h.Run("six steps");
        Assert.Equal(6, h.Executor.Ran.OfType<ClickCommand>().Count());
    }
}
