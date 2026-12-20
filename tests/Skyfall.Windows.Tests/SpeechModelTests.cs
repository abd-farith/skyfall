using System.Diagnostics;
using Skyfall.Core.Voice;
using Skyfall.Windows.Voice;
using Xunit.Abstractions;

namespace Skyfall.Windows.Tests;

/// <summary>
/// End-to-end check of on-device speech recognition with a real model. Opt-in, because it downloads
/// a large model the first time: set SKYFALL_SPEECH_TEST=1 (and optionally SKYFALL_SPEECH_MODEL=large-v3).
/// </summary>
[Collection("desktop")]
public sealed class SpeechModelTests(ITestOutputHelper output)
{
    private const string Sentence = "Open the downloads folder and search for the quarterly report from Priya.";

    [Fact]
    public async Task Large_v3_model_downloads_and_transcribes_speech()
    {
        if (Environment.GetEnvironmentVariable("SKYFALL_SPEECH_TEST") != "1")
        {
            output.WriteLine("Skipped: set SKYFALL_SPEECH_TEST=1 to run (downloads the model the first time).");
            return;
        }
        var model = LocalWhisper.Find(Environment.GetEnvironmentVariable("SKYFALL_SPEECH_MODEL") ?? LocalWhisper.Default.Id) ?? LocalWhisper.Default;

        if (!LocalWhisper.IsInstalled(model))
        {
            var watch = Stopwatch.StartNew();
            await LocalWhisper.DownloadAsync(model, new Progress<double>(), CancellationToken.None);
            output.WriteLine($"Downloaded {model.Name} ({model.Size}) in {watch.Elapsed.TotalSeconds:0} s and verified its SHA-256.");
        }

        var clip = await SpeakAsync(Sentence);
        using var whisper = LocalWhisper.TryLoad(model.Id)!;
        Assert.Equal(model.Id, whisper.Current.Id);

        var load = Stopwatch.StartNew();
        await whisper.WarmUpAsync();
        load.Stop();
        var run = Stopwatch.StartNew();
        var text = await whisper.TranscribeAsync(clip, "auto", CancellationToken.None);
        run.Stop();

        output.WriteLine($"Model: {model.Name} on {LocalWhisper.Accelerator}");
        output.WriteLine($"Load: {load.Elapsed.TotalSeconds:0.0} s · transcribe {clip.Duration.TotalSeconds:0.0} s of speech: {run.Elapsed.TotalSeconds:0.00} s");
        output.WriteLine($"Heard: {text}");

        var words = Normalize(Sentence).Split(' ');
        var heard = Normalize(text);
        var hits = words.Count(w => heard.Contains(w, StringComparison.Ordinal));
        output.WriteLine($"Words matched: {hits}/{words.Length}");
        Assert.True(hits >= words.Length - 2, $"Too many words missed. Heard: {text}");
    }

    [Fact]
    public async Task Quiet_speech_from_a_noise_suppressed_mic_is_detected_and_transcribed()
    {
        if (Environment.GetEnvironmentVariable("SKYFALL_SPEECH_TEST") != "1")
        {
            output.WriteLine("Skipped: set SKYFALL_SPEECH_TEST=1 to run.");
            return;
        }
        var model = LocalWhisper.Find(Environment.GetEnvironmentVariable("SKYFALL_SPEECH_MODEL") ?? LocalWhisper.Default.Id) ?? LocalWhisper.Default;
        if (!LocalWhisper.IsInstalled(model))
        {
            output.WriteLine($"Skipped: {model.Name} isn't downloaded.");
            return;
        }

        // Make the spoken sentence as soft as a noise-suppressed laptop mic records it, with silence on both sides.
        var loud = await SpeakAsync(Sentence);
        var quiet = Scale(loud, 1.0 / 40);
        var pcm = new byte[16000 * 2].Concat(quiet.Pcm16).Concat(new byte[16000 * 2]).ToArray();
        var clip = new AudioClip(pcm);
        output.WriteLine($"Quiet clip peak {clip.Peak():0.0000} (silence bar {AudioClip.SilencePeak})");
        Assert.True(clip.Peak() > AudioClip.SilencePeak, "quiet speech would be thrown away as silence");

        // The speech detector, fed the same 10 ms loudness readings the microphone gives (RMS x 4).
        var vad = new VoiceActivity();
        var events = new List<(VoiceActivity.Event, int)>();
        for (var ms = 0; ms * 32 + 320 <= pcm.Length; ms += 10)
        {
            double sum = 0;
            for (var i = 0; i < 160; i++)
            {
                var v = (short)(pcm[ms * 32 + i * 2] | (pcm[ms * 32 + i * 2 + 1] << 8)) / 32768.0;
                sum += v * v;
            }
            if (vad.Push(Math.Min(1, Math.Sqrt(sum / 160) * 4), ms) is not VoiceActivity.Event.None and var e) events.Add((e, ms));
        }
        output.WriteLine("Detector: " + string.Join(", ", events.Select(e => $"{e.Item1} at {e.Item2} ms")) + $" (loudest {vad.Loudest:0.000}, threshold {vad.Threshold:0.000})");
        Assert.Contains(events, e => e.Item1 == VoiceActivity.Event.SpeechStarted);
        Assert.Contains(events, e => e.Item1 == VoiceActivity.Event.SpeechEnded);

        using var whisper = LocalWhisper.TryLoad(model.Id)!;
        var text = await whisper.TranscribeAsync(clip.Louder(), "auto", CancellationToken.None);
        output.WriteLine($"Heard: {text}");
        var words = Normalize(Sentence).Split(' ');
        var heard = Normalize(text);
        Assert.True(words.Count(w => heard.Contains(w, StringComparison.Ordinal)) >= words.Length - 3, $"Heard: {text}");
    }

    [Fact]
    public async Task Noise_alone_never_becomes_words()
    {
        if (Environment.GetEnvironmentVariable("SKYFALL_SPEECH_TEST") != "1")
        {
            output.WriteLine("Skipped: set SKYFALL_SPEECH_TEST=1 to run.");
            return;
        }
        var model = LocalWhisper.Find(Environment.GetEnvironmentVariable("SKYFALL_SPEECH_MODEL") ?? LocalWhisper.Default.Id) ?? LocalWhisper.Default;
        if (!LocalWhisper.IsInstalled(model))
        {
            output.WriteLine($"Skipped: {model.Name} isn't downloaded.");
            return;
        }
        using var whisper = LocalWhisper.TryLoad(model.Id)!;
        var random = new Random(7);
        var failures = new List<string>();
        foreach (var (name, make) in new (string, Func<int, double>)[]
        {
            ("soft hiss", i => (random.NextDouble() - 0.5) * 0.004),
            ("key clicks", i => i % 1600 < 80 ? (random.NextDouble() - 0.5) * 0.15 : (random.NextDouble() - 0.5) * 0.001),
            ("near silence", i => (random.NextDouble() - 0.5) * 0.0006),
        })
        {
            var pcm = new byte[16000 * 2 * 2];
            for (var i = 0; i < pcm.Length / 2; i++)
            {
                var v = (short)Math.Clamp(make(i) * short.MaxValue, short.MinValue, short.MaxValue);
                pcm[i * 2] = (byte)v;
                pcm[i * 2 + 1] = (byte)(v >> 8);
            }
            var clip = new AudioClip(pcm);
            if (clip.Peak() < AudioClip.SilencePeak) { output.WriteLine($"{name}: dropped as silence"); continue; }
            var raw = (await whisper.TranscribeAsync(clip.Louder(), "auto", CancellationToken.None)).Trim();
            var kept = SpeechFilter.IsLikelyNoise(raw) ? "" : raw;
            output.WriteLine($"{name}: whisper said \"{raw}\" -> kept \"{kept}\"");
            if (kept.Length > 0) failures.Add($"{name}: \"{kept}\"");
        }
        Assert.True(failures.Count == 0, "Noise became words: " + string.Join("; ", failures));
    }

    private static AudioClip Scale(AudioClip clip, double gain)
    {
        var output = new byte[clip.Pcm16.Length];
        for (var i = 0; i + 1 < output.Length; i += 2)
        {
            var v = (short)Math.Round((short)(clip.Pcm16[i] | (clip.Pcm16[i + 1] << 8)) * gain);
            output[i] = (byte)v;
            output[i + 1] = (byte)(v >> 8);
        }
        return new AudioClip(output);
    }

    private static string Normalize(string s) =>
        new string(s.ToLowerInvariant().Where(c => char.IsLetterOrDigit(c) || c == ' ').ToArray());

    /// <summary>Speaks the sentence with a Windows voice and converts it to 16 kHz mono PCM, as the microphone would.</summary>
    internal static async Task<AudioClip> SpeakAsync(string text)
    {
        using var synth = new global::Windows.Media.SpeechSynthesis.SpeechSynthesizer();
        using var stream = await synth.SynthesizeTextToStreamAsync(text);
        using var net = stream.AsStreamForRead();
        using var ms = new MemoryStream();
        await net.CopyToAsync(ms);
        var wav = ms.ToArray();

        // Minimal WAV reader: find "fmt " and "data".
        int channels = 1, rate = 16000, bits = 16, dataStart = 0, dataLen = 0;
        for (var i = 12; i + 8 <= wav.Length;)
        {
            var id = System.Text.Encoding.ASCII.GetString(wav, i, 4);
            var len = BitConverter.ToInt32(wav, i + 4);
            if (id == "fmt ")
            {
                channels = BitConverter.ToInt16(wav, i + 10);
                rate = BitConverter.ToInt32(wav, i + 12);
                bits = BitConverter.ToInt16(wav, i + 22);
            }
            else if (id == "data")
            {
                dataStart = i + 8;
                dataLen = Math.Min(len, wav.Length - dataStart);
                break;
            }
            i += 8 + len + (len & 1);
        }
        Assert.Equal(16, bits);
        var frames = dataLen / (2 * channels);
        var mono = new float[frames];
        for (var f = 0; f < frames; f++)
        {
            float sum = 0;
            for (var c = 0; c < channels; c++) sum += BitConverter.ToInt16(wav, dataStart + (f * channels + c) * 2) / 32768f;
            mono[f] = sum / channels;
        }
        var ratio = (double)rate / 16000;
        var outLen = (int)(frames / ratio);
        var pcm = new byte[outLen * 2];
        for (var i = 0; i < outLen; i++)
        {
            var pos = i * ratio;
            var i0 = (int)pos;
            var i1 = Math.Min(i0 + 1, frames - 1);
            var s = mono[i0] * (1 - (pos - i0)) + mono[i1] * (pos - i0);
            var v = (short)Math.Clamp(s * 32767, short.MinValue, short.MaxValue);
            pcm[i * 2] = (byte)v;
            pcm[i * 2 + 1] = (byte)(v >> 8);
        }
        return new AudioClip(pcm);
    }
}
