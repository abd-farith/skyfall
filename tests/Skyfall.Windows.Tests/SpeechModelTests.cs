using System.Diagnostics;
using Skyfall.Core.Data;
using Skyfall.Core.Voice;
using Skyfall.Windows.Voice;
using Xunit.Abstractions;

namespace Skyfall.Windows.Tests;

/// <summary>
/// End-to-end check of on-device speech recognition with a real model. Opt-in, because it downloads
/// a large model the first time: set SKYFALL_SPEECH_TEST=1, and optionally SKYFALL_SPEECH_MODEL to a model id
/// (large-v3-turbo, large-v3, parakeet:v3, canary:180m-flash; default: the recommended model).
/// </summary>
[Collection("desktop")]
public sealed class SpeechModelTests(ITestOutputHelper output)
{
    private const string Sentence = "Open the downloads folder and search for the quarterly report from Priya.";

    [Fact]
    public async Task Model_downloads_and_transcribes_speech()
    {
        if (Environment.GetEnvironmentVariable("SKYFALL_SPEECH_TEST") != "1")
        {
            output.WriteLine("Skipped: set SKYFALL_SPEECH_TEST=1 to run (downloads the model the first time).");
            return;
        }
        var model = ChosenModel();

        if (!LocalSpeech.IsInstalled(model))
        {
            var watch = Stopwatch.StartNew();
            await LocalSpeech.DownloadAsync(model, new Progress<double>(), CancellationToken.None);
            output.WriteLine($"Downloaded {model.Name} ({model.Size}) in {watch.Elapsed.TotalSeconds:0} s and verified its SHA-256.");
        }

        var clip = await SpeakAsync(Sentence);
        using var whisper = LocalSpeech.TryLoad(model.Id)!;
        Assert.Equal(model.Id, whisper.Current.Id);

        var load = Stopwatch.StartNew();
        await whisper.WarmUpAsync();
        load.Stop();
        var run = Stopwatch.StartNew();
        var text = await whisper.TranscribeAsync(clip, "auto", CancellationToken.None);
        run.Stop();

        output.WriteLine($"Model: {model.Name} on {whisper.Accelerator}");
        using (var self = Process.GetCurrentProcess()) output.WriteLine($"Test process working set with the model loaded: {self.WorkingSet64 / 1_000_000} MB");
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
        var model = ChosenModel();
        if (!LocalSpeech.IsInstalled(model))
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

        using var whisper = LocalSpeech.TryLoad(model.Id)!;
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
        var model = ChosenModel();
        if (!LocalSpeech.IsInstalled(model))
        {
            output.WriteLine($"Skipped: {model.Name} isn't downloaded.");
            return;
        }
        using var whisper = LocalSpeech.TryLoad(model.Id)!;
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
            output.WriteLine($"{name}: {model.Name} said \"{raw}\" -> kept \"{kept}\"");
            if (kept.Length > 0) failures.Add($"{name}: \"{kept}\"");
        }
        Assert.True(failures.Count == 0, "Noise became words: " + string.Join("; ", failures));
    }

    [Fact]
    public async Task Long_clips_are_transcribed_from_start_to_end()
    {
        if (Environment.GetEnvironmentVariable("SKYFALL_SPEECH_TEST") != "1")
        {
            output.WriteLine("Skipped: set SKYFALL_SPEECH_TEST=1 to run.");
            return;
        }
        var model = ChosenModel();
        if (!LocalSpeech.IsInstalled(model))
        {
            output.WriteLine($"Skipped: {model.Name} isn't downloaded.");
            return;
        }
        using var engine = LocalSpeech.TryLoad(model.Id)!;
        await engine.WarmUpAsync();

        // About 10, 30 and 90 seconds of speech: the times show what a preview of that much speech costs.
        var sentences = new[]
        {
            "Open the downloads folder and search for the quarterly report from Priya.",
            "Then copy the summary table into a new email to the finance team.",
            "Check that the totals match last month and flag anything that looks wrong.",
            "After that, schedule a meeting with Daniel for Thursday afternoon.",
            "Remind me to call the bank about the mortgage paperwork tomorrow morning.",
            "Finally, close every window except the browser and turn on dark mode.",
        };
        foreach (var count in new[] { 1, 3, 9 })
        {
            var text = string.Join(" ", Enumerable.Range(0, count * 2).Select(i => sentences[i % sentences.Length]));
            var clip = await SpeakAsync(text);
            var run = Stopwatch.StartNew();
            var heard = await engine.TranscribeAsync(clip, "auto", CancellationToken.None);
            run.Stop();
            output.WriteLine($"{clip.Duration.TotalSeconds:0} s of speech on {engine.Accelerator}: {run.Elapsed.TotalSeconds:0.00} s");
            var first = Normalize(sentences[0]).Split(' ');
            var last = Normalize(sentences[(count * 2 - 1) % sentences.Length]).Split(' ');
            var tail = Normalize(heard);
            tail = tail[Math.Max(0, tail.Length - 120)..];
            output.WriteLine($"  heard {heard.Length} characters: …{heard[Math.Max(0, heard.Length - 100)..]}");
            Assert.True(first.Count(w => Normalize(heard).Contains(w, StringComparison.Ordinal)) >= first.Length - 2, $"The start is missing: {heard}");
            Assert.True(last.Count(w => tail.Contains(w, StringComparison.Ordinal)) >= last.Length - 3, $"The end is missing: {heard}");
        }
    }

    [Fact]
    public async Task Canary_transcribes_the_language_that_is_set()
    {
        if (Environment.GetEnvironmentVariable("SKYFALL_SPEECH_TEST") != "1")
        {
            output.WriteLine("Skipped: set SKYFALL_SPEECH_TEST=1 to run.");
            return;
        }
        if (!LocalSpeech.IsInstalled(SpeechModels.Canary))
        {
            output.WriteLine("Skipped: Canary isn't downloaded.");
            return;
        }
        var voice = global::Windows.Media.SpeechSynthesis.SpeechSynthesizer.AllVoices
            .FirstOrDefault(v => v.Language.StartsWith("de", StringComparison.OrdinalIgnoreCase)
                                 || v.Language.StartsWith("fr", StringComparison.OrdinalIgnoreCase)
                                 || v.Language.StartsWith("es", StringComparison.OrdinalIgnoreCase));
        if (voice is null)
        {
            output.WriteLine("Skipped: no German, French or Spanish Windows voice is installed.");
            return;
        }
        var language = voice.Language[..2].ToLowerInvariant();
        var sentence = language switch
        {
            "de" => "Öffne den Ordner Downloads und suche den Quartalsbericht.",
            "fr" => "Ouvre le dossier des téléchargements et cherche le rapport trimestriel.",
            _ => "Abre la carpeta de descargas y busca el informe trimestral.",
        };
        var clip = await SpeakAsync(sentence, voice);
        using var canary = LocalSpeech.TryLoad(SpeechModels.Canary.Id)!;
        var english = await canary.TranscribeAsync(clip, "en", CancellationToken.None);
        var native = await canary.TranscribeAsync(clip, language, CancellationToken.None);
        output.WriteLine($"{voice.DisplayName} ({voice.Language}). As en: {english} · as {language}: {native}");
        var words = Normalize(sentence).Split(' ');
        var heard = Normalize(native);
        Assert.True(words.Count(w => heard.Contains(w, StringComparison.Ordinal)) >= words.Length - 3, $"Heard: {native}");
    }

    [Fact]
    public async Task Canary_switches_to_the_language_that_is_set()
    {
        if (Environment.GetEnvironmentVariable("SKYFALL_SPEECH_TEST") != "1")
        {
            output.WriteLine("Skipped: set SKYFALL_SPEECH_TEST=1 to run.");
            return;
        }
        if (!LocalSpeech.IsInstalled(SpeechModels.Canary))
        {
            output.WriteLine("Skipped: Canary isn't downloaded.");
            return;
        }
        // The German sample that ships with the model, from the same pinned revision.
        var url = SpeechModels.Canary.Files[0].Url.Replace("encoder.int8.onnx", "test_wavs/de.wav");
        var wav = await Skyfall.Core.Providers.Http.Client.GetByteArrayAsync(url);
        Assert.Equal("36d3c4845b9808a1656a2a2e92d884590e2db94389e6fe559643291ae0cd3710", Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(wav)));
        var clip = FromWav(wav);

        using var canary = LocalSpeech.TryLoad(SpeechModels.Canary.Id)!;
        await canary.WarmUpAsync(); // loads with "auto", which is English on this PC unless Windows is German
        var english = await canary.TranscribeAsync(clip, "en", CancellationToken.None);
        var german = await canary.TranscribeAsync(clip, "de", CancellationToken.None);
        var again = await canary.TranscribeAsync(clip, "en", CancellationToken.None);
        output.WriteLine($"As en: {english}");
        output.WriteLine($"As de: {german}");
        output.WriteLine($"As en again: {again}");
        Assert.NotEqual(english, german);
        Assert.Equal(english, again);
        Assert.Contains(german.Split(' ', StringSplitOptions.RemoveEmptyEntries), w => Normalize(w) is "und" or "die" or "der" or "das" or "ist" or "nicht" or "ich" or "sie" or "es" or "wir");
    }

    [Theory]
    [InlineData(true)]  // through the folder's short 8.3 name
    [InlineData(false)] // a drive without short names: a plain error, never a crash
    public async Task Models_load_from_a_folder_with_accented_letters(bool shortPaths)
    {
        if (Environment.GetEnvironmentVariable("SKYFALL_SPEECH_TEST") != "1")
        {
            output.WriteLine("Skipped: set SKYFALL_SPEECH_TEST=1 to run.");
            return;
        }
        var model = SpeechModels.Canary; // the smallest sherpa-onnx model
        if (!LocalSpeech.IsInstalled(model))
        {
            output.WriteLine("Skipped: Canary isn't downloaded.");
            return;
        }
        var sources = model.Files.Select(f => LocalSpeech.PathFor(model, f)).ToList();
        var root = SkyfallPaths.Root;
        var temp = Path.Combine(Path.GetTempPath(), "Skyfall Zoë Ünïcødé ✓");
        try
        {
            SkyfallPaths.Root = temp;
            LocalSherpa.UseShortPaths = shortPaths;
            foreach (var (f, source) in model.Files.Zip(sources))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LocalSpeech.PathFor(model, f))!);
                File.Copy(source, LocalSpeech.PathFor(model, f), overwrite: true);
            }
            output.WriteLine($"Model folder: {Path.GetDirectoryName(LocalSpeech.PathFor(model, model.Files[0]))}");
            using var engine = LocalSpeech.TryLoad(model.Id)!;
            var clip = await SpeakAsync(Sentence);
            if (!shortPaths)
            {
                var error = await Assert.ThrowsAsync<InvalidOperationException>(() => engine.TranscribeAsync(clip, "en", CancellationToken.None));
                output.WriteLine($"Without short names: {error.Message}");
                return;
            }
            var text = await engine.TranscribeAsync(clip, "en", CancellationToken.None);
            output.WriteLine($"Heard: {text}");
            Assert.Contains("downloads", text, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            SkyfallPaths.Root = root;
            LocalSherpa.UseShortPaths = true;
            try { Directory.Delete(temp, recursive: true); } catch { /* still loaded */ }
        }
    }

    /// <summary>SKYFALL_SPEECH_MODEL (a model id such as large-v3 or parakeet:v3), or the recommended model.</summary>
    private static SpeechModel ChosenModel() =>
        SpeechModels.Find(Environment.GetEnvironmentVariable("SKYFALL_SPEECH_MODEL")) ?? SpeechModels.Recommended("auto");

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
    internal static async Task<AudioClip> SpeakAsync(string text, global::Windows.Media.SpeechSynthesis.VoiceInformation? voice = null)
    {
        using var synth = new global::Windows.Media.SpeechSynthesis.SpeechSynthesizer();
        if (voice is not null) synth.Voice = voice;
        using var stream = await synth.SynthesizeTextToStreamAsync(text);
        using var net = stream.AsStreamForRead();
        using var ms = new MemoryStream();
        await net.CopyToAsync(ms);
        return FromWav(ms.ToArray());
    }

    /// <summary>A 16-bit WAV file as 16 kHz mono PCM, as the microphone would give it.</summary>
    private static AudioClip FromWav(byte[] wav)
    {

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
