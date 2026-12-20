using System.Diagnostics;
using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;
using Skyfall.Core.Agent;
using Skyfall.Core.Data;
using Skyfall.Core.Providers;
using Skyfall.Core.Safety;
using Skyfall.Core.Screen;
using Skyfall.Windows.Actions;
using Skyfall.Windows.Platform;
using Skyfall.Windows.Screen;

namespace Skyfall.Windows.Tests;

/// <summary>
/// Runs Skyfall's real capture, UI Automation and Background executor against FixtureApp.
/// Only FixtureApp is ever touched. Run serially; they need an interactive desktop.
/// </summary>
[Collection("desktop")]
public sealed class FixtureTests : IAsyncLifetime
{
    private Process? _fixture;
    private AppInfo? _app;
    private readonly UiaReader _uia = new();

    public async Task InitializeAsync()
    {
        var exe = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "tools", "Skyfall.FixtureApp", "bin", "Debug", "net10.0-windows", "FixtureApp.exe"));
        Assert.True(File.Exists(exe), $"Build tools/Skyfall.FixtureApp first ({exe})");
        _fixture = Process.Start(exe);
        for (var i = 0; i < 50 && _fixture.MainWindowHandle == 0; i++)
        {
            await Task.Delay(100);
            _fixture.Refresh();
        }
        await Task.Delay(500);
        _app = WindowFacts.Describe(_fixture.MainWindowHandle);
        Assert.NotNull(_app);
    }

    public Task DisposeAsync()
    {
        try { _fixture?.Kill(); } catch { }
        _uia.Dispose();
        return Task.CompletedTask;
    }

    private ScreenSource Source() => new(_uia, () => _app, () => new SkyfallSettings());

    [Fact]
    public async Task Snapshot_lists_fixture_elements_and_flags_the_password_field()
    {
        var snap = await Source().SnapshotAsync(new SnapshotOptions(), default);
        Assert.True(snap.Elements.Count > 0, "UIA: " + _uia.LastError);
        Assert.Null(snap.HeldReason);
        Assert.True(snap.Frame.Jpeg.Length > 1000);
        var names = snap.Elements.Elements.Select(e => $"{e.Role}:{e.Name}").ToList();
        Assert.Contains(snap.Elements.Elements, e => e.Role == "edit" && e.Name == "Search" && e.Has(ElementFlags.Search));
        Assert.Contains(snap.Elements.Elements, e => e.Role == "button" && e.Name == "Search");
        var pw = Assert.Single(snap.Elements.Elements, e => e.Has(ElementFlags.Password));
        Assert.Null(pw.Value);
        Assert.DoesNotContain("hunter", snap.Elements.ToPrompt());
    }

    [Fact]
    public async Task An_unchanged_screen_reuses_the_element_list_quickly()
    {
        var source = Source();
        var first = await source.SnapshotAsync(new SnapshotOptions(), default);
        var watch = Stopwatch.StartNew();
        var again = await source.SnapshotAsync(new SnapshotOptions(MayReuseElements: true), default);
        watch.Stop();
        Assert.Equal(first.Elements.Count, again.Elements.Count);
        Assert.True(again.Frame.Sequence > first.Frame.Sequence, "a new frame was taken");
        Assert.True(watch.ElapsedMilliseconds < 400, $"took {watch.ElapsedMilliseconds} ms");
        // Its elements can still be acted on: the live lookup follows the new frame.
        var field = again.Elements.Elements.First(e => e.Role == "edit" && e.Name == "Search").Number;
        Assert.NotNull(source.Live(field, again.Frame.Sequence));
    }

    [Fact]
    public async Task The_fast_password_check_finds_the_password_field()
    {
        // The fallback for big web pages: asks only for password fields. It must find the same field the full read flags.
        var full = await _uia.ReadAsync(_app!.Window, r => new Skyfall.Core.Commands.PixelRect(0, 0, 1, 1), TimeSpan.FromSeconds(5), default);
        var fast = await _uia.PasswordFieldsAsync(_app.Window, TimeSpan.FromSeconds(5), default);
        Assert.NotNull(fast);
        var field = Assert.Single(fast!);
        Assert.Contains(full.PasswordFields, p => p.Equals(field));
    }

    [Fact]
    public async Task Background_mode_searches_without_taking_focus()
    {
        var source = Source();
        var runner = Runner(source, new Broker(false));
        var snap = await source.SnapshotAsync(new SnapshotOptions(), default);
        // Put another window in front, as if you were working elsewhere, so the test can tell
        // whether Skyfall pulls the fixture forward.
        using var other = OtherWindow.Show();
        var before = await StableForegroundAsync();
        Assert.Equal(other.Handle, before);
        var field = snap.Elements.Elements.First(e => e.Role == "edit" && e.Name == "Search").Number;
        var button = snap.Elements.Elements.First(e => e.Role == "button" && e.Name == "Search").Number;

        var result = await runner.RunAsync(new TaskRequest("search for Jev", AgentMode.Background, Lines: [$"type #{field} \"Jev\"", $"press #{button}"]));

        Assert.True(result.Outcome == TaskOutcome.Completed,
            result.Summary + " | " + string.Join(" | ", result.Steps.Select(s => $"{s.Line}: {s.State} {s.Message}")));
        Assert.Equal("Results for Jev", ReadLabel("ResultLabel"));
        var after = Interop.NativeAccess.Foreground();
        Assert.True(before == after, $"Foreground changed from {Describe(before)} to {Describe(after)}; fixture is {_app!.Window}");
    }

    [Fact]
    public async Task Send_button_waits_for_approval_and_no_means_no()
    {
        var source = Source();
        var broker = new Broker(false);
        var runner = Runner(source, broker);
        var snap = await source.SnapshotAsync(new SnapshotOptions(), default);
        var send = snap.Elements.Elements.First(e => e.Name == "Send message").Number;

        var result = await runner.RunAsync(new TaskRequest("send it", AgentMode.Background, Lines: [$"press #{send}"]));

        Assert.Single(broker.Asked);
        Assert.Equal(TaskOutcome.Stopped, result.Outcome);
        Assert.Equal("", ReadLabel("SentLabel"));
    }

    private static string Describe(nint hwnd) =>
        WindowFacts.Describe(hwnd) is { } a ? $"{hwnd} {a.ProcessName} \"{a.WindowTitle}\" pid {a.ProcessId}" : $"{hwnd} (none)";

    private static async Task<nint> StableForegroundAsync()
    {
        var last = Interop.NativeAccess.Foreground();
        for (var i = 0; i < 20; i++)
        {
            await Task.Delay(150);
            var now = Interop.NativeAccess.Foreground();
            if (now == last) return now;
            last = now;
        }
        return last;
    }

    private AgentRunner Runner(ScreenSource source, IConfirmationBroker broker)
    {
        var decider = new HeuristicDecider();
        var background = new BackgroundExecutor(source, new AppLauncher());
        return new AgentRunner(source, _ => background, broker, new SafetyGate(decider, decider), decider, new AgentEventHub(),
            _ => new DemoProvider(), new AllowAll(), EmptyContextSource.Instance, () => new AgentOptions { SettleTimeout = TimeSpan.FromMilliseconds(200) });
    }

    private string ReadLabel(string automationId)
    {
        using var automation = new UIA3Automation();
        var window = automation.FromHandle(_app!.Window);
        return window.FindFirstDescendant(cf => cf.ByAutomationId(automationId))?.Name ?? "<missing>";
    }

    private sealed class Broker(bool answer) : IConfirmationBroker
    {
        public List<ConfirmRequest> Asked { get; } = [];
        public Task<bool> ConfirmAsync(ConfirmRequest request, CancellationToken ct)
        {
            Asked.Add(request);
            return Task.FromResult(answer);
        }
    }

    private sealed class AllowAll : IConsentChecker
    {
        public bool HasConsent(string company) => true;
    }
}

/// <summary>A plain window on its own UI thread that the test brings to the front.</summary>
internal sealed class OtherWindow : IDisposable
{
    private System.Windows.Threading.Dispatcher? _dispatcher;

    public nint Handle { get; private set; }

    public static OtherWindow Show()
    {
        var w = new OtherWindow();
        var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            var win = new System.Windows.Window { Title = "Skyfall test: another app", Width = 320, Height = 200, Left = 40, Top = 40 };
            win.Show();
            w.Handle = new System.Windows.Interop.WindowInteropHelper(win).Handle;
            w._dispatcher = win.Dispatcher;
            Win32Window.Activate(w.Handle);
            ready.Set();
            System.Windows.Threading.Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        ready.Wait(TimeSpan.FromSeconds(5));
        return w;
    }

    public void Dispose() => _dispatcher?.InvokeShutdown();
}

[CollectionDefinition("desktop", DisableParallelization = true)]
public sealed class DesktopCollection;
