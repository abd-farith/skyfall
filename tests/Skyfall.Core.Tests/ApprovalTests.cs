using Skyfall.Core.Agent;
using Skyfall.Core.Commands;
using Skyfall.Core.Safety;
using Skyfall.Core.Screen;

namespace Skyfall.Core.Tests;

/// <summary>
/// Approvals that don't nag: ordinary risky steps go ahead after a short countdown unless cancelled;
/// critical ones (send, delete, pay, sign in, close, passwords, risky dialogs and commands) wait for Allow.
/// </summary>
public class ApprovalTests
{
    private static SafetyGate Gate(double risk = 0.1) => new(new FixedDecider(risk), new HeuristicDecider());

    private static async Task<GateDecision> Assess(string line, GateContext? ctx = null, double risk = 0.1) =>
        await Gate(risk).AssessAsync(Fake.Cmd(line), ctx ?? Fake.Ctx(), CancellationToken.None);

    private static ScreenSnapshot FileManager(params ElementInfo[] elements) =>
        new(Fake.Frame(), new ElementTable(elements, "File Explorer"), new AppInfo("explorer", "File Explorer", "Downloads", 7, 0), new PixelPoint(640, 360));

    // ---- which asks are critical ----

    [Theory]
    [InlineData("press alt+f4", "close")]
    [InlineData("press ctrl+w", "close")]
    [InlineData("press ctrl+enter", "send-chord")]
    [InlineData("press alt+s", "send-chord")]
    [InlineData("press shift+delete", "delete-chord")]
    public async Task Close_send_and_delete_chords_are_critical(string line, string rule)
    {
        var d = await Assess(line, Fake.Ctx(AgentMode.Drive));
        Assert.Equal(Verdict.Confirm, d.Verdict);
        Assert.Equal(rule, d.Rule);
        Assert.True(d.Critical);
    }

    [Fact]
    public async Task Deleting_files_in_a_file_manager_is_critical()
    {
        var d = await Assess("press delete", Fake.Ctx(AgentMode.Drive, FileManager(Fake.El(1, "listitem", "report.pdf", ElementFlags.Focused))));
        Assert.Equal("delete-files", d.Rule);
        Assert.True(d.Critical);
    }

    [Fact]
    public async Task System_chords_go_ahead()
    {
        var d = await Assess("press win+r", Fake.Ctx(AgentMode.Drive));
        Assert.Equal("system-chord", d.Rule);
        Assert.False(d.Critical);
    }

    [Theory]
    [InlineData("Send")]
    [InlineData("Delete conversation")]
    [InlineData("Pay now")]
    [InlineData("Place order")]
    [InlineData("Sign in")]
    [InlineData("Publish")]
    [InlineData("Eliminar")]
    [InlineData("Löschen")]
    [InlineData("Pagar")]
    [InlineData("Envoyer")]
    [InlineData("Close account")]
    [InlineData("Cancel subscription")]
    [InlineData("Confirm and publish")]
    [InlineData("Confirmar y enviar")]
    [InlineData("Accept and sign in")]
    public async Task Buttons_that_send_delete_pay_or_sign_in_are_critical(string name)
    {
        var d = await Assess("press #1", Fake.Ctx(snap: Fake.Snapshot(Fake.El(1, "button", name))));
        Assert.Equal("risky-element", d.Rule);
        Assert.True(d.Critical, $"\"{name}\" should wait for Allow");
    }

    [Theory]
    [InlineData("Confirm")]
    [InlineData("Accept")]
    [InlineData("Approve")]
    public async Task Milder_commit_words_go_ahead_outside_a_risky_dialog(string name)
    {
        var d = await Assess("press #1", Fake.Ctx(snap: Fake.Snapshot(Fake.El(1, "button", name))));
        Assert.Equal("risky-element", d.Rule);
        Assert.False(d.Critical);
    }

    [Theory]
    [InlineData("Close account")]
    [InlineData("Cancel subscription")]
    public void Ending_something_is_not_backing_out(string name) => Assert.False(RiskVocabulary.IsBackOut(name));

    [Theory]
    [InlineData("Cancel")]
    [InlineData("Close")]
    [InlineData("Not now")]
    public void Plain_back_out_buttons_still_back_out(string name) => Assert.True(RiskVocabulary.IsBackOut(name));

    [Fact]
    public async Task Confirm_inside_a_dialog_about_deleting_is_critical()
    {
        var el = Fake.El(1, "button", "Confirm", ElementFlags.InDialog, dialog: "Delete 3 files permanently?");
        var d = await Assess("press #1", Fake.Ctx(snap: Fake.Snapshot(el)));
        Assert.True(d.Critical);
    }

    [Fact]
    public async Task Answering_a_risky_dialog_is_critical()
    {
        var el = Fake.El(1, "button", "Yes", ElementFlags.InDialog, dialog: "Do you want to delete this?");
        var d = await Assess("press #1", Fake.Ctx(snap: Fake.Snapshot(el)));
        Assert.Equal("risky-dialog", d.Rule);
        Assert.True(d.Critical);
    }

    [Fact]
    public async Task Password_and_sensitive_fields_are_critical()
    {
        var pw = await Assess("type #1 \"hunter2\"", Fake.Ctx(snap: Fake.Snapshot(Fake.El(1, "edit", "Password", ElementFlags.TextInput | ElementFlags.Password))));
        Assert.Equal("password-field", pw.Rule);
        Assert.True(pw.Critical);
        var card = await Assess("type #1 \"4111\"", Fake.Ctx(snap: Fake.Snapshot(Fake.El(1, "edit", "Card number", ElementFlags.TextInput))));
        Assert.Equal("sensitive-field", card.Rule);
        Assert.True(card.Critical);
    }

    [Fact]
    public async Task Run_commands_that_ask_are_critical()
    {
        var d = await Assess("run \"Remove-Item .\\\\old.txt\"", Fake.Ctx(AgentMode.Drive));
        Assert.Equal("run-ask", d.Rule);
        Assert.True(d.Critical);
        Assert.True(d.AlwaysAsk);
    }

    [Fact]
    public async Task Ordinary_asks_go_ahead()
    {
        var risk = await Assess("click 500 300", Fake.Ctx(AgentMode.Drive), risk: 0.9);
        Assert.Equal("risk-score", risk.Rule);
        Assert.False(risk.Critical);

        var multi = await Assess("type \"line one\\nline two\"");
        Assert.Equal("multiline", multi.Rule);
        Assert.False(multi.Critical);

        var enter = await Assess("press enter", Fake.Ctx(snap: Fake.Snapshot(Fake.El(1, "edit", "Message", ElementFlags.TextInput | ElementFlags.Focused))));
        Assert.Equal("enter-in-field", enter.Rule);
        Assert.False(enter.Critical);

        var unknown = await Assess("press enter", Fake.Ctx(snap: Fake.Snapshot(Fake.El(1, "text", "Hello"))));
        Assert.Equal("focus-unknown", unknown.Rule);
        Assert.False(unknown.Critical);
    }

    [Fact]
    public void A_held_modifier_that_makes_a_close_chord_is_critical()
    {
        var gate = Gate();
        var ctx = Fake.Ctx(AgentMode.Drive);
        var order = new GateOrderState();
        gate.CheckInOrder(Fake.Cmd("hold alt"), GateDecision.Allow("t"), ctx, order);
        var f4 = Fake.Cmd("press f4");
        var d = gate.CheckInOrder(f4, GateDecision.Allow("navigation"), ctx, order);
        Assert.Equal("close", d.Rule);
        Assert.True(d.Critical);
    }

    [Fact]
    public async Task Turning_approvals_off_still_skips_ordinary_and_critical_asks_except_always_ask()
    {
        var off = Fake.Ctx(AgentMode.Drive, confirm: false);
        Assert.Equal(Verdict.Allow, (await Assess("press ctrl+enter", off)).Verdict);
        Assert.Equal(Verdict.Confirm, (await Assess("press alt+f4", off)).Verdict);
    }

    [Fact]
    public void Every_risk_word_has_a_meaning()
    {
        // A new risk word must be sorted on purpose: the fallback (spending money, critical) is only a safety net.
        foreach (var stem in RiskVocabulary.AllStems)
        {
            var kind = RiskVocabulary.KindOf(stem);
            if (kind == RiskVocabulary.RiskKind.Spends)
                Assert.True(RiskVocabulary.SpendStems.Contains(stem), $"\"{stem}\" isn't sorted into a kind");
        }
    }

    // ---- the request reaching the broker ----

    [Fact]
    public async Task A_critical_step_reaches_the_broker_as_wait_for_allow()
    {
        var snap = Fake.Snapshot(Fake.El(1, "button", "Send"));
        var h = new Harness(new ScriptedProvider(["press #1", "done \"Sent\""], ["done \"Sent\""]), snap, approve: true,
            options: new AgentOptions { SettleTimeout = TimeSpan.Zero, ConfirmCountdown = TimeSpan.FromSeconds(60), GoAheadCountdown = TimeSpan.FromSeconds(8) });
        await h.Run("send it");
        var asked = Assert.Single(h.Broker.Asked);
        Assert.False(asked.ProceedOnTimeout);
        Assert.Equal(TimeSpan.FromSeconds(60), asked.Countdown);
    }

    [Fact]
    public async Task An_ordinary_risky_step_reaches_the_broker_as_go_ahead()
    {
        var h = new Harness(new ScriptedProvider(["click 500 300", "done \"Clicked\""], ["done \"Clicked\""]), approve: true,
            decider: new FixedDecider(0.9),
            options: new AgentOptions { SettleTimeout = TimeSpan.Zero, ConfirmCountdown = TimeSpan.FromSeconds(60), GoAheadCountdown = TimeSpan.FromSeconds(8), VerifyDone = false });
        await h.Run("click there", AgentMode.Drive);
        var asked = Assert.Single(h.Broker.Asked);
        Assert.True(asked.ProceedOnTimeout);
        Assert.Equal(TimeSpan.FromSeconds(8), asked.Countdown);
        Assert.Single(h.Executor.Ran);
    }

    [Fact]
    public async Task A_cancelled_go_ahead_step_does_not_run()
    {
        var h = new Harness(new ScriptedProvider(["click 500 300", "done"]), approve: false, decider: new FixedDecider(0.9));
        var r = await h.Run("click there", AgentMode.Drive);
        Assert.True(Assert.Single(h.Broker.Asked).ProceedOnTimeout);
        Assert.Empty(h.Executor.Ran);
        Assert.Equal(TaskOutcome.Stopped, r.Outcome);
    }

    [Fact]
    public async Task Dry_run_still_only_says_it_would_ask()
    {
        var snap = Fake.Snapshot(Fake.El(1, "button", "Send"));
        var h = new Harness(new ScriptedProvider(["press #1", "done"]), snap);
        var r = await h.Run("send it", AgentMode.DryRun);
        Assert.Empty(h.Broker.Asked);
        Assert.Empty(h.Executor.Ran);
        Assert.Contains(r.Steps, s => s.State == StepState.WouldRun && s.Message!.StartsWith("Would ask you first"));
    }

    [Fact]
    public async Task Nobody_to_ask_means_no_even_for_go_ahead()
    {
        var ask = new ConfirmRequest(Guid.NewGuid(), "Click", "risky", null, TimeSpan.FromSeconds(8), ProceedOnTimeout: true);
        Assert.False(await new DenyAllBroker().ConfirmAsync(ask, CancellationToken.None));
    }

    // ---- the pill's clock ----

    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(100);

    private static ApprovalAnswer RunOut(ApprovalCountdown c, double seconds, bool hovering = false)
    {
        var answer = ApprovalAnswer.Pending;
        for (var i = 0; i < seconds * 10; i++) answer = c.Tick(Tick, hovering);
        return answer;
    }

    [Fact]
    public void A_go_ahead_countdown_ends_in_yes()
    {
        var c = new ApprovalCountdown(TimeSpan.FromSeconds(8), proceedOnTimeout: true);
        Assert.Equal(8, c.SecondsLeft);
        Assert.Equal(ApprovalAnswer.Pending, RunOut(c, 7.5));
        Assert.Equal(ApprovalAnswer.Yes, RunOut(c, 0.6));
    }

    [Fact]
    public void A_critical_countdown_ends_in_no()
    {
        var c = new ApprovalCountdown(TimeSpan.FromSeconds(60), proceedOnTimeout: false);
        Assert.Equal(ApprovalAnswer.Pending, RunOut(c, 59.5));
        Assert.Equal(ApprovalAnswer.No, RunOut(c, 0.6));
    }

    [Fact]
    public void Hovering_pauses_the_countdown()
    {
        var c = new ApprovalCountdown(TimeSpan.FromSeconds(8), proceedOnTimeout: true);
        RunOut(c, 3);
        Assert.Equal(ApprovalAnswer.Pending, RunOut(c, 30, hovering: true));
        Assert.True(c.Paused);
        Assert.Equal(5, c.SecondsLeft);
        Assert.Equal(ApprovalAnswer.Yes, RunOut(c, 5.1));
    }

    [Fact]
    public void Cancel_before_the_end_is_no_and_the_clock_cannot_change_it()
    {
        var c = new ApprovalCountdown(TimeSpan.FromSeconds(8), proceedOnTimeout: true);
        RunOut(c, 2);
        Assert.Equal(ApprovalAnswer.No, c.Decide(false));
        Assert.Equal(ApprovalAnswer.No, RunOut(c, 10));
        Assert.Equal(ApprovalAnswer.No, c.Decide(true));
    }

    [Fact]
    public void Now_and_Allow_answer_yes_at_once()
    {
        var goAhead = new ApprovalCountdown(TimeSpan.FromSeconds(8), proceedOnTimeout: true);
        Assert.Equal(ApprovalAnswer.Yes, goAhead.Decide(true));
        var critical = new ApprovalCountdown(TimeSpan.FromSeconds(60), proceedOnTimeout: false);
        Assert.Equal(ApprovalAnswer.Yes, critical.Decide(true));
    }

    [Fact]
    public async Task Lines_into_a_document_just_go()
    {
        var doc = Fake.Ctx(AgentMode.Drive, Fake.Snapshot(Fake.El(1, "document", "Text editor", ElementFlags.TextInput | ElementFlags.MultiLine | ElementFlags.Focused)));
        var typed = await Assess("type \"Spaghetti\nPasta sauce\nParmesan\"", doc);
        Assert.Equal(Verdict.Allow, typed.Verdict);
        var enter = await Assess("press enter", doc);
        Assert.NotEqual("enter-in-field", enter.Rule);
    }

    [Fact]
    public async Task Lines_into_a_message_box_still_ask()
    {
        var chat = Fake.Ctx(AgentMode.Drive, Fake.Snapshot(Fake.El(1, "edit", "Type a message", ElementFlags.TextInput | ElementFlags.MultiLine | ElementFlags.Focused)));
        var typed = await Assess("type \"hi\nthere\"", chat);
        Assert.Equal("multiline", typed.Rule);
    }

    [Fact]
    public async Task Lines_after_clicking_into_a_document_just_go()
    {
        // The screen was read before the click: nothing had focus yet.
        var snap = Fake.Snapshot(Fake.El(1, "document", "Text editor", ElementFlags.TextInput | ElementFlags.MultiLine));
        var ctx = Fake.Ctx(AgentMode.Drive, snap);
        var gate = Gate();
        var state = new GateOrderState();
        var click = Fake.Cmd("click 140 112"); // inside #1 (100,100 80x24)
        gate.CheckInOrder(click, await gate.AssessAsync(click, ctx, default), ctx, state);
        var type = Fake.Cmd("type \"Spaghetti\nPasta sauce\"");
        var d = gate.CheckInOrder(type, await gate.AssessAsync(type, ctx, default), ctx, state);
        Assert.Equal(Verdict.Allow, d.Verdict);
    }
}
