using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Skyfall.Core.Data;
using Skyfall.Core.Providers;

namespace Skyfall.Core.Voice;

/// <summary>A voice that turns a piece of text into speech for spoken replies.</summary>
public interface ITextToSpeech
{
    /// <summary>Who receives the text; null when it stays on this PC.</summary>
    string? Company { get; }
    string Name { get; }

    /// <summary>The longest piece of text one call accepts (Groq's limit is 200 characters).</summary>
    int MaxChars { get; }

    /// <summary>Speaks <paramref name="text"/> into a WAV file's bytes. <paramref name="speed"/> 1 is normal.</summary>
    Task<byte[]> SynthesizeAsync(string text, double speed, CancellationToken ct);
}

/// <summary>
/// Uses <paramref name="primary"/> and, when it fails for any reason other than being stopped, switches to
/// <paramref name="fallback"/> for this and every later piece (so a missing key or an outage still speaks).
/// </summary>
public sealed class FallbackVoice(ITextToSpeech primary, ITextToSpeech fallback, Action<Exception>? failed = null) : ITextToSpeech
{
    private bool _failed;

    public string? Company => _failed ? fallback.Company : primary.Company;
    public string Name => _failed ? fallback.Name : primary.Name;
    public int MaxChars => Math.Min(primary.MaxChars, fallback.MaxChars);
    public bool UsedFallback => _failed;

    public async Task<byte[]> SynthesizeAsync(string text, double speed, CancellationToken ct)
    {
        if (!_failed)
        {
            try
            {
                return await primary.SynthesizeAsync(text, speed, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _failed = true;
                failed?.Invoke(ex);
            }
        }
        return await fallback.SynthesizeAsync(text, speed, ct).ConfigureAwait(false);
    }
}

/// <summary>Gemini's text-to-speech models, through the Interactions API.</summary>
public sealed class GeminiVoice(string voice, IKeyStore keys, string model = GeminiVoice.DefaultModel) : ITextToSpeech
{
    public const string DefaultModel = "gemini-3.8-flash-lite-tts";

    public string? Company => "Google";
    public string Name => $"Google Gemini ({voice})";
    public int MaxChars => 1000;

    public async Task<byte[]> SynthesizeAsync(string text, double speed, CancellationToken ct)
    {
        var key = keys.Get(Vendors.Gemini.KeyName!) ?? throw new ProviderException("No Gemini key is saved", authProblem: true);
        using var msg = new HttpRequestMessage(HttpMethod.Post, $"{Vendors.Gemini.DefaultBaseUrl}/interactions") { Content = Http.Json(Body(model, voice, text)) };
        msg.Headers.Add("x-goog-api-key", key);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(30));
        using var response = await Http.Client.SendAsync(msg, cts.Token).ConfigureAwait(false);
        await Http.EnsureOkAsync(response, "Google", cts.Token).ConfigureAwait(false);
        return Audio(await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false));
    }

    /// <summary>The request body: one text part, audio out, one prebuilt voice, not stored.</summary>
    public static JsonObject Body(string model, string voice, string text) => new()
    {
        ["model"] = model,
        ["input"] = new JsonArray
        {
            new JsonObject
            {
                ["type"] = "user_input",
                ["content"] = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = text } },
            },
        },
        ["response_format"] = new JsonObject { ["type"] = "audio" },
        ["store"] = false, // don't keep the reply's text or audio on Google's side for later retrieval
        ["generation_config"] = new JsonObject
        {
            ["speech_config"] = new JsonArray { new JsonObject { ["voice"] = voice } },
        },
    };

    /// <summary>
    /// The WAV in a response: the last audio part of the model's output (steps[].content[], type "audio",
    /// base64 in "data"). Raw 16-bit PCM (audio/l16) is wrapped in a 24 kHz WAV header.
    /// </summary>
    public static byte[] Audio(string json)
    {
        var root = JsonNode.Parse(json);
        JsonNode? audio = null;
        foreach (var step in root?["steps"]?.AsArray() ?? [])
        {
            if (step?["type"]?.GetValue<string>() is { } t && t != "model_output") continue;
            foreach (var part in step?["content"]?.AsArray() ?? [])
                if (part?["type"]?.GetValue<string>() == "audio" && part["data"] is not null) audio = part;
        }
        audio ??= FindAudio(root); // tolerate small changes in where the API puts it
        if (audio?["data"]?.GetValue<string>() is not { Length: > 0 } data)
            throw new ProviderException("Google sent no audio back. Try again, or pick another voice.");
        var bytes = Convert.FromBase64String(data);
        return Wav.IsWav(bytes) ? bytes : Wav.FromPcm16(bytes, 24000);
    }

    private static JsonNode? FindAudio(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject o:
                if (o["type"]?.GetValueKind() == System.Text.Json.JsonValueKind.String && o["type"]!.GetValue<string>() == "audio" && o["data"] is not null) return o;
                foreach (var (_, child) in o)
                    if (FindAudio(child) is { } found) return found;
                return null;
            case JsonArray a:
                JsonNode? last = null;
                foreach (var child in a)
                    if (FindAudio(child) is { } found) last = found;
                return last;
            default:
                return null;
        }
    }
}

/// <summary>Groq's text-to-speech (Canopy Labs' Orpheus), an OpenAI-style /audio/speech endpoint.</summary>
public sealed class GroqVoice(string voice, IKeyStore keys) : ITextToSpeech
{
    public const string Model = "canopylabs/orpheus-v1-english";

    public string? Company => "Groq";
    public string Name => $"Groq Orpheus ({voice})";
    public int MaxChars => 200; // Groq's limit per request

    public async Task<byte[]> SynthesizeAsync(string text, double speed, CancellationToken ct)
    {
        var key = keys.Get(Vendors.Groq.KeyName!) ?? throw new ProviderException("No Groq key is saved", authProblem: true);
        using var msg = new HttpRequestMessage(HttpMethod.Post, $"{Vendors.Groq.DefaultBaseUrl}/audio/speech") { Content = Http.Json(Body(voice, text)) };
        msg.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(30));
        using var response = await Http.Client.SendAsync(msg, cts.Token).ConfigureAwait(false);
        await Http.EnsureOkAsync(response, "Groq", cts.Token).ConfigureAwait(false);
        var bytes = await response.Content.ReadAsByteArrayAsync(cts.Token).ConfigureAwait(false);
        return Wav.IsWav(bytes) ? bytes : throw new ProviderException("Groq sent something that isn't audio. Try again, or pick another voice.");
    }

    public static JsonObject Body(string voice, string text) => new()
    {
        ["model"] = Model,
        ["input"] = text.Length > 200 ? text[..200] : text,
        ["voice"] = voice,
        ["response_format"] = "wav",
    };
}

/// <summary>Small WAV helpers for spoken replies.</summary>
public static class Wav
{
    public static bool IsWav(byte[] bytes) =>
        bytes.Length >= 12 && bytes[0] == 'R' && bytes[1] == 'I' && bytes[2] == 'F' && bytes[3] == 'F' && bytes[8] == 'W' && bytes[9] == 'A' && bytes[10] == 'V' && bytes[11] == 'E';

    /// <summary>16-bit mono little-endian PCM to a WAV file.</summary>
    public static byte[] FromPcm16(byte[] pcm, int sampleRate) => new AudioClip(pcm, sampleRate).ToWav();

    /// <summary>Float samples (-1..1) to a 16-bit mono WAV file.</summary>
    public static byte[] FromFloat(float[] samples, int sampleRate)
    {
        var pcm = new byte[samples.Length * 2];
        for (var i = 0; i < samples.Length; i++)
        {
            var v = (short)Math.Clamp(Math.Round(samples[i] * 32767.0), short.MinValue, short.MaxValue);
            pcm[2 * i] = (byte)v;
            pcm[2 * i + 1] = (byte)(v >> 8);
        }
        return FromPcm16(pcm, sampleRate);
    }
}
