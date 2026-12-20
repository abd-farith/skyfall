using System.ComponentModel;
using System.IO.Pipes;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Skyfall.Core.Agent;
using Skyfall.Core.Automation;
using Skyfall.Core.Data;
using Skyfall.Core.Screen;
using Skyfall.Windows.Platform;

namespace Skyfall.App.Services;

/// <summary>
/// Lets AI tools (Claude Code, Codex, Cursor and other MCP clients) use Skyfall, when the user turns
/// it on. Every call becomes an ordinary request through <see cref="Requests"/> with
/// <see cref="RequestOrigin.Automation"/>, so the safety gate and the approval card apply as usual.
/// Off by default; listens on 127.0.0.1 only and needs a bearer token kept in Credential Manager.
/// </summary>
public sealed class McpHost : IDisposable
{
    public const string TokenKey = "MCP_TOKEN";

    /// <summary>The running host, for Settings to show its address and state.</summary>
    public static McpHost? Current { get; private set; }

    private readonly Engine _engine;
    private readonly AutomationBridge _bridge;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private McpServerHost? _server;
    private int _wantedPort;
    private bool _disposed;

    public McpHost(Engine engine, Requests requests, System.Windows.Threading.Dispatcher ui)
    {
        _engine = engine;
        _bridge = new AutomationBridge(new Backend(engine, requests, ui));
        engine.Hub.Published += _bridge.Observe;
        // Off the UI thread: starting Kestrel takes a moment.
        engine.Settings.Changed += changed => _ = Task.Run(ApplyAsync);
        Current = this;
        _ = Task.Run(ApplyAsync);
    }

    /// <summary>True while AI tools can connect.</summary>
    public bool Running => _server is not null;

    /// <summary>Why the host isn't running although it is turned on, in plain words, or null.</summary>
    public string? Problem { get; private set; }

    public int Port => _server?.Port ?? _engine.Settings.Current.AiToolsPort;
    public string Address => $"http://127.0.0.1:{Port}/mcp";

    /// <summary>The host started, stopped or failed.</summary>
    public event Action? Changed;

    /// <summary>The line that adds Skyfall to Claude Code as a stdio server (no token in any config file).</summary>
    public static string ClaudeAddLine() => $"claude mcp add --scope user skyfall -- \"{ExePath()}\" --mcp-stdio";

    public static string ExePath() => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Skyfall.exe");

    /// <summary>The token AI tools must send; made on first use and kept in Credential Manager as Skyfall:MCP_TOKEN.</summary>
    public static string EnsureToken(CredentialKeyStore keys)
    {
        // IsSaved, not Get: Get falls back to an environment variable of the same name.
        if (keys.IsSaved(TokenKey) && keys.Get(TokenKey) is { Length: >= 32 } saved) return saved;
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        keys.Set(TokenKey, token);
        return token;
    }

    private async Task ApplyAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        var before = (Running, Problem, Port);
        try
        {
            if (_disposed) return;
            var s = _engine.Settings.Current;
            var want = s.AllowAiTools;
            if (_server is not null && (!want || _wantedPort != s.AiToolsPort))
            {
                var old = _server;
                _server = null;
                await old.DisposeAsync().ConfigureAwait(false);
                App.Log("AI tools: stopped");
            }
            if (want && _server is null)
            {
                _wantedPort = s.AiToolsPort;
                try
                {
                    var server = new McpServerHost(_bridge, EnsureToken(_engine.Keys), s.AiToolsPort, McpStdio.PipeName);
                    await server.StartAsync().ConfigureAwait(false);
                    _server = server;
                    Problem = null;
                    App.Log($"AI tools: listening at {Address}");
                }
                catch (Exception ex)
                {
                    Problem = ex is IOException or System.Net.Sockets.SocketException || ex.InnerException is System.Net.Sockets.SocketException
                        ? $"Port {s.AiToolsPort} is in use by another program. Close it, or change AiToolsPort in settings.json."
                        : "AI tools couldn't start: " + ex.Message;
                    App.Log("AI tools: " + ex);
                }
            }
            if (!want) Problem = null;
        }
        finally
        {
            _gate.Release();
        }
        // Settings saves happen all the time: tell Settings only when something it shows changed.
        if ((Running, Problem, Port) != before) Changed?.Invoke();
    }

    public void Dispose()
    {
        _disposed = true;
        _engine.Hub.Published -= _bridge.Observe;
        var server = _server;
        _server = null;
        try { server?.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2)); } catch { /* closing anyway */ }
        if (Current == this) Current = null;
    }

    /// <summary>The app side: requests go through <see cref="Requests"/> on the UI thread, like the command bar's.</summary>
    private sealed class Backend(Engine engine, Requests requests, System.Windows.Threading.Dispatcher ui) : IAutomationBackend
    {
        public bool IsBusy => engine.IsBusy;
        public AgentMode CurrentMode => requests.Mode;

        public async Task<ScreenSnapshot> ObserveAsync(CancellationToken ct)
        {
            // A fresh capture would replace the element list the running request is acting on.
            if (engine.IsBusy && engine.Screen.Latest is { } latest) return latest;
            return await engine.Screen.SnapshotAsync(new SnapshotOptions(), ct).ConfigureAwait(false);
        }

        public Task<TaskResult> RunAsync(AutomationRequest request) =>
            ui.InvokeAsync(() => requests.RunAutomationAsync(request.Text, request.Mode, request.Lines)).Task.Unwrap();

        public void Stop(string reason) => engine.Stop(reason);

        public void SetMode(AgentMode mode)
        {
            if (mode == AgentMode.Drive) return; // never from an AI tool
            ui.Invoke(() => requests.SetMode(mode));
        }
    }
}

/// <summary>
/// The MCP server itself: streamable HTTP on 127.0.0.1 behind a bearer token, plus a named pipe
/// (current user only, same token) for the <c>--mcp-stdio</c> bridge. Knows nothing about the app
/// beyond <see cref="AutomationBridge"/>, so tests can run it with a fake backend.
/// </summary>
public sealed class McpServerHost(AutomationBridge bridge, string token, int port, string? pipeName = null) : IAsyncDisposable
{
    private WebApplication? _web;
    private CancellationTokenSource? _cts;
    private Task? _pipeLoop;

    public int Port { get; private set; }

    private static readonly Implementation Info = new() { Name = "skyfall", Title = "Skyfall", Version = typeof(McpHost).Assembly.GetName().Version?.ToString(3) ?? "0.1.0" };

    private const string Instructions =
        "Skyfall acts in the Windows app the user is working in. Call observe to see it, then run_task for jobs in plain words " +
        "(follow with task_status), or act for one exact command line. Every step goes through Skyfall's safety rules; risky steps " +
        "wait for the user to approve them on screen. Drive mode (real mouse and keyboard) is not available to AI tools.";

    public async Task StartAsync()
    {
        Port = port;
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            ApplicationName = "Skyfall",
            ContentRootPath = AppContext.BaseDirectory,
        });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, port));
        builder.Services.AddMcpServer(o =>
            {
                o.ServerInfo = Info;
                o.ServerInstructions = Instructions;
            })
            .WithHttpTransport(o => o.Stateless = true)
            .WithTools(McpTools.Create(bridge));

        var web = builder.Build();
        web.Use(async (ctx, next) =>
        {
            if (!IsLocal(ctx.Request))
            {
                ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            if (!Authorized(ctx.Request.Headers.Authorization.ToString(), token))
            {
                ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                ctx.Response.Headers.WWWAuthenticate = "Bearer";
                await ctx.Response.WriteAsync("Skyfall needs its token: Authorization: Bearer <token> (Settings › General › Copy token).");
                return;
            }
            await next(ctx);
        });
        web.MapMcp("/mcp");
        await web.StartAsync().ConfigureAwait(false);
        _web = web;

        var addresses = web.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses;
        if (addresses?.FirstOrDefault() is { } first && Uri.TryCreate(first, UriKind.Absolute, out var uri)) Port = uri.Port;

        if (pipeName is not null)
        {
            _cts = new CancellationTokenSource();
            _pipeLoop = Task.Run(() => PipeLoopAsync(pipeName, _cts.Token));
        }
    }

    /// <summary>Only requests addressed to this PC (no DNS-rebinding from a web page).</summary>
    private static bool IsLocal(HttpRequest request)
    {
        var host = request.Host.Host;
        if (host is not ("127.0.0.1" or "localhost" or "[::1]" or "::1")) return false;
        var origin = request.Headers.Origin.ToString();
        if (origin.Length == 0) return true;
        return Uri.TryCreate(origin, UriKind.Absolute, out var o) && o.Host is "127.0.0.1" or "localhost" or "[::1]";
    }

    internal static bool Authorized(string header, string token)
    {
        const string prefix = "Bearer ";
        if (!header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
        return Same(header[prefix.Length..].Trim(), token);
    }

    private static bool Same(string given, string token) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(token));

    // ---- the stdio bridge's pipe -----------------------------------------------------------

    private async Task PipeLoopAsync(string name, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = new NamedPipeServerStream(name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // A listening instance left open would take the next bridge's connection and never answer.
                pipe?.Dispose();
                return;
            }
            catch (Exception ex)
            {
                pipe?.Dispose();
                App.Log("AI tools pipe: " + ex.Message);
                try { await Task.Delay(1000, ct).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
                continue;
            }
            _ = ServePipeAsync(pipe, ct);
        }
    }

    private async Task ServePipeAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        await using var _ = pipe;
        try
        {
            using var hello = CancellationTokenSource.CreateLinkedTokenSource(ct);
            hello.CancelAfter(TimeSpan.FromSeconds(5));
            var line = await McpStdio.ReadLineAsync(pipe, hello.Token).ConfigureAwait(false);
            var ok = line is not null && line.StartsWith(McpStdio.Hello, StringComparison.Ordinal) && Same(line[McpStdio.Hello.Length..], token);
            await pipe.WriteAsync(Encoding.UTF8.GetBytes(ok ? "OK\n" : "NO\n"), ct).ConfigureAwait(false);
            await pipe.FlushAsync(ct).ConfigureAwait(false);
            if (!ok) return;

            var options = new McpServerOptions { ServerInfo = Info, ServerInstructions = Instructions, ToolCollection = new McpServerPrimitiveCollection<McpServerTool>() };
            foreach (var tool in McpTools.Create(bridge)) options.ToolCollection.Add(tool);
            await using var transport = new StreamServerTransport(pipe, pipe, "skyfall");
            await using var server = McpServer.Create(transport, options);
            await server.RunAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { /* the bridge went away */ }
        catch (Exception ex)
        {
            App.Log("AI tools pipe session: " + ex.Message);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cts?.Cancel();
        if (_web is not null)
        {
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
            {
                try { await _web.StopAsync(timeout.Token).ConfigureAwait(false); } catch { /* closing anyway */ }
            }
            await _web.DisposeAsync().ConfigureAwait(false);
            _web = null;
        }
        if (_pipeLoop is not null)
        {
            try { await _pipeLoop.ConfigureAwait(false); } catch { /* closing anyway */ }
        }
        _cts?.Dispose();
    }
}

/// <summary>The tools AI clients see. Each one is a thin call into <see cref="AutomationBridge"/>.</summary>
internal static class McpTools
{
    public static IReadOnlyList<McpServerTool> Create(AutomationBridge bridge) =>
    [
        McpServerTool.Create(
            async ([Description("Include a JPEG screenshot. Default true.")] bool screenshot = true, CancellationToken ct = default) =>
                Result(await bridge.ObserveAsync(screenshot, ct).ConfigureAwait(false)),
            new McpServerToolCreateOptions
            {
                Name = "observe",
                Title = "See the app",
                ReadOnly = true,
                Description = "See the Windows app Skyfall is aimed at (the one the user last worked in): app name, window title, " +
                              "the numbered UI element list (#N role \"name\" @x,y) and, optionally, a screenshot. Password fields are " +
                              "blacked out and never read. Coordinates for act and point are pixels of this screenshot.",
            }),
        McpServerTool.Create(
            ([Description("What to do, in plain words, e.g. \"reply to the latest email saying thanks\".")] string text,
             [Description("background (default: acts through UI Automation, the pointer never moves), guide (points and draws, never acts) or dry_run (shows what it would do). Drive is not available.")] string? mode = null) =>
                Result(bridge.RunTask(text, mode)),
            new McpServerToolCreateOptions
            {
                Name = "run_task",
                Title = "Do a task",
                Destructive = true,
                Description = "Ask Skyfall to do a job in the app. It looks, plans and acts on its own through its safety rules; risky " +
                              "steps wait for the user to approve them on screen. Returns a task_id at once: follow it with task_status. " +
                              "Replies \"busy\" while anything is running.",
            }),
        McpServerTool.Create(
            ([Description("The task_id run_task returned.")] string task_id) => Result(bridge.TaskStatus(task_id)),
            new McpServerToolCreateOptions
            {
                Name = "task_status",
                Title = "Task status",
                ReadOnly = true,
                Description = "How a task is going: state (running or finished), outcome, summary, answer, its checklist and steps.",
            }),
        McpServerTool.Create(
            () => Result(bridge.Stop()),
            new McpServerToolCreateOptions
            {
                Name = "stop",
                Title = "Stop",
                Description = "Stop the task an AI tool started. (The user can always stop anything by pressing Esc twice.)",
            }),
        McpServerTool.Create(
            ([Description("background, guide or dry_run.")] string mode) => Result(bridge.SetMode(mode)),
            new McpServerToolCreateOptions
            {
                Name = "set_mode",
                Title = "Switch mode",
                Description = "Switch Skyfall's mode (the user sees the change too): background, guide or dry_run. Drive is not available to AI tools.",
            }),
        McpServerTool.Create(
            async ([Description("One Skyfall command line, e.g.: press #12 · type #4 \"hello\" · press ctrl+s · scroll 640 400 0 5 · open \"Notepad\" · click 300 200")] string line) =>
                Result(await bridge.ActAsync(line).ConfigureAwait(false)),
            new McpServerToolCreateOptions
            {
                Name = "act",
                Title = "Run one command",
                Destructive = true,
                Description = "Run one exact command line in the current mode, through the same safety gate and approval card as " +
                              "everything else, and wait for the result. Element numbers and coordinates come from the latest observe. " +
                              "Commands: press #N | type #N \"text\" | focus #N | click X Y | double X Y | drag X1 Y1 X2 Y2 | " +
                              "scroll X Y DX DY | type \"text\" | press KEY[+KEY] | open \"app, folder or URL\" | wait MS.",
            }),
        McpServerTool.Create(
            async ([Description("x in screenshot pixels")] int x, [Description("y in screenshot pixels")] int y,
                   [Description("A short label shown next to the spot")] string? label = null) =>
                Result(await bridge.PointAsync(x, y, label).ConfigureAwait(false)),
            new McpServerToolCreateOptions
            {
                Name = "point",
                Title = "Point at a spot",
                Description = "Show the user a spot on their screen with Skyfall's pointer and an optional label. Never clicks.",
            }),
    ];

    private static CallToolResult Result(ToolReply reply)
    {
        var content = new List<ContentBlock> { new TextContentBlock { Text = reply.Text } };
        if (reply.Jpeg is { Length: > 0 } jpeg) content.Add(ImageContentBlock.FromBytes(jpeg, "image/jpeg"));
        return new CallToolResult { Content = content, IsError = reply.IsError };
    }
}

/// <summary>
/// <c>Skyfall.exe --mcp-stdio</c>: lets a client that starts MCP servers as programs (Claude Code,
/// Codex) reach the running Skyfall. Copies stdin and stdout to and from a named pipe; the running
/// instance serves MCP on it. Writes nothing but protocol to stdout.
/// </summary>
public static class McpStdio
{
    public const string PipeName = "Skyfall.Mcp.v1";
    internal const string Hello = "SKYFALL-MCP ";

    public static int Run()
    {
        try
        {
            // Off the UI thread: called from OnStartup, where awaiting back onto the dispatcher would deadlock.
            return Task.Run(RunAsync).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Skyfall: " + ex.Message);
            return 1;
        }
    }

    private static async Task<int> RunAsync()
    {
        var keys = new CredentialKeyStore();
        var token = keys.IsSaved(McpHost.TokenKey) ? keys.Get(McpHost.TokenKey) : null;
        if (token is null)
        {
            Console.Error.WriteLine("Skyfall: turn on \"Let AI tools use Skyfall\" in Skyfall's Settings > General first.");
            return 1;
        }
        await using var stdin = Console.OpenStandardInput();
        await using var stdout = Console.OpenStandardOutput();
        return await BridgeAsync(PipeName, token, stdin, stdout, Console.Error).ConfigureAwait(false);
    }

    /// <summary>Connects to the running Skyfall's pipe and copies both ways until either side closes.</summary>
    public static async Task<int> BridgeAsync(string pipeName, string token, Stream stdin, Stream stdout, TextWriter stderr)
    {
        await using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await pipe.ConnectAsync(3000).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            stderr.WriteLine("Skyfall isn't running, or \"Let AI tools use Skyfall\" is off. Start Skyfall and turn it on in Settings > General.");
            return 1;
        }

        await pipe.WriteAsync(Encoding.UTF8.GetBytes(Hello + token + "\n")).ConfigureAwait(false);
        await pipe.FlushAsync().ConfigureAwait(false);
        using (var hello = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
        {
            if (await ReadLineAsync(pipe, hello.Token).ConfigureAwait(false) != "OK")
            {
                stderr.WriteLine("Skyfall refused the connection: the token changed. Restart this MCP server.");
                return 1;
            }
        }

        var up = PumpAsync(stdin, pipe);
        var down = PumpAsync(pipe, stdout);
        await Task.WhenAny(up, down).ConfigureAwait(false);
        return 0;
    }

    private static async Task PumpAsync(Stream from, Stream to)
    {
        var buffer = new byte[16 * 1024];
        try
        {
            int n;
            while ((n = await from.ReadAsync(buffer).ConfigureAwait(false)) > 0)
            {
                await to.WriteAsync(buffer.AsMemory(0, n)).ConfigureAwait(false);
                await to.FlushAsync().ConfigureAwait(false);
            }
        }
        catch (IOException) { /* the other side closed */ }
        catch (ObjectDisposedException) { }
    }

    /// <summary>Reads one short line byte by byte, so nothing after it is taken from the stream.</summary>
    internal static async Task<string?> ReadLineAsync(Stream stream, CancellationToken ct)
    {
        var bytes = new List<byte>(96);
        var one = new byte[1];
        while (bytes.Count < 512)
        {
            if (await stream.ReadAsync(one, ct).ConfigureAwait(false) == 0) return null;
            if (one[0] == (byte)'\n') return Encoding.UTF8.GetString(bytes.ToArray()).TrimEnd('\r');
            bytes.Add(one[0]);
        }
        return null;
    }
}
