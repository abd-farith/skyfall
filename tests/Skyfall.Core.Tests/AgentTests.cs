using Skyfall.Core.Agent;
using Skyfall.Core.Commands;
using Skyfall.Core.Data;
using Skyfall.Core.Providers;
using Skyfall.Core.Screen;

namespace Skyfall.Core.Tests;

public class InstantTests
{
    private static readonly InstantContext Ctx = new(1280, 720, new PixelPoint(300, 400), null, DateTimeOffset.Now);
    private static readonly InstantContext Browser = Ctx with { App = new AppInfo("msedge", "Microsoft Edge", null, 1, 0) };

    [Theory]
    [InlineData("scroll down", "scroll 300 400 0 5")]
    [InlineData("Scroll down a bit.", "scroll 300 400 0 2")]
    [InlineData("please scroll up", "scroll 300 400 0 -5")]
    [InlineData("scroll down 2", "scroll 300 400 0 6")]
    [InlineData("next tab", "press ctrl+tab")]
    [InlineData("previous tab", "press ctrl+shift+tab")]
    [InlineData("zoom in", "press ctrl+plus")]
    [InlineData("undo", "press ctrl+z")]
    [InlineData("press ctrl+t", "press ctrl+t")]
    [InlineData("click", "click 300 400")]
    [InlineData("double click here", "double 300 400")]
    [InlineData("right click", "click 300 400 right")]
    [InlineData("type hello", "type \"hello\"")]
    [InlineData("type \"see you at 5, ok\"", "type \"see you at 5, ok\"")]
    [InlineData("open Notepad", "open \"Notepad\"")]
    [InlineData("open the Downloads folder", "open \"Downloads\"")]
    [InlineData("open example.com", "open \"https://example.com\"")]
    [InlineData("Open github.com/trending.", "open \"https://github.com/trending\"")]
    public void Matches(string said, string line)
    {
        var m = new InstantCommands().Match(said, Ctx);
        Assert.NotNull(m);
        Assert.Equal(line, Assert.Single(m!.Lines));
    }

    [Theory]
    [InlineData("type my address into the shipping field")]
    [InlineData("open the email from Sam and reply")]
    [InlineData("scroll down until you find the pricing table")]
    [InlineData("what's on my screen?")]
    [InlineData("go back")]  // only in a browser
    public void Leaves_real_tasks_to_the_model(string said)
    {
        Assert.Null(new InstantCommands().Match(said, Ctx));
    }

    [Theory]
    [InlineData("reopen closed tab", "press ctrl+shift+t")]
    [InlineData("go to the address bar", "press ctrl+l")]
    [InlineData("new window", "press ctrl+n")]
    public void More_browser_shortcuts_need_no_model(string said, string line)
    {
        Assert.Equal(line, new InstantCommands().Match(said, Browser)!.Lines[0]);
    }

    [Fact]
    public void Browser_only_commands()
    {
        Assert.Equal("press alt+left", new InstantCommands().Match("go back", Browser)!.Lines[0]);
        Assert.Equal(["press ctrl+f", "type \"pricing\""], new InstantCommands().Match("find pricing", Browser)!.Lines);
    }

    [Fact]
    public void Again_repeats_the_last_scroll_within_the_window()
    {
        var i = new InstantCommands();
        Assert.Null(i.Match("again", Ctx));
        i.Match("scroll down a lot", Ctx);
        Assert.Equal("scroll 300 400 0 15", i.Match("again", Ctx)!.Lines[0]);
        Assert.Equal("scroll 300 400 0 7", i.Match("a little more", Ctx)!.Lines[0]);
        Assert.Null(i.Match("again", Ctx with { Now = DateTimeOffset.Now.AddMinutes(1) }));
    }
}

public class AgentTests
{
    [Fact]
    public async Task Instant_command_runs_without_a_model()
    {
        var provider = new ScriptedProvider(["say \"should not be called\""]);
        var h = new Harness(provider);
        var r = await h.Run("scroll down");
        Assert.Equal(TaskOutcome.Completed, r.Outcome);
        Assert.Equal(0, provider.Calls);
        Assert.IsType<ScrollCommand>(Assert.Single(h.Executor.Ran));
    }

    [Fact]
    public async Task Planner_lines_run_in_order_and_done_ends_the_task()
    {
        var snap = Fake.Snapshot(Fake.El(1, "edit", "Search", ElementFlags.TextInput | ElementFlags.Search), Fake.El(2, "button", "Go", x: 300));
        var h = new Harness(new ScriptedProvider(["I'll search.", "type #1 \"Jev\"", "press #2", "done \"Searched\""], ["done \"Searched\""]), snap);
        var r = await h.Run("search for Jev");
        Assert.Equal(TaskOutcome.Completed, r.Outcome);
        Assert.Equal("Searched", r.Summary);
        Assert.Collection(h.Executor.Ran,
            c => Assert.Equal("Jev", Assert.IsType<TypeCommand>(c).Text),
            c => Assert.Equal(2, Assert.IsType<ElementPressCommand>(c).Element));
        Assert.Contains(h.Events, e => e is ModelText { Text: "I'll search." });
    }

    [Fact]
    public async Task Steps_name_controls_instead_of_numbers()
    {
        var snap = Fake.Snapshot(Fake.El(1, "edit", "Search", ElementFlags.TextInput | ElementFlags.Search), Fake.El(2, "button", "Go", x: 300));
        var h = new Harness(new ScriptedProvider(["type #1 \"Jev\"", "press #2", "done"]), snap);
        var r = await h.Run("search for Jev");
        Assert.Equal("Type \"Jev\" into “Search” field", r.Steps[0].Description);
        Assert.Equal("Press “Go” button", r.Steps[1].Description);
        Assert.Equal("press #2", r.Steps[1].Line);
    }

    [Fact]
    public async Task Dry_run_executes_nothing()
    {
        var h = new Harness(new ScriptedProvider(["click 10 10", "type \"x\"", "done"]));
        var r = await h.Run("do something", AgentMode.DryRun);
        Assert.Equal(TaskOutcome.Completed, r.Outcome);
        Assert.Empty(h.Executor.Ran);
        Assert.All(r.Steps, s => Assert.Equal(StepState.WouldRun, s.State));
    }

    [Fact]
    public async Task Declining_stops_the_task_and_skips_the_rest()
    {
        var snap = Fake.Snapshot(Fake.El(1, "button", "Send"));
        var h = new Harness(new ScriptedProvider(["press #1", "type \"after\"", "done"]), snap, approve: false);
        var r = await h.Run("send it");
        Assert.Equal(TaskOutcome.Stopped, r.Outcome);
        Assert.Empty(h.Executor.Ran);
        Assert.Single(h.Broker.Asked);
    }

    [Fact]
    public async Task Approving_runs_the_risky_step()
    {
        var snap = Fake.Snapshot(Fake.El(1, "button", "Send"));
        var h = new Harness(new ScriptedProvider(["press #1", "done \"Sent\""], ["done \"Sent\""]), snap, approve: true);
        var r = await h.Run("send it");
        Assert.Equal(TaskOutcome.Completed, r.Outcome);
        Assert.Single(h.Executor.Ran);
        Assert.Single(h.Broker.Asked);
    }

    [Fact]
    public async Task Refused_line_is_fed_back_and_the_rest_of_the_reply_skipped()
    {
        var provider = new ScriptedProvider(["type \"rm -rf /\"", "click 5 5"], ["done \"ok\""]);
        var h = new Harness(provider);
        var r = await h.Run("clean up");
        Assert.Empty(h.Executor.Ran);
        Assert.Equal(2, provider.Calls);
        Assert.Contains("refused", provider.Prompts[1]);
        Assert.Equal(TaskOutcome.Completed, r.Outcome);
    }

    [Fact]
    public async Task No_consent_means_no_request()
    {
        var provider = new ScriptedProvider(["done"]) { Vendor = Vendors.Anthropic };
        var h = new Harness(provider, consent: false);
        var r = await h.Run("summarize my screen");
        Assert.Equal(TaskOutcome.NeedsYou, r.Outcome);
        Assert.Equal(0, provider.Calls);
    }

    [Fact]
    public async Task Stuck_loops_end_the_task()
    {
        var h = new Harness(new ScriptedProvider(["click 10 10"]));
        h.Screen.Changes = false;
        var r = await h.Run("keep clicking");
        Assert.Equal(TaskOutcome.NeedsYou, r.Outcome);
        Assert.Contains("stuck", r.Summary);
    }

    [Fact]
    public async Task Stop_cancels_a_running_task()
    {
        var h = new Harness(new ScriptedProvider(["wait 5000", "done"]));
        var run = h.Run("wait a bit");
        await Task.Delay(200);
        h.Runner.Stop("Esc twice");
        var r = await run;
        Assert.Equal(TaskOutcome.Stopped, r.Outcome);
        Assert.Equal("Esc twice", r.Summary);
        Assert.True(h.Executor.Releases > 0);
    }

    [Fact]
    public async Task One_task_at_a_time()
    {
        var h = new Harness(new ScriptedProvider(["wait 2000", "done"]));
        var first = h.Run("one");
        await Task.Delay(100);
        var second = await h.Run("two");
        Assert.Equal(TaskOutcome.Refused, second.Outcome);
        h.Runner.Stop("test");
        await first;
    }

    [Fact]
    public async Task Questions_are_answered_with_say()
    {
        var h = new Harness(new ScriptedProvider(["say \"It's 3 pm.\"", "done"]));
        var r = await h.Run("what time is it?");
        Assert.Equal(TaskOutcome.Answered, r.Outcome);
        Assert.Equal("It's 3 pm.", r.Answer);
    }

    [Fact]
    public async Task Done_is_checked_against_the_screen()
    {
        var provider = new ScriptedProvider(["click 10 10", "done \"finished\""], ["click 20 20", "done \"really finished\""]);
        var h = new Harness(provider, decider: new FixedDecider(0.1, done: 0.2));
        var r = await h.Run("do the thing");
        // The quick model checks the screen after done: the first is doubted once, the second accepted.
        Assert.Equal(2, provider.Calls);
        Assert.Equal(TaskOutcome.Completed, r.Outcome);
    }

    [Fact]
    public async Task Background_failure_that_needs_drive_is_reported()
    {
        var h = new Harness(new ScriptedProvider(["click 10 10"], ["done"]));
        h.Executor.Behaviour = _ => ExecResult.Fail("No accessible control there.") with { NeedsDrive = true };
        await h.Run("click it");
        var failed = h.Events.OfType<StepChanged>().Last(e => e.Step.State == StepState.Failed);
        Assert.Contains("Background mode", failed.Step.Message);
    }

    [Fact]
    public async Task Demo_provider_only_points_in_guide_mode()
    {
        var snap = Fake.Snapshot(Fake.El(1, "edit", "Search", ElementFlags.TextInput | ElementFlags.Search), Fake.El(2, "button", "Settings", x: 300));
        var h = new Harness(new DemoProvider { LineDelay = TimeSpan.Zero }, snap);
        var r = await h.Run("how do I find the settings?", AgentMode.Guide);
        Assert.Equal(TaskOutcome.Answered, r.Outcome);
        Assert.Empty(h.Executor.Ran);
        Assert.DoesNotContain(r.Steps, s => s.State == StepState.Refused);
        var ink = Assert.Single(h.Events.OfType<InkRequested>());
        Assert.Equal(2, Assert.IsType<PointCommand>(ink.Ink).Element);
    }

    [Fact]
    public async Task Demo_provider_searches_offline()
    {
        var snap = Fake.Snapshot(Fake.El(1, "edit", "Search", ElementFlags.TextInput | ElementFlags.Search), Fake.El(2, "button", "Search", x: 300));
        var h = new Harness(new DemoProvider { LineDelay = TimeSpan.Zero }, snap);
        var r = await h.Run("search for Jev");
        Assert.Equal(TaskOutcome.Completed, r.Outcome);
        Assert.Equal(2, h.Executor.Ran.Count);
    }
}

public class DataTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("skyfall-test").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public void History_saves_searches_and_deletes()
    {
        using var store = new HistoryStore(Path.Combine(_dir, "h.db"));
        var req = new TaskRequest("search for Jev in the directory", AgentMode.Background);
        var step = new StepInfo(req.Id, 0, "type #1 \"Jev\"", "Type \"Jev\" into #1", StepState.Done);
        store.Save(TaskRecord.From(req, "demo:scripted", new TaskResult(TaskOutcome.Completed, "Found Jev", [step], TimeSpan.FromSeconds(2)), DateTimeOffset.Now));
        var other = new TaskRequest("open notepad", AgentMode.Drive);
        store.Save(TaskRecord.From(other, "instant", new TaskResult(TaskOutcome.Completed, "Opened", [], TimeSpan.Zero), DateTimeOffset.Now));

        Assert.Equal(2, store.Recent().Count);
        var hit = Assert.Single(store.Search("directory"));
        Assert.Equal(req.Id, hit.Id);
        Assert.Single(hit.Steps);
        Assert.Single(store.Search("Jev"));
        store.Delete(req.Id);
        Assert.Empty(store.Search("Jev"));
        Assert.Single(store.Recent());
    }

    [Fact]
    public void Memory_refuses_secrets_and_deletes_items()
    {
        var m = new MemoryStore(Path.Combine(_dir, "m.json"));
        Assert.Null(m.Add("I prefer dark mode"));
        Assert.NotNull(m.Add("my password is hunter2"));
        Assert.NotNull(m.Add("card 4111 1111 1111 1111"));
        var item = Assert.Single(m.Items);
        m.Remove(item.Id);
        Assert.Empty(new MemoryStore(Path.Combine(_dir, "m.json")).Items);
    }

    [Fact]
    public void App_notes_are_per_app()
    {
        var n = new AppNotesStore(Path.Combine(_dir, "n.json"));
        Assert.Null(n.Add("outlook", "Sign emails with 'Best, Sam'"));
        Assert.Single(n.For(new AppInfo("OUTLOOK", "Outlook", null, 1, 0)));
        Assert.Empty(n.For(new AppInfo("notepad", "Notepad", null, 1, 0)));
    }

    [Fact]
    public void Settings_round_trip_and_consent()
    {
        var path = Path.Combine(_dir, "s.json");
        var s = new SettingsStore(path);
        s.Update(x =>
        {
            x.Planner = "anthropic:claude-opus-5-5";
            x.ConsentedCompanies.Add("Anthropic");
        });
        var again = new SettingsStore(path);
        Assert.Equal("anthropic:claude-opus-5-5", again.Current.Planner);
        Assert.True(again.HasConsent("anthropic"));
        Assert.False(again.HasConsent("OpenAI"));
        Assert.Equal(["Anthropic"], again.RecipientsFor(again.Current));
    }

    [Fact]
    public void Broken_settings_file_starts_fresh()
    {
        var path = Path.Combine(_dir, "bad.json");
        File.WriteAllText(path, "{ not json");
        Assert.Equal("demo:scripted", new SettingsStore(path).Current.Planner);
    }
}
