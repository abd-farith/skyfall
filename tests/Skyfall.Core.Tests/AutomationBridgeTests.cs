using System.Text.Json;
using Skyfall.Core.Agent;
using Skyfall.Core.Automation;
using Skyfall.Core.Screen;

namespace Skyfall.Core.Tests;

/// <summary>Stands in for the app: records what reaches the request path.</summary>
internal sealed class FakeBackend : IAutomationBackend
{
    public bool Busy;
    public AgentMode Mode = AgentMode.Background;
    public ScreenSnapshot Snapshot = Fake.Snapshot(Fake.El(1, "button", "Save"));
    public List<AutomationRequest> Requests { get; } = [];
    public List<AgentMode> ModesSet { get; } = [];
    public List<string> Stops { get; } = [];
    public TaskCompletionSource<TaskResult>? Hold;
    public Func<AutomationRequest, Task<TaskResult>>? Runner;

    public bool IsBusy => Busy;
    public AgentMode CurrentMode => Mode;
    public Task<ScreenSnapshot> ObserveAsync(CancellationToken ct) => Task.FromResult(Snapshot);

    public Task<TaskResult> RunAsync(AutomationRequest request)
    {
        lock (Requests) Requests.Add(request);
        if (Runner is not null) return Runner(request);
        if (Hold is not null) return Hold.Task;
        return Task.FromResult(new TaskResult(TaskOutcome.Completed, "Done it", [], TimeSpan.FromSeconds(1), "the answer"));
    }

    public void Stop(string reason) => Stops.Add(reason);
    public void SetMode(AgentMode mode) => ModesSet.Add(mode);
}

public class AutomationBridgeTests
{
    private static JsonElement Json(ToolReply r) => JsonDocument.Parse(r.Text).RootElement;

    private static async Task<JsonElement> WaitFinished(AutomationBridge bridge, string id)
    {
        for (var i = 0; i < 200; i++)
        {
            var status = Json(bridge.TaskStatus(id));
            if (status.GetProperty("state").GetString() == "finished") return status;
            await Task.Delay(10);
        }
        throw new TimeoutException("task never finished");
    }

    // ---- modes and Drive -------------------------------------------------------------------

    [Theory]
    [InlineData("background", AgentMode.Background)]
    [InlineData("Guide", AgentMode.Guide)]
    [InlineData("dry_run", AgentMode.DryRun)]
    [InlineData("dry-run", AgentMode.DryRun)]
    [InlineData("dry run", AgentMode.DryRun)]
    public void Modes_map_by_name(string name, AgentMode expected)
    {
        Assert.True(AutomationBridge.TryResolveMode(name, AgentMode.Background, out var mode, out _));
        Assert.Equal(expected, mode);
    }

    [Theory]
    [InlineData("drive")]
    [InlineData("DRIVE")]
    [InlineData(" drive ")]
    public void Drive_is_refused_by_name(string name)
    {
        Assert.False(AutomationBridge.TryResolveMode(name, AgentMode.Drive, out _, out var problem));
        Assert.Contains("Drive", problem);
    }

    [Fact]
    public void Run_task_in_drive_is_refused_even_when_the_user_has_drive_on()
    {
        // The user is in Drive (so they have allowed it): an AI tool still can't use it.
        var backend = new FakeBackend { Mode = AgentMode.Drive };
        var r = new AutomationBridge(backend).RunTask("open my email", "drive");
        Assert.True(r.IsError);
        Assert.Contains("Drive", r.Text);
        Assert.Empty(backend.Requests);
    }

    [Fact]
    public async Task No_mode_while_the_user_is_in_drive_runs_in_background()
    {
        var backend = new FakeBackend { Mode = AgentMode.Drive };
        var bridge = new AutomationBridge(backend);
        var id = Json(bridge.RunTask("open my email", null)).GetProperty("task_id").GetString()!;
        await WaitFinished(bridge, id);
        Assert.Equal(AgentMode.Background, Assert.Single(backend.Requests).Mode);
    }

    [Fact]
    public async Task Act_while_the_user_is_in_drive_runs_in_background()
    {
        var backend = new FakeBackend { Mode = AgentMode.Drive };
        await new AutomationBridge(backend).ActAsync("press ctrl+s");
        Assert.Equal(AgentMode.Background, Assert.Single(backend.Requests).Mode);
    }

    [Fact]
    public void Set_mode_drive_is_refused_and_never_reaches_the_app()
    {
        var backend = new FakeBackend();
        var r = new AutomationBridge(backend).SetMode("drive");
        Assert.True(r.IsError);
        Assert.Empty(backend.ModesSet);
    }

    [Fact]
    public void Set_mode_switches_other_modes()
    {
        var backend = new FakeBackend();
        var r = new AutomationBridge(backend).SetMode("guide");
        Assert.False(r.IsError);
        Assert.Equal([AgentMode.Guide], backend.ModesSet);
    }

    // ---- tool → request mapping ------------------------------------------------------------

    [Fact]
    public async Task Run_task_maps_to_a_request_and_reports_its_result()
    {
        var backend = new FakeBackend();
        var bridge = new AutomationBridge(backend);
        var started = bridge.RunTask("  rename the file to report.pdf ", "dry_run");
        Assert.False(started.IsError);
        var id = Json(started).GetProperty("task_id").GetString()!;

        var status = await WaitFinished(bridge, id);
        var req = Assert.Single(backend.Requests);
        Assert.Equal("rename the file to report.pdf", req.Text);
        Assert.Equal(AgentMode.DryRun, req.Mode);
        Assert.Null(req.Lines);
        Assert.Equal("completed", status.GetProperty("outcome").GetString());
        Assert.Equal("Done it", status.GetProperty("summary").GetString());
        Assert.Equal("the answer", status.GetProperty("answer").GetString());
        Assert.Equal("dry_run", status.GetProperty("mode").GetString());
    }

    [Fact]
    public void Empty_or_long_requests_are_refused()
    {
        var backend = new FakeBackend();
        var bridge = new AutomationBridge(backend);
        Assert.True(bridge.RunTask("  ", null).IsError);
        Assert.True(bridge.RunTask(new string('a', AutomationBridge.MaxTextLength + 1), null).IsError);
        Assert.True(bridge.RunTask("do it", "turbo").IsError);
        Assert.Empty(backend.Requests);
    }

    [Fact]
    public void Unknown_task_id_is_an_error()
    {
        Assert.True(new AutomationBridge(new FakeBackend()).TaskStatus("nope").IsError);
    }

    [Fact]
    public async Task Act_sends_exactly_one_line()
    {
        var backend = new FakeBackend { Mode = AgentMode.Guide };
        await new AutomationBridge(backend).ActAsync("  type #4 \"hello\"  ");
        var req = Assert.Single(backend.Requests);
        Assert.Equal(["type #4 \"hello\""], req.Lines);
        Assert.Equal(AgentMode.Guide, req.Mode);
    }

    [Theory]
    [InlineData("press #1\npress #2")]
    [InlineData("press #1\rpress #2")]
    [InlineData("")]
    public async Task Act_refuses_anything_but_one_line(string line)
    {
        var backend = new FakeBackend();
        var r = await new AutomationBridge(backend).ActAsync(line);
        Assert.True(r.IsError);
        Assert.Empty(backend.Requests);
    }

    [Fact]
    public async Task Point_is_a_guide_request_with_an_escaped_label()
    {
        var backend = new FakeBackend { Mode = AgentMode.Background };
        await new AutomationBridge(backend).PointAsync(120, 45, "Save \"now\"\nplease");
        var req = Assert.Single(backend.Requests);
        Assert.Equal(AgentMode.Guide, req.Mode);
        Assert.Equal(["point 120 45 \"Save \\\"now\\\" please\""], req.Lines);
    }

    [Fact]
    public async Task Point_without_a_label()
    {
        var backend = new FakeBackend();
        await new AutomationBridge(backend).PointAsync(1, 2, null);
        Assert.Equal(["point 1 2"], Assert.Single(backend.Requests).Lines);
        Assert.True((await new AutomationBridge(backend).PointAsync(-1, 2, null)).IsError);
    }

    // ---- one at a time -----------------------------------------------------------------------

    [Fact]
    public async Task A_second_call_while_one_runs_is_busy()
    {
        var backend = new FakeBackend { Hold = new TaskCompletionSource<TaskResult>() };
        var bridge = new AutomationBridge(backend);
        var id = Json(bridge.RunTask("first", null)).GetProperty("task_id").GetString()!;

        var second = bridge.RunTask("second", null);
        var act = await bridge.ActAsync("press ctrl+s");
        Assert.StartsWith("busy", second.Text);
        Assert.StartsWith("busy", act.Text);
        Assert.Equal("running", Json(bridge.TaskStatus(id)).GetProperty("state").GetString());

        backend.Hold.SetResult(new TaskResult(TaskOutcome.Completed, "ok", [], TimeSpan.Zero));
        await WaitFinished(bridge, id);
        Assert.False(bridge.RunTask("third", null).IsError);
    }

    [Fact]
    public async Task The_users_own_request_makes_it_busy_and_isnt_stopped_by_an_ai_tool()
    {
        var backend = new FakeBackend { Busy = true };
        var bridge = new AutomationBridge(backend);
        Assert.StartsWith("busy", bridge.RunTask("go", null).Text);
        Assert.StartsWith("busy", (await bridge.ActAsync("press #1")).Text);
        bridge.Stop();
        Assert.Empty(backend.Stops);
        Assert.Empty(backend.Requests);
    }

    [Fact]
    public void Stop_stops_the_task_an_ai_tool_started()
    {
        var backend = new FakeBackend { Hold = new TaskCompletionSource<TaskResult>() };
        var bridge = new AutomationBridge(backend);
        bridge.RunTask("first", null);
        bridge.Stop();
        Assert.Single(backend.Stops);
        backend.Hold.SetResult(new TaskResult(TaskOutcome.Stopped, "Stopped", [], TimeSpan.Zero));
    }

    [Fact]
    public void Steps_of_the_running_task_show_in_its_status()
    {
        var backend = new FakeBackend { Hold = new TaskCompletionSource<TaskResult>() };
        var bridge = new AutomationBridge(backend);
        var id = Json(bridge.RunTask("first", null)).GetProperty("task_id").GetString()!;
        var engineId = Guid.NewGuid();
        bridge.Observe(new TaskStarted(engineId, new TaskRequest("first", AgentMode.Background), "demo"));
        bridge.Observe(new StepChanged(engineId, new StepInfo(engineId, 0, "press #1", "Press Save", StepState.Done)));
        bridge.Observe(new StepChanged(Guid.NewGuid(), new StepInfo(Guid.Empty, 0, "other", "Someone else's", StepState.Done)));

        var step = Assert.Single(Json(bridge.TaskStatus(id)).GetProperty("steps").EnumerateArray());
        Assert.Equal("press #1", step.GetProperty("line").GetString());
        Assert.Equal("done", step.GetProperty("state").GetString());
        backend.Hold.SetResult(new TaskResult(TaskOutcome.Completed, "ok", [], TimeSpan.Zero));
    }

    // ---- observe ---------------------------------------------------------------------------

    [Fact]
    public async Task Observe_gives_the_app_the_frame_size_and_the_element_list()
    {
        var backend = new FakeBackend();
        var bridge = new AutomationBridge(backend);
        var r = await bridge.ObserveAsync(screenshot: true, CancellationToken.None);
        Assert.Contains("FixtureApp (fixtureapp)", r.Text);
        Assert.Contains("1280x720", r.Text);
        Assert.Contains("#1 button \"Save\"", r.Text);
        Assert.NotNull(r.Jpeg);
        Assert.Null((await bridge.ObserveAsync(screenshot: false, CancellationToken.None)).Jpeg);
    }

    [Fact]
    public async Task Observe_never_shows_a_password_value()
    {
        var backend = new FakeBackend();
        backend.Snapshot = backend.Snapshot with
        {
            Elements = new ElementTable([new ElementInfo(1, "edit", "Password", "hunter2", new(10, 10, 80, 20), ElementFlags.Password)], "App"),
        };
        var r = await new AutomationBridge(backend).ObserveAsync(true, CancellationToken.None);
        Assert.DoesNotContain("hunter2", r.Text);
        Assert.Contains("(password)", r.Text);
    }

    [Fact]
    public async Task A_held_screen_sends_no_picture_and_no_elements()
    {
        var backend = new FakeBackend();
        backend.Snapshot = backend.Snapshot with { HeldReason = "A password field couldn't be hidden" };
        var r = await new AutomationBridge(backend).ObserveAsync(true, CancellationToken.None);
        Assert.Null(r.Jpeg);
        Assert.Contains("held back", r.Text);
        Assert.DoesNotContain("Save", r.Text);
    }
}

/// <summary>AI-tool calls run through the real <see cref="AgentRunner"/>: same gate, same approvals.</summary>
public class AutomationThroughTheGateTests
{
    private static (AutomationBridge Bridge, Harness H, List<TaskRequest> Seen) Wire(ScreenSnapshot? snap = null, AgentMode current = AgentMode.Background)
    {
        var h = new Harness(new ScriptedProvider(["done \"planner\""]), snap);
        var seen = new List<TaskRequest>();
        var backend = new FakeBackend
        {
            Mode = current,
            Runner = req =>
            {
                var request = new TaskRequest(req.Text, req.Mode, RequestOrigin.Automation, Lines: req.Lines);
                seen.Add(request);
                return h.Runner.RunAsync(request);
            },
        };
        return (new AutomationBridge(backend), h, seen);
    }

    [Fact]
    public async Task A_never_type_line_is_refused_and_never_reaches_the_executor()
    {
        var (bridge, h, seen) = Wire();
        var r = await bridge.ActAsync("type \"rm -rf /\"");
        Assert.True(r.IsError);
        Assert.Empty(h.Executor.Ran);
        Assert.Contains(h.Events.OfType<StepChanged>(), e => e.Step.State == StepState.Refused);
        Assert.Equal(RequestOrigin.Automation, Assert.Single(seen).Origin);
    }

    [Fact]
    public async Task A_risky_line_waits_for_the_users_approval()
    {
        var snap = Fake.Snapshot(Fake.El(1, "button", "Delete account"));
        var (bridge, h, _) = Wire(snap);
        await bridge.ActAsync("press #1");
        Assert.Single(h.Broker.Asked);
    }

    [Fact]
    public async Task Run_is_refused_outside_drive_so_ai_tools_can_never_run_commands()
    {
        var (bridge, h, _) = Wire();
        var r = await bridge.ActAsync("run \"Get-Date\"");
        Assert.True(r.IsError);
        Assert.Empty(h.Executor.Ran);
    }

    [Fact]
    public async Task Point_draws_and_never_acts()
    {
        var (bridge, h, seen) = Wire();
        await bridge.PointAsync(200, 100, "here");
        Assert.Empty(h.Executor.Ran);
        Assert.Contains(h.Events, e => e is InkRequested);
        Assert.Equal(AgentMode.Guide, Assert.Single(seen).Mode);
    }

    [Fact]
    public async Task Nothing_reaches_the_runner_in_drive()
    {
        var (bridge, h, seen) = Wire(current: AgentMode.Drive);
        bridge.RunTask("anything", "drive");
        bridge.SetMode("drive");
        await bridge.ActAsync("press ctrl+s");
        Assert.All(seen, r => Assert.NotEqual(AgentMode.Drive, r.Mode));
        Assert.DoesNotContain(h.Events.OfType<TaskStarted>(), e => e.Request.Mode == AgentMode.Drive);
    }
}
