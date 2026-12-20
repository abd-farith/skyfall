using System.Diagnostics;
using System.Threading.Channels;
using Skyfall.Core.Commands;
using Skyfall.Core.Providers;
using Skyfall.Core.Safety;
using Skyfall.Core.Screen;

namespace Skyfall.Core.Agent;

public sealed record AgentOptions
{
    // Enough room to finish real multi-step jobs on its own; stuck detection and Esc twice still end runaway tasks.
    public int MaxTurns { get; init; } = 20;
    public int MaxTurnsDrive { get; init; } = 25;
    /// <summary>Working time; time spent waiting for the user's approval doesn't count.</summary>
    public TimeSpan MaxDuration { get; init; } = TimeSpan.FromMinutes(8);
    public int MaxTokens { get; init; } = 2000;
    public int MaxCommandsPerTurn { get; init; } = 8;
    /// <summary>How long a critical approval waits for an explicit Allow before it counts as no.</summary>
    public TimeSpan ConfirmCountdown { get; init; } = TimeSpan.FromSeconds(60);
    /// <summary>The user has allowed Drive: a step Background can't do may be done once with the real mouse and keyboard.</summary>
    public bool DriveHandoff { get; init; }
    /// <summary>Facts about this PC for the planner (its folders, Windows version, default browser), or null.</summary>
    public string? ComputerFacts { get; init; }
    public bool ConfirmationsEnabled { get; init; } = true;
    public Effort Effort { get; init; } = Effort.Fast;
    /// <summary>Ask the decider whether the task is really done before accepting "done".</summary>
    public bool VerifyDone { get; init; } = true;
    public TimeSpan SettleTimeout { get; init; } = TimeSpan.FromMilliseconds(1500);
    /// <summary>True when only one app is captured (Private mode).</summary>
    public bool PrivateApp { get; init; }
}

/// <summary>
/// Runs one task at a time: instant commands first, then the planner loop. Every command, whatever
/// produced it, goes through <see cref="DispatchAsync"/>: safety gate, approval, then the executor.
/// </summary>
public sealed class AgentRunner(
    IScreenSource screen,
    Func<AgentMode, IExecutor> executors,
    IConfirmationBroker broker,
    SafetyGate gate,
    IDecider decider,
    AgentEventHub hub,
    Func<PlannerTier, IModelProvider> planner,
    IConsentChecker consent,
    IAgentContextSource context,
    Func<AgentOptions> options)
{
    private readonly IScreenSource _screen = screen;
    private readonly Func<AgentMode, IExecutor> _executors = executors;
    private readonly IConfirmationBroker _broker = broker;
    private readonly SafetyGate _gate = gate;
    private readonly IDecider _decider = decider;
    private readonly AgentEventHub _hub = hub;
    private readonly Func<PlannerTier, IModelProvider> _planner = planner;
    private readonly IConsentChecker _consent = consent;
    private readonly IAgentContextSource _context = context;
    private readonly Func<AgentOptions> _options = options;
    private readonly InstantCommands _instant = new();
    private readonly object _lock = new();
    private CancellationTokenSource? _current;
    private string? _stopReason;

    public bool IsBusy
    {
        get { lock (_lock) return _current is not null; }
    }

    /// <summary>Stops the running task (Esc twice, the Stop button, the user taking over).</summary>
    public void Stop(string reason)
    {
        lock (_lock)
        {
            if (_current is null) return;
            _stopReason ??= reason;
            _current.Cancel();
        }
    }

    public async Task<TaskResult> RunAsync(TaskRequest request, CancellationToken ct = default)
    {
        CancellationTokenSource cts;
        lock (_lock)
        {
            if (_current is not null)
                return new TaskResult(TaskOutcome.Refused, "Skyfall is already working on something. Stop it first.", [], TimeSpan.Zero);
            cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _current = cts;
            _stopReason = null;
        }

        var run = new Run(this, request, _options(), cts.Token);
        try
        {
            var result = await run.ExecuteAsync().ConfigureAwait(false);
            _hub.Publish(new StatusChanged(request.Id, result.Outcome is TaskOutcome.Completed or TaskOutcome.Answered ? AgentStatus.Done : result.Outcome == TaskOutcome.Stopped ? AgentStatus.Paused : AgentStatus.Error, result.Summary));
            _hub.Publish(new TaskFinished(request.Id, result.Outcome, result.Summary, result.Duration));
            return result;
        }
        finally
        {
            try { _executors(request.Mode).ReleaseAll(); } catch { /* best effort */ }
            lock (_lock)
            {
                _current = null;
                cts.Dispose();
            }
        }
    }

    private sealed class Run(AgentRunner owner, TaskRequest request, AgentOptions opts, CancellationToken ct)
    {
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly List<StepInfo> _steps = [];
        private readonly List<string> _history = [];
        private readonly List<string> _notes = [];
        private readonly List<string> _said = [];
        private readonly GateOrderState _order = new();
        private readonly TaskPlan _plan = new();
        private TimeSpan _userWait;      // time spent waiting for approval: not working time
        private bool _actedAny;          // anything acted on the app during this request
        private bool _actedOnScreen;     // something other than a PowerShell command acted (so the screen can show the result)
        private bool _planPushed;        // told once that "done" came with unticked steps
        private bool _askPushed;         // told once not to ask the user what it can decide itself
        private bool _actedSinceLook;    // something acted since the last snapshot (so its element list can't be reused)
        private bool _freshSnapshot;     // _snapshot was just taken (by the done check) and needn't be taken again
        private readonly List<string> _trace = [];
        private int _dryStep;
        private PixelRect? _zoom;
        private ScreenSnapshot? _snapshot;

        private AgentEventHub Hub => owner._hub;

        public async Task<TaskResult> ExecuteAsync()
        {
            var providerName = "instant";
            try
            {
                Status(AgentStatus.Thinking, "Looking at the screen");
                // A look taken when the shortcut was pressed can be reused if the screen hasn't changed since.
                _snapshot = await owner._screen.SnapshotAsync(new SnapshotOptions(Region: request.Region, MayReuseElements: true), ct).ConfigureAwait(false);

                // 1. Instant commands: no model, no key, a few milliseconds.
                var pointer = request.Pointer is { } sp ? _snapshot.Frame.ToFrame(sp) : _snapshot.Pointer;
                var instant = request.Lines is { Count: > 0 } given
                    ? new InstantMatch(given, request.Text)
                    : owner._instant.Match(request.Text, new InstantContext(
                        _snapshot.Frame.Width, _snapshot.Frame.Height, pointer, _snapshot.App, DateTimeOffset.Now));
                if (instant is not null)
                {
                    Hub.Publish(new TaskStarted(request.Id, request, "instant"));
                    return await RunInstantAsync(instant).ConfigureAwait(false);
                }

                // 2. The planner.
                // The quick model plans first; the strong one takes over if the task turns out to be hard.
                var fast = owner._planner(PlannerTier.Fast);
                var strong = owner._planner(PlannerTier.Strong);
                providerName = fast.Spec();
                Hub.Publish(new TaskStarted(request.Id, request, providerName));
                foreach (var company in new[] { fast.Vendor.Company, strong.Vendor.Company }.OfType<string>().Distinct())
                    if (!owner._consent.HasConsent(company))
                        return Finish(TaskOutcome.NeedsYou, $"Skyfall needs your OK before sending your screen to {company}.");

                return await PlanLoopAsync(fast, strong).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return Finish(TaskOutcome.Stopped, owner._stopReason ?? "Stopped");
            }
            catch (ProviderException ex)
            {
                return Finish(TaskOutcome.Failed, ex.Message);
            }
            catch (Exception ex)
            {
                return Finish(TaskOutcome.Failed, "Something went wrong: " + Http.Scrub(ex.Message));
            }
        }

        private async Task<TaskResult> RunInstantAsync(InstantMatch match)
        {
            Status(AgentStatus.Working, match.Description);
            var gctx = GateContextFor(_snapshot!);
            foreach (var line in match.Lines)
            {
                var parsed = CommandParser.Parse(line, _snapshot!.Frame.ParseOptions(CoordinateSpace.Pixels));
                if (parsed.Command is null) return Finish(TaskOutcome.Failed, parsed.Error ?? "Could not run that");
                var assess = owner._gate.AssessAsync(parsed.Command, gctx, ct);
                var outcome = await DispatchAsync(parsed.Command, assess, _snapshot, gctx).ConfigureAwait(false);
                if (outcome != DispatchOutcome.Continue) return Finish(OutcomeFor(outcome), _steps.LastOrDefault()?.Message ?? "Stopped");
            }
            return Finish(TaskOutcome.Completed, request.Mode == AgentMode.DryRun ? $"{match.Description} (dry run, nothing moved)" : match.Description);
        }

        private async Task<TaskResult> PlanLoopAsync(IModelProvider fast, IModelProvider strong)
        {
            var maxTurns = request.Mode == AgentMode.Drive ? opts.MaxTurnsDrive : opts.MaxTurns;
            var router = new PlannerRouter(canEscalate: fast.Spec() != strong.Spec());
            string? lastSignature = null;
            var stuck = 0;
            var empty = 0;
            var refusedOnly = 0;
            var doneChecked = false;

            for (var turn = 1; turn <= maxTurns; turn++)
            {
                if (_clock.Elapsed - _userWait > opts.MaxDuration)
                    return Finish(TaskOutcome.NeedsYou, "This is taking too long, so I stopped. Try a smaller step.");

                var provider = router.Tier == PlannerTier.Fast ? fast : strong;
                var system = PromptBuilder.System(request.Mode, provider.Space, opts.ComputerFacts);
                var seeWatch = Stopwatch.StartNew();
                if (turn > 1 && !_freshSnapshot)
                {
                    Status(AgentStatus.Thinking, "Looking again");
                    _snapshot = await owner._screen.SnapshotAsync(new SnapshotOptions(Zoom: _zoom, Region: request.Region, MayReuseElements: !_actedSinceLook), ct).ConfigureAwait(false);
                }
                _freshSnapshot = false;
                _actedSinceLook = false;
                var seeMs = (int)seeWatch.ElapsedMilliseconds;
                var snap = _snapshot!;
                if (snap.HeldReason is not null)
                {
                    snap = await WaitForReleaseAsync(snap).ConfigureAwait(false);
                    if (snap.HeldReason is { } held)
                        return Finish(TaskOutcome.NeedsYou, held);
                    _snapshot = snap;
                }
                Hub.Publish(new FrameSeen(request.Id, turn, snap.Frame));

                var ctxTurn = new TurnContext(request, request.Mode, turn, maxTurns, snap, provider.Space, _history, _notes,
                    owner._context.AppNotesFor(snap.App), owner._context.Memory(), snap.ZoomJpeg is null ? null : _zoom, opts.PrivateApp,
                    _plan.IsEmpty ? null : _plan.Render());
                var images = new List<ImageInput> { new(snap.Frame.Jpeg) };
                if (snap.ZoomJpeg is { } zoomJpeg) images.Add(new ImageInput(zoomJpeg));
                _zoom = null;

                Status(AgentStatus.Thinking, turn == 1 ? "Thinking" : "Thinking about the next step");
                var planWatch = Stopwatch.StartNew();
                // The quick model always thinks briefly (that's what makes it quick); the chosen effort is for the strong one.
                var effort = router.Tier == PlannerTier.Fast ? Effort.Fast : opts.Effort;
                var result = await TurnAsync(provider, new ModelRequest(system, PromptBuilder.User(ctxTurn), images, opts.MaxTokens, effort), snap).ConfigureAwait(false);
                var planMs = (int)planWatch.ElapsedMilliseconds;
                if (result.Acted) _actedSinceLook = true;
                _trace.Add($"t{turn} {(router.Tier == PlannerTier.Fast ? "fast" : "strong")} see={seeMs} plan={planMs}");

                if (result.Outcome is DispatchOutcome.Declined)
                    return Finish(TaskOutcome.Stopped, "You said no, so I stopped.");
                if (result.Refused)
                    return Finish(TaskOutcome.Refused, result.Detail ?? "The model declined this request.");

                if (result.Acted) _actedAny = true;
                if (result.Done is { } summary)
                {
                    // Asked the user instead of doing it: once, tell it to decide and carry on.
                    if (!_askPushed && !_actedAny && request.Mode is AgentMode.Background or AgentMode.Drive
                        && _said.Count > 0 && _said[^1].TrimEnd().EndsWith('?') && !LooksLikeQuestion(request.Text))
                    {
                        _askPushed = true;
                        _said.Clear();
                        _history.Add("! Don't ask the user: they want this done without them. Make the most sensible assumption, do it, " +
                                     "and say what you assumed in done. Only ask for a password, code or payment detail, or a choice where guessing could do harm.");
                        continue;
                    }
                    // Unticked plan steps: once, send it back to finish them (or tick them if the screen shows they're done).
                    if (!_planPushed && _plan.Open is { Count: > 0 } open && request.Mode != AgentMode.Guide)
                    {
                        _planPushed = true;
                        _history.Add($"! You wrote done, but plan step{(open.Count > 1 ? "s" : "")} {string.Join(", ", open)} " +
                                     $"{(open.Count > 1 ? "aren't" : "isn't")} ticked off. Finish {(open.Count > 1 ? "them" : "it")}, or write task done N " +
                                     "for each one the screen shows is finished, then write done.");
                        continue;
                    }
                    var answer = _said.Count > 0 ? string.Join("\n", _said) : null;
                    // Only commands acted: their output already showed the result, and the screen couldn't show it anyway.
                    if (!_actedAny || !_actedOnScreen || request.Mode is AgentMode.DryRun or AgentMode.Guide || !opts.VerifyDone || doneChecked)
                        return Finish(result.Acted || request.Mode != AgentMode.Guide ? (answer is not null && !result.Acted ? TaskOutcome.Answered : TaskOutcome.Completed) : TaskOutcome.Answered,
                            Summarize(summary, answer), answer);

                    // Check the screen agrees before calling it done.
                    Status(AgentStatus.Thinking, "Checking it worked");
                    await owner._screen.WaitForChangeAsync(opts.SettleTimeout, ct).ConfigureAwait(false);
                    var after = await owner._screen.SnapshotAsync(new SnapshotOptions(Region: request.Region), ct).ConfigureAwait(false);
                    double p;
                    try { p = await owner._decider.StepDoneAsync(new DoneQuestion(request.Text, summary, after), ct).ConfigureAwait(false); }
                    catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested) { p = 0.6; }
                    doneChecked = true;
                    if (p >= 0.5)
                    {
                        Hub.Publish(new TaskVerified(request.Id));
                        return Finish(TaskOutcome.Completed, Summarize(summary, answer), answer);
                    }
                    _history.Add($"! You wrote done, but the screen does not look finished yet (check {p:0.00}). Look again and finish the task.");
                    Escalate(router, PlannerRouter.ReasonToEscalate(turn, 0, 0, 0, doneDoubted: true));
                    _snapshot = after;
                    _freshSnapshot = true;
                    continue;
                }

                if (result.Outcome is DispatchOutcome.Stop)
                    return Finish(TaskOutcome.Stopped, owner._stopReason ?? "Stopped");

                // Nothing useful came back.
                if (result.Commands == 0)
                {
                    if (++empty >= 2) return Finish(TaskOutcome.Failed, "The model did not reply with any commands.");
                    _history.Add("! Your reply had no commands. Reply with commands only, one per line.");
                }
                else empty = 0;

                refusedOnly = result.Commands > 0 && result.Acted == false && result.Outcome == DispatchOutcome.Rejected ? refusedOnly + 1 : 0;
                if (refusedOnly >= 4) return Finish(TaskOutcome.NeedsYou, "Every step I tried was refused or failed. Try asking differently, or another mode.");
                if (refusedOnly >= 2)
                    _history.Add("! Your last attempts were refused or failed. Use a different approach: an element command instead of pixels, " +
                                 "the app's menu instead of a shortcut, its search box, another button, or open the app, page or setting directly.");

                // Let the app react, then check for loops.
                Status(AgentStatus.Working, "Waiting for the app");
                var settleWatch = Stopwatch.StartNew();
                var changed = await owner._screen.WaitForChangeAsync(opts.SettleTimeout, ct).ConfigureAwait(false);
                _trace[^1] += $" settle={(int)settleWatch.ElapsedMilliseconds}";
                if (result.Signature == lastSignature && !changed)
                {
                    if (++stuck >= 3) return Finish(TaskOutcome.NeedsYou, "I seem to be stuck: the same steps are not changing anything.");
                    _history.Add("! You repeated the same steps and the screen did not change. Try a completely different approach: " +
                                 "a menu, the search box, a different element, keyboard navigation, or opening it directly.");
                }
                else stuck = 0;
                lastSignature = result.Signature;
                Escalate(router, PlannerRouter.ReasonToEscalate(turn, refusedOnly, stuck, _plan.Items.Count, doneDoubted: false));
            }
            return Finish(TaskOutcome.NeedsYou, "I ran out of steps before finishing. Ask me to continue if it looks right so far.");
        }

        /// <summary>True when the request itself is a question (then answering with a question can be fine).</summary>
        private static bool LooksLikeQuestion(string text)
        {
            var t = text.Trim().ToLowerInvariant();
            if (t.EndsWith('?')) return true;
            var first = t.Split(' ', 2)[0].Trim(',', '.');
            return first is "what" or "what's" or "whats" or "how" or "why" or "where" or "when" or "who" or "which" or "is" or "are"
                or "can" or "could" or "does" or "do" or "should" or "explain" or "tell";
        }

        private void Escalate(PlannerRouter router, string? reason)
        {
            if (!router.Escalate(reason)) return;
            // Visible in Activity's timeline, not on the companion.
            Hub.Publish(new ModelText(request.Id, $"Switching to the stronger model: {reason}."));
            _trace.Add($"escalated: {reason}");
        }

        private async Task<ScreenSnapshot> WaitForReleaseAsync(ScreenSnapshot snap)
        {
            Hub.Publish(new FramesHeld(request.Id, snap.HeldReason!));
            Status(AgentStatus.WaitingForYou, snap.HeldReason!);
            for (var i = 0; i < 20 && snap.HeldReason is not null; i++)
            {
                await Task.Delay(500, ct).ConfigureAwait(false);
                snap = await owner._screen.SnapshotAsync(new SnapshotOptions(Region: request.Region), ct).ConfigureAwait(false);
            }
            return snap;
        }

        private sealed record TurnResult(
            DispatchOutcome Outcome, int Commands, bool Acted, string? Done, string Signature, bool Refused = false, string? Detail = null);

        private sealed record Pending(Command? Command, Task<GateDecision>? Assessment, string Line, string? Error, bool Thought = false);

        private async Task<TurnResult> TurnAsync(IModelProvider provider, ModelRequest modelRequest, ScreenSnapshot snap)
        {
            using var turnCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var channel = Channel.CreateUnbounded<Pending>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
            var gctx = GateContextFor(snap);
            var parseOptions = snap.Frame.ParseOptions(provider.Space);
            var thinkWatch = Stopwatch.StartNew();
            var stop = StopKind.None;
            string? stopDetail = null;

            var producer = Task.Run(async () =>
            {
                var splitter = new LineSplitter();
                var count = 0;
                try
                {
                    await foreach (var chunk in provider.StreamAsync(modelRequest, turnCts.Token).ConfigureAwait(false))
                    {
                        var lines = new List<string>(splitter.Push(chunk.Text));
                        if (chunk.Stop != StopKind.None)
                        {
                            stop = chunk.Stop;
                            stopDetail = chunk.Detail;
                            lines.AddRange(splitter.Flush(truncated: chunk.Stop == StopKind.Truncated));
                        }
                        foreach (var line in lines)
                        {
                            var parsed = CommandParser.Parse(line, parseOptions);
                            switch (parsed.Outcome)
                            {
                                case ParseOutcome.Ignored:
                                    if (line.Trim().Length > 0)
                                    {
                                        Hub.Publish(new ModelText(request.Id, line.Trim()));
                                        // Its own reasoning is kept for the next turn, so it remembers why it did what it did.
                                        await channel.Writer.WriteAsync(new Pending(null, null, line.Trim(), null, Thought: true), turnCts.Token).ConfigureAwait(false);
                                    }
                                    break;
                                case ParseOutcome.Invalid:
                                    await channel.Writer.WriteAsync(new Pending(null, null, line, parsed.Error), turnCts.Token).ConfigureAwait(false);
                                    break;
                                case ParseOutcome.Command:
                                    var cmd = parsed.Command!;
                                    // Plan and note lines don't use up the actions allowed per reply.
                                    if (cmd is not (TaskCommand or NoteCommand) && ++count > opts.MaxCommandsPerTurn) return;
                                    var assessment = owner._gate.AssessAsync(cmd, gctx, turnCts.Token);
                                    await channel.Writer.WriteAsync(new Pending(cmd, assessment, line, null), turnCts.Token).ConfigureAwait(false);
                                    break;
                            }
                        }
                    }
                }
                finally
                {
                    channel.Writer.TryComplete();
                }
            }, turnCts.Token);

            var outcome = DispatchOutcome.Continue;
            var commands = 0;
            var acted = false;
            string? done = null;
            var signature = new List<string>();
            var first = true;
            try
            {
                await foreach (var pending in channel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
                {
                    if (first)
                    {
                        AddTiming(think: (int)thinkWatch.ElapsedMilliseconds);
                        first = false;
                    }
                    if (pending.Thought)
                    {
                        _history.Add($"→ (you) {(pending.Line.Length > 240 ? pending.Line[..240] + "…" : pending.Line)}");
                        continue;
                    }
                    commands++;
                    if (pending.Command is null)
                    {
                        _history.Add($"✗ {pending.Line.Trim()} — not understood: {pending.Error}");
                        AddStep(pending.Line.Trim(), "Could not read this line", StepState.Failed, pending.Error);
                        outcome = DispatchOutcome.Rejected;
                        break;
                    }
                    signature.Add(pending.Command.Line);
                    if (pending.Command is DoneCommand d)
                    {
                        done = d.Summary;
                        break;
                    }
                    var result = await DispatchAsync(pending.Command, pending.Assessment!, snap, gctx).ConfigureAwait(false);
                    if (pending.Command.Acts && result == DispatchOutcome.Continue) acted = true;
                    if (result != DispatchOutcome.Continue)
                    {
                        outcome = result;
                        break;
                    }
                }
            }
            finally
            {
                // Whatever stopped us, the rest of this reply is not used.
                turnCts.Cancel();
                try { await producer.ConfigureAwait(false); }
                catch (OperationCanceledException) { }
            }
            ct.ThrowIfCancellationRequested();

            if (stop == StopKind.Refused && commands == 0)
                return new TurnResult(outcome, commands, acted, done, "", Refused: true, Detail: stopDetail);
            if (stop == StopKind.Truncated && done is null)
                _history.Add("! Your reply was cut off by the length limit. Write fewer, shorter lines.");
            return new TurnResult(outcome, commands, acted, done, string.Join("|", signature));
        }

        private enum DispatchOutcome { Continue, Rejected, Declined, Stop }

        private static TaskOutcome OutcomeFor(DispatchOutcome o) => o switch
        {
            DispatchOutcome.Declined => TaskOutcome.Stopped,
            DispatchOutcome.Stop => TaskOutcome.Stopped,
            _ => TaskOutcome.Failed,
        };

        /// <summary>The one path every command takes: safety gate, approval, then the executor.</summary>
        private async Task<DispatchOutcome> DispatchAsync(Command cmd, Task<GateDecision> assessment, ScreenSnapshot snap, GateContext gctx)
        {
            var index = _steps.Count;
            var target = TargetOf(cmd, snap);
            var said = StepWords.Describe(cmd, snap);
            var step = new StepInfo(request.Id, index, cmd.Line, said, StepState.Checking, Target: target);
            Publish(step);
            if (target is { } tp && cmd.Acts) Hub.Publish(new CompanionTarget(request.Id, tp, Preview: true, said));

            var checkWatch = Stopwatch.StartNew();
            var decision = owner._gate.CheckInOrder(cmd, await assessment.ConfigureAwait(false), gctx, _order);
            var checkMs = (int)checkWatch.ElapsedMilliseconds;
            step = step with { Gate = decision, Timing = new StepTiming(Check: checkMs) };

            if (decision.Verdict == Verdict.Deny)
            {
                Publish(step with { State = StepState.Refused, Message = decision.Reason });
                _history.Add($"✗ {cmd.Line} — refused: {decision.Reason}");
                return DispatchOutcome.Rejected;
            }

            var waitMs = 0;
            if (decision.Verdict == Verdict.Confirm)
            {
                if (request.Mode == AgentMode.DryRun)
                {
                    Publish(step with { State = StepState.WouldRun, Message = $"Would ask you first: {decision.Reason}" });
                    _history.Add($"• {cmd.Line} — (dry run) would ask the user first");
                    return DispatchOutcome.Continue;
                }
                Status(AgentStatus.WaitingForYou, "Waiting for your OK");
                Publish(step with { State = StepState.WaitingForYou, Message = decision.Reason });
                var waitWatch = Stopwatch.StartNew();
                // A command needing your OK is shown exactly as it would run; everything else in plain words.
                var asked = cmd is RunCommand run ? $"Run this command: {(run.Script.Length > 600 ? run.Script[..600] + "…" : run.Script)}" : said;
                var ask = new ConfirmRequest(request.Id, asked, decision.Reason, target, opts.ConfirmCountdown);
                var ok = await owner._broker.ConfirmAsync(ask, ct).ConfigureAwait(false);
                waitMs = (int)waitWatch.ElapsedMilliseconds;
                _userWait += waitWatch.Elapsed;
                if (!ok)
                {
                    Publish(step with { State = StepState.Declined, Message = "You said no", Timing = step.Timing! with { WaitForYou = waitMs } });
                    _history.Add($"✗ {cmd.Line} — the user said no");
                    return DispatchOutcome.Declined;
                }
            }

            // Checklist bookkeeping and notes aren't steps on screen: the plan in the card already shows them.
            if (cmd is not (TaskCommand or NoteCommand)) Status(AgentStatus.Working, said);
            var actWatch = Stopwatch.StartNew();
            var timing = step.Timing! with { WaitForYou = waitMs };
            switch (cmd)
            {
                case SayCommand say:
                    _said.Add(say.Text);
                    Hub.Publish(new Spoken(request.Id, say.Text));
                    Publish(step with { State = StepState.Done, Timing = timing });
                    _history.Add($"✓ {cmd.Line}");
                    return DispatchOutcome.Continue;
                case NoteCommand note:
                    _notes.Add(note.Text);
                    Publish(step with { State = StepState.Done, Timing = timing });
                    return DispatchOutcome.Continue;
                case TaskCommand task:
                {
                    var n = task.Op switch
                    {
                        TaskOp.Add => _plan.Add(task.Argument),
                        TaskOp.Activate => _plan.Activate(task.Argument),
                        _ => _plan.Complete(task.Argument),
                    };
                    if (n is null)
                    {
                        var planWhy = task.Op == TaskOp.Add ? $"the plan is full ({TaskPlan.MaxSteps} steps)" : "there's no such step in the plan";
                        Publish(step with { State = StepState.Failed, Timing = timing, Message = planWhy });
                        _history.Add($"✗ {cmd.Line} — {planWhy}");
                        return DispatchOutcome.Continue;
                    }
                    Publish(step with { State = StepState.Done, Timing = timing });
                    Hub.Publish(new PlanChanged(request.Id, _plan.Items.Select(i => new PlanStep(i.Text, i.Done)).ToList()));
                    return DispatchOutcome.Continue;
                }
                case WaitCommand wait:
                    await Task.Delay(wait.Milliseconds, ct).ConfigureAwait(false);
                    Publish(step with { State = StepState.Done, Timing = timing with { Act = wait.Milliseconds } });
                    return DispatchOutcome.Continue;
                case ZoomCommand zoom:
                    _zoom = zoom.Region;
                    Publish(step with { State = StepState.Done, Timing = timing });
                    _history.Add($"✓ {cmd.Line} — the next turn includes the close-up");
                    return DispatchOutcome.Continue;
                case PointCommand or DrawCommand:
                    Hub.Publish(new InkRequested(request.Id, cmd, snap.Frame, snap.Elements));
                    if (cmd is PointCommand && target is { } pt) Hub.Publish(new CompanionTarget(request.Id, pt, false, (cmd as PointCommand)?.Label));
                    Publish(step with { State = StepState.Done, Timing = timing });
                    _history.Add($"✓ {cmd.Line}");
                    return DispatchOutcome.Continue;
            }

            if (request.Mode == AgentMode.DryRun)
            {
                if (target is { } dt)
                {
                    Hub.Publish(new CompanionTarget(request.Id, dt, false, said));
                    // A numbered marker stays where each step would act, so the dry run reads as a path on screen.
                    if (snap.Frame.ToFrame(dt) is { } spot)
                    {
                        var marker = new DrawCommand(DrawShape.Step, [++_dryStep, spot.X, spot.Y], null, null, Keep: true) { Line = $"step {_dryStep} {spot.X} {spot.Y}" };
                        Hub.Publish(new InkRequested(request.Id, marker, snap.Frame, snap.Elements));
                    }
                }
                Publish(step with { State = StepState.WouldRun, Timing = timing });
                _history.Add($"• {cmd.Line} — (dry run) not executed");
                return DispatchOutcome.Continue;
            }

            if (target is { } at) Hub.Publish(new CompanionTarget(request.Id, at, false, said));
            ExecResult exec;
            try
            {
                exec = await owner._executors(request.Mode).ExecuteAsync(cmd, new ExecContext(request.Mode, snap, request), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                exec = ExecResult.Fail(ex.Message);
            }
            timing = timing with { Act = (int)actWatch.ElapsedMilliseconds };

            if (exec.Ok)
            {
                if (cmd.Acts && cmd is not RunCommand) _actedOnScreen = true;
                Publish(step with { State = StepState.Done, Timing = timing, Message = exec.Message });
                _history.Add($"✓ {cmd.Line}{(exec.Message is { } m ? $" — {m}" : "")}");
                return DispatchOutcome.Continue;
            }

            // Background can't do this step, but Drive is allowed: do just this one with the real mouse and keyboard
            // (it already passed the safety check), then carry on in Background.
            if (exec.NeedsDrive && request.Mode == AgentMode.Background && opts.DriveHandoff
                && request.Origin is RequestOrigin.User or RequestOrigin.Voice)
            {
                Status(AgentStatus.Working, "Using your mouse for this step");
                {
                    ExecResult driven;
                    try
                    {
                        driven = await owner._executors(AgentMode.Drive).ExecuteAsync(cmd, new ExecContext(AgentMode.Drive, snap, request), ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { driven = ExecResult.Fail(ex.Message); }
                    finally
                    {
                        try { owner._executors(AgentMode.Drive).ReleaseAll(); } catch { /* best effort */ }
                    }
                    if (driven.Ok)
                    {
                        Publish(step with { State = StepState.Done, Timing = timing, Message = "Done with the mouse and keyboard" });
                        _history.Add($"✓ {cmd.Line} — done with the real mouse and keyboard (Background couldn't)");
                        return DispatchOutcome.Continue;
                    }
                    exec = driven;
                }
            }

            var why = exec.NeedsDrive
                ? $"Background mode can't do this here. {exec.Message}"
                : exec.Stale ? $"The screen changed: {exec.Message}" : exec.Message ?? "It did not work";
            Publish(step with { State = StepState.Failed, Timing = timing, Message = why });
            _history.Add($"✗ {cmd.Line} — failed: {why}");
            return DispatchOutcome.Rejected;
        }

        private static ScreenPoint? TargetOf(Command cmd, ScreenSnapshot snap)
        {
            var f = snap.Frame;
            PixelPoint? p = cmd switch
            {
                ClickCommand c => c.At,
                MoveCommand m => m.At,
                DragCommand d => d.From,
                ScrollCommand s => s.At,
                ElementPressCommand e => snap.Elements[e.Element]?.Bounds.Center,
                FocusCommand fc => snap.Elements[fc.Element]?.Bounds.Center,
                TypeCommand { Element: { } n } => snap.Elements[n]?.Bounds.Center,
                PointCommand { At: { } at } => at,
                PointCommand { Element: { } pn } => snap.Elements[pn]?.Bounds.Center,
                _ => null,
            };
            return p is { } pp ? f.ToScreen(pp) : null;
        }

        private GateContext GateContextFor(ScreenSnapshot snap) =>
            new(request.Mode, request.Text, snap, opts.ConfirmationsEnabled, request.Origin);

        private void Publish(StepInfo step)
        {
            if (step.Index < _steps.Count) _steps[step.Index] = step;
            else _steps.Add(step);
            Hub.Publish(new StepChanged(request.Id, step));
        }

        private void AddStep(string line, string description, StepState state, string? message) =>
            Publish(new StepInfo(request.Id, _steps.Count, line, description, state, message));

        private int _pendingThink;
        private void AddTiming(int think) => _pendingThink = think;

        private void Status(AgentStatus status, string label) => Hub.Publish(new StatusChanged(request.Id, status, label));

        private static string Summarize(string summary, string? answer) =>
            !string.IsNullOrWhiteSpace(summary) ? summary : answer ?? "Done";

        private TaskResult Finish(TaskOutcome outcome, string summary, string? answer = null)
        {
            _ = _pendingThink;
            return new TaskResult(outcome, summary, _steps.ToList(), _clock.Elapsed, answer ?? (_said.Count > 0 ? string.Join("\n", _said) : null))
            {
                Trace = _trace.Count == 0 ? null : $"{_clock.ElapsedMilliseconds} ms, {string.Join("; ", _trace)}",
            };
        }
    }
}
