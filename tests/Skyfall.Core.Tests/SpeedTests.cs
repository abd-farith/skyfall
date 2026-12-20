using Skyfall.Core.Agent;
using Skyfall.Core.Commands;
using Skyfall.Core.Providers;

namespace Skyfall.Core.Tests;

public class PlannerRouterTests
{
    [Theory]
    [InlineData(1, 0, 0, 0, false, null)]
    [InlineData(2, 2, 0, 0, false, "steps kept failing")]
    [InlineData(2, 0, 1, 0, false, "it repeated steps without effect")]
    [InlineData(1, 0, 0, 6, false, "the plan is long")]
    [InlineData(6, 0, 0, 0, false, "the task is taking many turns")]
    [InlineData(1, 0, 0, 0, true, "the result didn't look finished")]
    public void Escalates_only_when_the_task_shows_it_is_hard(int turn, int failed, int stuck, int planSteps, bool doubted, string? reason)
    {
        Assert.Equal(reason, PlannerRouter.ReasonToEscalate(turn, failed, stuck, planSteps, doubted));
    }

    [Fact]
    public void Moves_up_once_and_never_back_down()
    {
        var router = new PlannerRouter(canEscalate: true);
        Assert.Equal(PlannerTier.Fast, router.Tier);
        Assert.False(router.Escalate(null));
        Assert.True(router.Escalate("steps kept failing"));
        Assert.False(router.Escalate("the plan is long"));
        Assert.Equal(PlannerTier.Strong, router.Tier);
        Assert.Equal("steps kept failing", router.Reason);
        Assert.Equal(PlannerTier.Strong, new PlannerRouter(canEscalate: false).Tier);
    }
}

public class SpeedTests
{
    [Fact]
    public async Task The_quick_model_plans_and_the_strong_one_takes_over_when_steps_keep_failing()
    {
        var fast = new ScriptedProvider(["click 10 10"]) { Model = "quick" };
        var strong = new ScriptedProvider(["done \"Finished another way\""]) { Model = "strong" };
        var h = new Harness(fast, strong: strong);
        h.Executor.Behaviour = _ => ExecResult.Fail("Nothing happened");
        var r = await h.Run("click the thing");
        Assert.Equal(2, fast.Calls);    // two failing turns on the quick model
        Assert.Equal(1, strong.Calls);  // then the strong model finishes
        Assert.Equal(TaskOutcome.Completed, r.Outcome);
        Assert.Contains(h.Events, e => e is ModelText m && m.Text.StartsWith("Switching to the stronger model"));
        Assert.Contains("strong", r.Trace);
    }

    [Fact]
    public async Task A_confirmed_done_after_acting_needs_no_extra_planner_turn()
    {
        var provider = new ScriptedProvider(["click 10 10", "done \"Clicked\""]);
        var h = new Harness(provider, decider: new FixedDecider(0.1, done: 0.9));
        var r = await h.Run("press the blue button in the toolbar");
        Assert.Equal(1, provider.Calls);
        Assert.Equal(TaskOutcome.Completed, r.Outcome);
        Assert.Contains(h.Events, e => e is TaskVerified);
    }

    [Fact]
    public async Task One_model_setups_never_switch()
    {
        var provider = new ScriptedProvider(["click 10 10"], ["click 20 20"], ["done \"ok\""]);
        var h = new Harness(provider);
        h.Executor.Behaviour = _ => ExecResult.Fail("Nothing happened");
        await h.Run("click");
        Assert.DoesNotContain(h.Events, e => e is ModelText m && m.Text.StartsWith("Switching"));
    }
}

public class DryRunTests
{
    [Fact]
    public async Task Each_dry_run_step_leaves_a_numbered_marker()
    {
        var provider = new ScriptedProvider(["click 10 10", "click 50 60", "done \"Would click twice\""]);
        var h = new Harness(provider);
        await h.Run("press both buttons", AgentMode.DryRun);
        var markers = h.Events.OfType<InkRequested>().Select(i => i.Ink).OfType<Skyfall.Core.Commands.DrawCommand>().ToList();
        Assert.Equal(2, markers.Count);
        Assert.Equal([1, 2], markers.Select(m => m.Numbers[0]));
        Assert.Empty(h.Executor.Ran);
    }
}

public class DriveHandoffTests
{
    private static ExecResult BackgroundCantDrive(Command c, ExecContext ctx) =>
        ctx.Mode == AgentMode.Drive ? ExecResult.Success("input") : ExecResult.Fail("Dragging needs the real mouse") with { NeedsDrive = true };

    [Fact]
    public async Task With_drive_allowed_a_step_background_cant_do_is_done_once_with_the_mouse()
    {
        var provider = new ScriptedProvider(["drag 10 10 200 200"], ["done \"Moved it\""]);
        var h = new Harness(provider, options: new AgentOptions { SettleTimeout = TimeSpan.Zero, DriveHandoff = true });
        var modes = new List<AgentMode>();
        h.Executor.BehaviourWith = (c, ctx) => { modes.Add(ctx.Mode); return BackgroundCantDrive(c, ctx); };
        var r = await h.Run("move the card to the done column");
        Assert.Equal(TaskOutcome.Completed, r.Outcome);
        Assert.Equal([AgentMode.Background, AgentMode.Drive], modes);
        Assert.Empty(h.Broker.Asked); // no pill: it just does it
        Assert.Contains("real mouse and keyboard", provider.Prompts[1]);
    }

    [Fact]
    public async Task Without_drive_allowed_it_is_reported_instead()
    {
        var provider = new ScriptedProvider(["drag 10 10 200 200"], ["done \"Could not\""]);
        var h = new Harness(provider);
        h.Executor.BehaviourWith = BackgroundCantDrive;
        await h.Run("move the card");
        Assert.Empty(h.Broker.Asked);
        Assert.Contains("Background mode can't do this here", provider.Prompts[1]);
    }

    [Fact]
    public async Task Ai_tool_requests_never_get_the_mouse()
    {
        var provider = new ScriptedProvider(["drag 10 10 200 200"], ["done \"Could not\""]);
        var h = new Harness(provider, options: new AgentOptions { SettleTimeout = TimeSpan.Zero, DriveHandoff = true });
        h.Executor.BehaviourWith = BackgroundCantDrive;
        await h.Runner.RunAsync(new TaskRequest("move the card", AgentMode.Background, RequestOrigin.Automation));
        Assert.Empty(h.Broker.Asked);
    }
}

public class CommandsFirstTests
{
    [Fact]
    public async Task The_quick_model_always_thinks_briefly_whatever_the_effort_setting()
    {
        var fast = new ScriptedProvider(["done \"Nothing to do\""]) { Model = "quick" };
        var strong = new ScriptedProvider(["done \"Nothing to do\""]);
        var h = new Harness(fast, strong: strong, options: new AgentOptions { SettleTimeout = TimeSpan.Zero, Effort = Effort.Careful });
        await h.Run("check something");
        Assert.Equal(Effort.Fast, Assert.Single(fast.Efforts));
    }

    [Fact]
    public async Task Work_done_only_by_commands_needs_no_screen_check()
    {
        var provider = new ScriptedProvider(["run \"New-Item -ItemType Directory -Path Reports\"", "done \"Made Reports.\""]);
        var h = new Harness(provider, decider: new FixedDecider(0.1, done: 0.1)); // the screen check would doubt it
        h.Executor.Behaviour = c => ExecResult.Success("powershell", "exit 0");
        var r = await h.Run("make a Reports folder");
        Assert.Equal(TaskOutcome.Completed, r.Outcome);
        Assert.Equal(1, provider.Calls);
    }

    [Fact]
    public async Task The_planner_gets_the_pc_facts_and_commands_in_background()
    {
        var provider = new ScriptedProvider(["done \"ok\""]);
        var h = new Harness(provider, options: new AgentOptions { SettleTimeout = TimeSpan.Zero, ComputerFacts = "Desktop: D:\\OneDrive\\Desktop" });
        await h.Run("hi");
        Assert.Contains("D:\\OneDrive\\Desktop", provider.Systems[0]);
        Assert.Contains("run works here too", provider.Systems[0]);
    }
}
