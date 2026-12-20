using System.IO.Pipes;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Skyfall.App.Services;
using Skyfall.Core.Agent;
using Skyfall.Core.Automation;
using Skyfall.Core.Commands;
using Skyfall.Core.Screen;

namespace Skyfall.Windows.Tests;

/// <summary>Starts the real MCP host on a free port with a stand-in app, and talks to it like an AI tool would.</summary>
public sealed class McpHostTests : IAsyncLifetime
{
    private const string Token = "test-token-0123456789abcdefghijklmnop";
    private readonly string _pipe = "Skyfall.Mcp.Test." + Guid.NewGuid().ToString("N");
    private readonly StubBackend _backend = new();
    private McpServerHost _host = null!;

    private sealed class StubBackend : IAutomationBackend
    {
        public List<AutomationRequest> Requests { get; } = [];
        public bool IsBusy => false;
        public AgentMode CurrentMode => AgentMode.Background;

        public Task<ScreenSnapshot> ObserveAsync(CancellationToken ct)
        {
            var frame = new Frame([0xFF, 0xD8, 0xFF, 0xD9], 800, 600, new ScreenRect(0, 0, 800, 600), 1, DateTimeOffset.Now);
            var table = new ElementTable([new ElementInfo(1, "button", "Save", null, new PixelRect(10, 10, 80, 24), ElementFlags.None)], "Notepad");
            return Task.FromResult(new ScreenSnapshot(frame, table, new AppInfo("notepad", "Notepad", "notes.txt - Notepad", 1, 0), null));
        }

        public Task<TaskResult> RunAsync(AutomationRequest request)
        {
            lock (Requests) Requests.Add(request);
            return Task.FromResult(new TaskResult(TaskOutcome.Completed, "ok", [], TimeSpan.Zero));
        }

        public void Stop(string reason) { }
        public void SetMode(AgentMode mode) { }
    }

    public async Task InitializeAsync()
    {
        _host = new McpServerHost(new AutomationBridge(_backend), Token, port: 0, pipeName: _pipe);
        await _host.StartAsync();
    }

    public async Task DisposeAsync() => await _host.DisposeAsync();

    private Uri Endpoint => new($"http://127.0.0.1:{_host.Port}/mcp");

    [Fact]
    public async Task Observe_over_http_with_the_token()
    {
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = Endpoint,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + Token },
        });
        await using var client = await McpClient.CreateAsync(transport);

        var tools = (await client.ListToolsAsync()).Select(t => t.Name).ToHashSet();
        Assert.Superset(new HashSet<string> { "observe", "run_task", "task_status", "stop", "set_mode", "act", "point" }, tools);

        var result = await client.CallToolAsync("observe", new Dictionary<string, object?> { ["screenshot"] = true });
        Assert.NotEqual(true, result.IsError);
        var text = Assert.IsType<TextContentBlock>(result.Content[0]).Text;
        Assert.Contains("Notepad", text);
        Assert.Contains("#1 button \"Save\"", text);
        Assert.Contains("800x600", text);
        Assert.Equal("image/jpeg", Assert.IsType<ImageContentBlock>(result.Content[1]).MimeType);

        var drive = await client.CallToolAsync("run_task", new Dictionary<string, object?> { ["text"] = "type hello", ["mode"] = "drive" });
        Assert.True(drive.IsError);
        Assert.Empty(_backend.Requests);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Bearer wrong-token")]
    [InlineData("Basic " + Token)]
    public async Task Calls_without_the_token_are_refused(string? authorization)
    {
        using var http = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint)
        {
            Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"observe","arguments":{}}}""", Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        if (authorization is not null) request.Headers.TryAddWithoutValidation("Authorization", authorization);
        using var response = await http.SendAsync(request);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Requests_from_a_web_page_are_refused_even_with_the_token()
    {
        using var http = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + Token);
        request.Headers.TryAddWithoutValidation("Origin", "https://evil.example");
        using var response = await http.SendAsync(request);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task The_stdio_pipe_needs_the_token_then_speaks_mcp()
    {
        await using (var bad = await Connect())
        {
            await Write(bad, "SKYFALL-MCP wrong");
            Assert.Equal("NO", await ReadLine(bad));
        }

        await using var pipe = await Connect();
        await Write(pipe, "SKYFALL-MCP " + Token);
        Assert.Equal("OK", await ReadLine(pipe));

        await Write(pipe, """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"1"}}}""");
        var init = JsonDocument.Parse((await ReadLine(pipe))!).RootElement;
        Assert.Equal("skyfall", init.GetProperty("result").GetProperty("serverInfo").GetProperty("name").GetString());

        await Write(pipe, """{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        await Write(pipe, """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"act","arguments":{"line":"press ctrl+s"}}}""");
        var call = JsonDocument.Parse((await ReadLine(pipe))!).RootElement;
        Assert.Equal(2, call.GetProperty("id").GetInt32());
        Assert.Equal(["press ctrl+s"], Assert.Single(_backend.Requests).Lines);
    }

    [Fact]
    public async Task The_stdio_bridge_carries_mcp_to_the_running_host()
    {
        // stdin: the test writes, the bridge reads. stdout: the bridge writes, the test reads.
        using var stdinWriter = new AnonymousPipeServerStream(PipeDirection.Out);
        using var stdin = new AnonymousPipeClientStream(PipeDirection.In, stdinWriter.ClientSafePipeHandle);
        using var stdoutReader = new AnonymousPipeServerStream(PipeDirection.In);
        using var stdout = new AnonymousPipeClientStream(PipeDirection.Out, stdoutReader.ClientSafePipeHandle);
        var stderr = new StringWriter();
        var bridge = Task.Run(() => McpStdio.BridgeAsync(_pipe, Token, stdin, stdout, stderr));

        await Write(stdinWriter, """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"1"}}}""");
        var init = JsonDocument.Parse((await ReadLine(stdoutReader))!).RootElement;
        Assert.Equal("skyfall", init.GetProperty("result").GetProperty("serverInfo").GetProperty("name").GetString());
        await Write(stdinWriter, """{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        await Write(stdinWriter, """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"observe","arguments":{"screenshot":false}}}""");
        var observe = (await ReadLine(stdoutReader))!;
        Assert.Contains("Notepad", observe);

        stdinWriter.Dispose(); // the client went away: the bridge ends cleanly
        Assert.Equal(0, await bridge.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal("", stderr.ToString());
    }

    [Fact]
    public async Task The_stdio_bridge_with_a_stale_token_says_so_on_stderr()
    {
        var stderr = new StringWriter();
        var code = await McpStdio.BridgeAsync(_pipe, "stale", new MemoryStream(), new MemoryStream(), stderr);
        Assert.Equal(1, code);
        Assert.Contains("token", stderr.ToString());
    }

    private async Task<NamedPipeClientStream> Connect()
    {
        var pipe = new NamedPipeClientStream(".", _pipe, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(5000);
        return pipe;
    }

    private static async Task Write(Stream s, string line)
    {
        await s.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"));
        await s.FlushAsync();
    }

    private static async Task<string?> ReadLine(Stream s)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var bytes = new List<byte>();
        var one = new byte[1];
        while (await s.ReadAsync(one, cts.Token) == 1)
        {
            if (one[0] == '\n') return Encoding.UTF8.GetString(bytes.ToArray()).TrimEnd('\r');
            bytes.Add(one[0]);
        }
        return null;
    }
}
