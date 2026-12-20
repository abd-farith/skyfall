using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Skyfall.Core.Data;
using Skyfall.Core.Providers;

namespace Skyfall.Core.Voice;

/// <summary>16 kHz, 16-bit mono PCM audio of one push-to-talk clip.</summary>
public sealed record AudioClip(byte[] Pcm16, int SampleRate = 16000)
{
    public TimeSpan Duration => TimeSpan.FromSeconds(Pcm16.Length / 2.0 / SampleRate);

    /// <summary>Loudness of the loudest 50 ms window, 0–1. Near zero means silence.</summary>
    public double Peak()
    {
        var window = SampleRate / 20;
        double best = 0;
        for (var start = 0; start + window * 2 <= Pcm16.Length; start += window * 2)
        {
            double sum = 0;
            for (var i = start; i < start + window * 2; i += 2)
            {
                var s = (short)(Pcm16[i] | (Pcm16[i + 1] << 8)) / 32768.0;
                sum += s * s;
            }
            best = Math.Max(best, Math.Sqrt(sum / window));
        }
        return best;
    }

    /// <summary>Below this <see cref="Peak"/>, a clip is silence (matches the speech detector's lowest bar).</summary>
    public const double SilencePeak = 0.0015;

    /// <summary>
    /// The same clip made louder when it's quiet (microphones with Windows' noise processing record speech
    /// softly), so speech recognition hears it clearly: the loudest window is raised toward
    /// <paramref name="targetPeak"/>, at most <paramref name="maxGain"/> times, and samples never clip.
    /// </summary>
    public AudioClip Louder(double targetPeak = 0.25, double maxGain = 8)
    {
        var peak = Peak();
        if (peak <= 0 || peak >= targetPeak) return this;
        var gain = Math.Min(maxGain, targetPeak / peak);
        var output = new byte[Pcm16.Length];
        for (var i = 0; i + 1 < Pcm16.Length; i += 2)
        {
            var s = (short)(Pcm16[i] | (Pcm16[i + 1] << 8)) * gain;
            var v = (short)Math.Clamp(Math.Round(s), short.MinValue, short.MaxValue);
            output[i] = (byte)v;
            output[i + 1] = (byte)(v >> 8);
        }
        return this with { Pcm16 = output };
    }

    /// <summary>
    /// The clip cut into pieces of at most <paramref name="maxSeconds"/>, for models that only take short audio.
    /// Each cut is made at the quietest 50 ms in the last third of a piece, so words are rarely split.
    /// </summary>
    public IReadOnlyList<AudioClip> SplitAtPauses(double maxSeconds = 30)
    {
        var samples = Pcm16.Length / 2;
        var max = (int)(maxSeconds * SampleRate);
        if (samples <= max) return [this];
        var window = SampleRate / 20;
        var step = SampleRate / 100;
        var pieces = new List<AudioClip>();
        var start = 0;
        while (samples - start > max)
        {
            var best = start + max;
            var bestEnergy = double.MaxValue;
            for (var w = start + max * 2 / 3; w + window <= start + max; w += step)
            {
                double sum = 0;
                for (var i = w; i < w + window; i++)
                {
                    var v = (short)(Pcm16[i * 2] | (Pcm16[i * 2 + 1] << 8));
                    sum += (double)v * v;
                }
                if (sum < bestEnergy) { bestEnergy = sum; best = w + window / 2; }
            }
            pieces.Add(new AudioClip(Pcm16[(start * 2)..(best * 2)], SampleRate));
            start = best;
        }
        pieces.Add(new AudioClip(Pcm16[(start * 2)..], SampleRate));
        return pieces;
    }

    public byte[] ToWav()
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write("RIFF"u8);
        w.Write(36 + Pcm16.Length);
        w.Write("WAVE"u8);
        w.Write("fmt "u8);
        w.Write(16);
        w.Write((short)1);
        w.Write((short)1);
        w.Write(SampleRate);
        w.Write(SampleRate * 2);
        w.Write((short)2);
        w.Write((short)16);
        w.Write("data"u8);
        w.Write(Pcm16.Length);
        w.Write(Pcm16);
        w.Flush();
        return ms.ToArray();
    }
}

public interface ISpeechToText
{
    /// <summary>Who hears the audio; null when it stays on this PC.</summary>
    string? Company { get; }
    string Name { get; }
    Task<string> TranscribeAsync(AudioClip clip, string language, CancellationToken ct);
}

/// <summary>OpenAI-style /audio/transcriptions (OpenAI, Groq and compatible servers).</summary>
public sealed class TranscriptionEndpoint(VendorInfo vendor, string model, IKeyStore keys) : ISpeechToText
{
    public string? Company => vendor.Company;
    public string Name => $"{vendor.DisplayName.Replace(" (voice only)", "")} ({model})";

    public async Task<string> TranscribeAsync(AudioClip clip, string language, CancellationToken ct)
    {
        var key = keys.Get(vendor.KeyName!) ?? throw new ProviderException($"No {vendor.DisplayName} key is saved", authProblem: true);
        using var form = new MultipartFormDataContent();
        var audio = new ByteArrayContent(clip.ToWav());
        audio.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        form.Add(audio, "file", "speech.wav");
        form.Add(new StringContent(model), "model");
        if (language is { Length: >= 2 } && language != "auto") form.Add(new StringContent(language), "language");
        form.Add(new StringContent("json"), "response_format");
        using var msg = new HttpRequestMessage(HttpMethod.Post, $"{vendor.DefaultBaseUrl}/audio/transcriptions") { Content = form };
        msg.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(30));
        using var response = await Http.Client.SendAsync(msg, cts.Token).ConfigureAwait(false);
        await Http.EnsureOkAsync(response, vendor.DisplayName, cts.Token).ConfigureAwait(false);
        var json = JsonNode.Parse(await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false));
        return json?["text"]?.GetValue<string>()?.Trim() ?? "";
    }
}

/// <summary>Gemini listens to the clip and writes down exactly what was said.</summary>
public sealed class GeminiTranscriber(string model, IKeyStore keys) : ISpeechToText
{
    public string? Company => "Google";
    public string Name => $"Google Gemini ({model})";

    public async Task<string> TranscribeAsync(AudioClip clip, string language, CancellationToken ct)
    {
        var key = keys.Get(Vendors.Gemini.KeyName!) ?? throw new ProviderException("No Gemini key is saved", authProblem: true);
        var prompt = "Transcribe this speech exactly. Reply with the words only, no quotes, no commentary." +
                     (language is { Length: >= 2 } && language != "auto" ? $" The language is {language}." : "");
        var body = new JsonObject
        {
            ["contents"] = new JsonArray
            {
                new JsonObject
                {
                    ["role"] = "user",
                    ["parts"] = new JsonArray
                    {
                        new JsonObject { ["text"] = prompt },
                        new JsonObject { ["inline_data"] = new JsonObject { ["mime_type"] = "audio/wav", ["data"] = Convert.ToBase64String(clip.ToWav()) } },
                    },
                },
            },
            ["generationConfig"] = new JsonObject { ["maxOutputTokens"] = 400 },
        };
        using var msg = new HttpRequestMessage(HttpMethod.Post, $"{Vendors.Gemini.DefaultBaseUrl}/models/{Uri.EscapeDataString(model)}:generateContent")
        {
            Content = Http.Json(body),
        };
        msg.Headers.Add("x-goog-api-key", key);
        using var response = await Http.Client.SendAsync(msg, ct).ConfigureAwait(false);
        await Http.EnsureOkAsync(response, "Google", ct).ConfigureAwait(false);
        var json = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        var parts = json?["candidates"]?[0]?["content"]?["parts"]?.AsArray();
        return parts is null ? "" : string.Concat(parts.Select(p => p?["text"]?.GetValue<string>() ?? "")).Trim();
    }
}

/// <summary>Picks how speech becomes text, from the user's setting and the keys and models available.</summary>
public static class SpeechChoice
{
    public sealed record Choice(ISpeechToText? Engine, string? Problem);

    public static Choice Pick(SkyfallSettings s, IKeyStore keys, Func<ISpeechToText?> localEngine)
    {
        if (s.Speech == SpeechEngine.Off) return new Choice(null, "Voice input is turned off in Settings.");
        var local = s.Speech is SpeechEngine.OnThisPc or SpeechEngine.Auto ? localEngine() : null;
        if (s.Speech == SpeechEngine.OnThisPc)
            return local is not null ? new Choice(local, null) : new Choice(null, "Download the on-device voice model in Settings › Voice first.");
        if (s.Speech == SpeechEngine.Auto && local is not null) return new Choice(local, null);

        if (keys.Get(Vendors.OpenAI.KeyName!) is not null)
            return new Choice(new TranscriptionEndpoint(Vendors.OpenAI, Vendors.OpenAI.SpeechModel!, keys), null);
        if (keys.Get(Vendors.Groq.KeyName!) is not null)
            return new Choice(new TranscriptionEndpoint(Vendors.Groq, Vendors.Groq.SpeechModel!, keys), null);
        if (keys.Get(Vendors.Gemini.KeyName!) is not null)
            return new Choice(new GeminiTranscriber(Vendors.Gemini.SpeechModel!, keys), null);
        return new Choice(null, "To talk to Skyfall, download the free on-device voice model (Settings › Voice), or add an OpenAI, Groq or Gemini key.");
    }

    /// <summary>Whole-utterance stop words, in a few languages.</summary>
    public static bool IsStop(string text)
    {
        var t = text.Trim().TrimEnd('.', '!').ToLowerInvariant();
        return t is "stop" or "stop it" or "cancel" or "stop stop" or "halt" or "never mind" or "nevermind"
            or "para" or "detente" or "arrête" or "arrete" or "stopp" or "halt stop" or "रुको";
    }
}
