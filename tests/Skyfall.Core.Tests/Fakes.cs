using System.Runtime.CompilerServices;
using Skyfall.Core.Agent;
using Skyfall.Core.Commands;
using Skyfall.Core.Providers;
using Skyfall.Core.Safety;
using Skyfall.Core.Screen;

namespace Skyfall.Core.Tests;

internal static class Fake
{
    public static Frame Frame(int w = 1280, int h = 720) =>
        new([0xFF, 0xD8, 0xFF], w, h, new ScreenRect(0, 0, w * 2, h * 2), 1, DateTimeOffset.Now);

    public static ElementInfo El(int n, string role, string name, ElementFlags flags = ElementFlags.None, int x = 100, int y = 100, string? dialog = null) =>
        new(n, role, name, null, new PixelRect(x, y, 80, 24), flags, DialogText: dialog);

    public static ScreenSnapshot Snapshot(params ElementInfo[] elements) =>
        new(Frame(), new ElementTable(elements, "FixtureApp"), new AppInfo("fixtureapp", "FixtureApp", "Fixture", 42, 0), new PixelPoint(640, 360));

    public static GateContext Ctx(AgentMode mode = AgentMode.Background, ScreenSnapshot? snap = null, bool confirm = true, string task = "do it") =>
        new(mode, task, snap ?? Snapshot(), confirm);

    public static Command Cmd(string line) =>
        CommandParser.Parse(line).Command ?? throw new InvalidOperationException($"not a command: {line}");
}

internal sealed class FixedDecider(double risk, double done = 0.9) : IDecider
{
    public int RiskCalls;
    public string Name => "fixed";
    public Task<double> RiskAsync(RiskQuestion question, CancellationToken ct)
    {
        Interlocked.Increment(ref RiskCalls);
        return Task.FromResult(risk);
    }
    public Task<double> StepDoneAsync(DoneQuestion question, CancellationToken ct) => Task.FromResult(done);
}

internal sealed class SlowDecider : IDecider
{
    public string Name => "slow";
    public async Task<double> RiskAsync(RiskQuestion question, CancellationToken ct)
    {
        await Task.Delay(TimeSpan.FromSeconds(30), ct);
        return 0;
    }
    public Task<double> StepDoneAsync(DoneQuestion question, CancellationToken ct) => Task.FromResult(1.0);
}

internal sealed class FakeScreen(ScreenSnapshot snapshot) : IScreenSource
{
    public ScreenSnapshot Snapshot { get; set; } = snapshot;
    public int Snapshots;
    public bool Changes { get; set; } = true;

    public Task<ScreenSnapshot> SnapshotAsync(SnapshotOptions options, CancellationToken ct)
    {
        Interlocked.Increment(ref Snapshots);
        return Task.FromResult(Snapshot);
    }

    public Task<bool> WaitForChangeAsync(TimeSpan timeout, CancellationToken ct) => Task.FromResult(Changes);
}

internal sealed class RecordingExecutor : IExecutor
{
    public List<Command> Ran { get; } = [];
    public Func<Command, ExecResult>? Behaviour { get; set; }
    /// <summary>Like <see cref="Behaviour"/>, but also sees the context (for example which mode's executor ran).</summary>
    public Func<Command, ExecContext, ExecResult>? BehaviourWith { get; set; }
    public int Releases;

    public Task<ExecResult> ExecuteAsync(Command command, ExecContext context, CancellationToken ct)
    {
        lock (Ran) Ran.Add(command);
        return Task.FromResult(BehaviourWith?.Invoke(command, context) ?? Behaviour?.Invoke(command) ?? ExecResult.Success("test"));
    }

    public void ReleaseAll() => Interlocked.Increment(ref Releases);
}

internal sealed class ScriptedProvider(params string[][] turns) : IModelProvider
{
    public int Calls;
    public List<string> Prompts { get; } = [];
    public List<Effort> Efforts { get; } = [];
    public List<string> Systems { get; } = [];
    public VendorInfo Vendor { get; init; } = Vendors.Demo;
    public string Model { get; init; } = "script";
    public CoordinateSpace Space => CoordinateSpace.Pixels;

    public async IAsyncEnumerable<ModelChunk> StreamAsync(ModelRequest request, [EnumeratorCancellation] CancellationToken ct)
    {
        var i = Interlocked.Increment(ref Calls) - 1;
        Prompts.Add(request.UserText);
        Efforts.Add(request.Effort);
        Systems.Add(request.System);
        var lines = i < turns.Length ? turns[i] : turns[^1];
        foreach (var line in lines)
        {
            await Task.Yield();
            ct.ThrowIfCancellationRequested();
            // Split each line across chunks to exercise the line splitter.
            var mid = line.Length / 2;
            yield return new ModelChunk(line[..mid]);
            yield return new ModelChunk(line[mid..] + "\n");
        }
        yield return new ModelChunk("", StopKind.EndOfTurn);
    }
}

internal sealed class Broker(bool answer) : IConfirmationBroker
{
    public List<ConfirmRequest> Asked { get; } = [];
    public Task<bool> ConfirmAsync(ConfirmRequest request, CancellationToken ct)
    {
        Asked.Add(request);
        return Task.FromResult(answer);
    }
}

internal sealed class Consent(bool yes = true) : IConsentChecker
{
    public bool HasConsent(string company) => yes;
}

internal sealed class Harness
{
    public FakeScreen Screen { get; }
    public RecordingExecutor Executor { get; } = new();
    public Broker Broker { get; }
    public AgentEventHub Hub { get; } = new();
    public List<AgentEvent> Events { get; } = [];
    public AgentRunner Runner { get; }

    public Harness(IModelProvider provider, ScreenSnapshot? snapshot = null, bool approve = true, IDecider? decider = null,
        bool consent = true, AgentOptions? options = null, IModelProvider? strong = null)
    {
        Screen = new FakeScreen(snapshot ?? Fake.Snapshot());
        Broker = new Broker(approve);
        Hub.Published += e => { lock (Events) Events.Add(e); };
        var d = decider ?? new FixedDecider(0.1);
        Runner = new AgentRunner(Screen, _ => Executor, Broker, new SafetyGate(d, new HeuristicDecider()), d, Hub,
            tier => tier == PlannerTier.Strong && strong is not null ? strong : provider, new Consent(consent), EmptyContextSource.Instance,
            () => options ?? new AgentOptions { SettleTimeout = TimeSpan.Zero });
    }

    public Task<TaskResult> Run(string text, AgentMode mode = AgentMode.Background) =>
        Runner.RunAsync(new TaskRequest(text, mode));
}
