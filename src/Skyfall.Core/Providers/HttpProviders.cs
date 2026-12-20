using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Skyfall.Core.Commands;

namespace Skyfall.Core.Providers;

/// <summary>Shared HTTP plumbing: one HttpClient, SSE parsing, error messages with keys scrubbed out.</summary>
public static partial class Http
{
    public static HttpClient Client { get; } = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        ConnectTimeout = TimeSpan.FromSeconds(10),
    })
    {
        Timeout = Timeout.InfiniteTimeSpan, // each call has its own cancellation
    };

    /// <summary>Reads Server-Sent Events, yielding each event's data.</summary>
    public static async IAsyncEnumerable<(string? Event, string Data)> ReadSseAsync(
        HttpResponseMessage response, [EnumeratorCancellation] CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        string? eventName = null;
        var data = new StringBuilder();
        while (true)
        {
            var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
            if (line is null) break;
            if (line.Length == 0)
            {
                if (data.Length > 0) yield return (eventName, data.ToString());
                eventName = null;
                data.Clear();
                continue;
            }
            if (line.StartsWith(':')) continue;
            if (line.StartsWith("event:", StringComparison.Ordinal)) eventName = line[6..].Trim();
            else if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                if (data.Length > 0) data.Append('\n');
                data.Append(line.AsSpan(5).TrimStart());
            }
        }
        if (data.Length > 0) yield return (eventName, data.ToString());
    }

    public static async Task EnsureOkAsync(HttpResponseMessage response, string vendor, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode) return;
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var detail = Scrub(ExtractMessage(body) ?? body);
        if (detail.Length > 300) detail = detail[..300];
        var auth = response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden;
        var plain = response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => $"{vendor} did not accept the key",
            HttpStatusCode.Forbidden => $"{vendor} refused this key for this model",
            HttpStatusCode.NotFound => $"{vendor} does not know this model",
            HttpStatusCode.TooManyRequests => $"{vendor} says too many requests or no credit left",
            _ when (int)response.StatusCode >= 500 => $"{vendor} had a problem on its side",
            _ => $"{vendor} refused the request",
        };
        throw new ProviderException($"{plain} ({(int)response.StatusCode}): {detail}", auth);
    }

    private static string? ExtractMessage(string body)
    {
        try
        {
            var node = JsonNode.Parse(body);
            return node?["error"]?["message"]?.GetValue<string>()
                ?? node?["error"]?.GetValue<string>()
                ?? node?["message"]?.GetValue<string>();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Removes anything that looks like an API key from text that will be shown or logged.</summary>
    public static string Scrub(string text) => KeyLikeRegex().Replace(text, "[key removed]");

    [GeneratedRegex(@"(sk-[A-Za-z0-9_\-]{8,}|AIza[0-9A-Za-z_\-]{20,}|gsk_[A-Za-z0-9]{10,}|Bearer\s+[A-Za-z0-9._\-]{10,})")]
    private static partial Regex KeyLikeRegex();

    public static string DataUrl(ImageInput image) => $"data:{image.MediaType};base64,{Convert.ToBase64String(image.Data)}";

    public static StringContent Json(JsonNode body) => new(body.ToJsonString(), Encoding.UTF8, "application/json");
}

/// <summary>OpenAI Responses API, streamed.</summary>
public sealed class OpenAIProvider(string model, IKeyStore keys, string? baseUrl = null) : IModelProvider
{
    public VendorInfo Vendor => Vendors.OpenAI;
    public string Model { get; } = model;
    public CoordinateSpace Space => CoordinateSpace.Pixels;

    public async IAsyncEnumerable<ModelChunk> StreamAsync(ModelRequest request, [EnumeratorCancellation] CancellationToken ct)
    {
        var key = keys.Get(Vendor.KeyName!) ?? throw new ProviderException("No OpenAI key is saved", authProblem: true);
        var content = new JsonArray { new JsonObject { ["type"] = "input_text", ["text"] = request.UserText } };
        foreach (var img in request.Images)
            content.Add(new JsonObject { ["type"] = "input_image", ["image_url"] = Http.DataUrl(img), ["detail"] = "high" });
        var body = new JsonObject
        {
            ["model"] = Model,
            ["instructions"] = request.System,
            ["input"] = new JsonArray { new JsonObject { ["role"] = "user", ["content"] = content } },
            ["max_output_tokens"] = request.MaxTokens,
            ["stream"] = true,
            ["store"] = false,
            ["reasoning"] = new JsonObject { ["effort"] = request.Effort switch { Effort.Fast => "low", Effort.Balanced => "medium", _ => "high" } },
        };
        if (request.Json) body["text"] = new JsonObject { ["format"] = new JsonObject { ["type"] = "json_object" } };

        using var msg = new HttpRequestMessage(HttpMethod.Post, $"{(baseUrl ?? Vendor.DefaultBaseUrl)!.TrimEnd('/')}/responses")
        {
            Content = Http.Json(body),
        };
        msg.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var response = await Http.Client.SendAsync(msg, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        await Http.EnsureOkAsync(response, "OpenAI", ct).ConfigureAwait(false);

        var stop = StopKind.EndOfTurn;
        await foreach (var (evt, data) in Http.ReadSseAsync(response, ct).ConfigureAwait(false))
        {
            JsonNode? node;
            try { node = JsonNode.Parse(data); } catch (JsonException) { continue; }
            var type = node?["type"]?.GetValue<string>() ?? evt;
            switch (type)
            {
                case "response.output_text.delta":
                    yield return new ModelChunk(node?["delta"]?.GetValue<string>() ?? "");
                    break;
                case "response.incomplete":
                    stop = StopKind.Truncated;
                    break;
                case "response.refusal.delta":
                    stop = StopKind.Refused;
                    break;
                case "error" or "response.failed":
                    var message = node?["error"]?["message"]?.GetValue<string>() ?? node?["message"]?.GetValue<string>() ?? "unknown error";
                    throw new ProviderException("OpenAI stopped: " + Http.Scrub(message));
            }
        }
        yield return new ModelChunk("", stop);
    }
}

/// <summary>Google Gemini generateContent, streamed. Gemini models write coordinates on a 0–1000 grid.</summary>
public sealed class GeminiProvider(string model, IKeyStore keys) : IModelProvider
{
    public VendorInfo Vendor => Vendors.Gemini;
    public string Model { get; } = model;
    public CoordinateSpace Space => CoordinateSpace.Grid1000;

    public async IAsyncEnumerable<ModelChunk> StreamAsync(ModelRequest request, [EnumeratorCancellation] CancellationToken ct)
    {
        var key = keys.Get(Vendor.KeyName!) ?? throw new ProviderException("No Gemini key is saved", authProblem: true);
        var parts = new JsonArray { new JsonObject { ["text"] = request.UserText } };
        foreach (var img in request.Images)
            parts.Add(new JsonObject { ["inline_data"] = new JsonObject { ["mime_type"] = img.MediaType, ["data"] = Convert.ToBase64String(img.Data) } });
        var generation = new JsonObject { ["maxOutputTokens"] = request.MaxTokens };
        if (request.Json) generation["responseMimeType"] = "application/json";
        var body = new JsonObject
        {
            ["systemInstruction"] = new JsonObject { ["parts"] = new JsonArray { new JsonObject { ["text"] = request.System } } },
            ["contents"] = new JsonArray { new JsonObject { ["role"] = "user", ["parts"] = parts } },
            ["generationConfig"] = generation,
        };

        using var msg = new HttpRequestMessage(HttpMethod.Post,
            $"{Vendor.DefaultBaseUrl}/models/{Uri.EscapeDataString(Model)}:streamGenerateContent?alt=sse")
        {
            Content = Http.Json(body),
        };
        msg.Headers.Add("x-goog-api-key", key);
        using var response = await Http.Client.SendAsync(msg, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        await Http.EnsureOkAsync(response, "Google", ct).ConfigureAwait(false);

        var stop = StopKind.EndOfTurn;
        await foreach (var (_, data) in Http.ReadSseAsync(response, ct).ConfigureAwait(false))
        {
            JsonNode? node;
            try { node = JsonNode.Parse(data); } catch (JsonException) { continue; }
            var candidate = node?["candidates"]?[0];
            var textParts = candidate?["content"]?["parts"]?.AsArray();
            if (textParts is not null)
                foreach (var p in textParts)
                    if (p?["text"] is { } t && p["thought"] is null) yield return new ModelChunk(t.GetValue<string>());
            var finish = candidate?["finishReason"]?.GetValue<string>();
            if (finish == "MAX_TOKENS") stop = StopKind.Truncated;
            else if (finish is "SAFETY" or "RECITATION" or "PROHIBITED_CONTENT" or "BLOCKLIST") stop = StopKind.Refused;
        }
        yield return new ModelChunk("", stop);
    }
}

/// <summary>Any OpenAI-compatible Chat Completions server: OpenRouter, Ollama, LM Studio, vLLM...</summary>
public sealed class ChatCompletionsProvider(VendorInfo vendor, string model, IKeyStore keys, string? baseUrl = null) : IModelProvider
{
    public VendorInfo Vendor { get; } = vendor;
    public string Model { get; } = model;
    public CoordinateSpace Space => Vendor.Space;

    public async IAsyncEnumerable<ModelChunk> StreamAsync(ModelRequest request, [EnumeratorCancellation] CancellationToken ct)
    {
        string? key = null;
        if (Vendor.KeyName is { } keyName)
        {
            key = keys.Get(keyName);
            if (key is null && Vendor == Vendors.OpenRouter)
                throw new ProviderException("No OpenRouter key is saved", authProblem: true);
        }
        var content = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = request.UserText } };
        foreach (var img in request.Images)
            content.Add(new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = Http.DataUrl(img) } });
        var body = new JsonObject
        {
            ["model"] = Model,
            ["messages"] = new JsonArray
            {
                new JsonObject { ["role"] = "system", ["content"] = request.System },
                new JsonObject { ["role"] = "user", ["content"] = content },
            },
            ["max_tokens"] = request.MaxTokens,
            ["stream"] = true,
        };
        if (request.Json) body["response_format"] = new JsonObject { ["type"] = "json_object" };

        var root = (baseUrl ?? Vendor.DefaultBaseUrl ?? throw new ProviderException("No server address is set")).TrimEnd('/');
        using var msg = new HttpRequestMessage(HttpMethod.Post, $"{root}/chat/completions") { Content = Http.Json(body) };
        if (key is not null) msg.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        if (Vendor == Vendors.OpenRouter)
        {
            msg.Headers.Add("X-Title", "Skyfall");
        }

        HttpResponseMessage response;
        try
        {
            response = await Http.Client.SendAsync(msg, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex) when (Vendor.IsLocal)
        {
            throw new ProviderException($"{Vendor.DisplayName} is not answering at {root}. Is it running?", inner: ex);
        }
        using (response)
        {
            await Http.EnsureOkAsync(response, Vendor.DisplayName, ct).ConfigureAwait(false);
            var stop = StopKind.EndOfTurn;
            await foreach (var (_, data) in Http.ReadSseAsync(response, ct).ConfigureAwait(false))
            {
                if (data == "[DONE]") break;
                JsonNode? node;
                try { node = JsonNode.Parse(data); } catch (JsonException) { continue; }
                if (node?["error"] is { } err)
                    throw new ProviderException($"{Vendor.DisplayName} stopped: {Http.Scrub(err["message"]?.ToString() ?? err.ToString())}");
                var choice = node?["choices"]?[0];
                if (choice?["delta"]?["content"] is { } c && c.GetValueKind() == JsonValueKind.String)
                    yield return new ModelChunk(c.GetValue<string>());
                var finish = choice?["finish_reason"];
                if (finish is not null && finish.GetValueKind() == JsonValueKind.String)
                {
                    var f = finish.GetValue<string>();
                    if (f == "length") stop = StopKind.Truncated;
                    else if (f == "content_filter") stop = StopKind.Refused;
                }
            }
            yield return new ModelChunk("", stop);
        }
    }
}
