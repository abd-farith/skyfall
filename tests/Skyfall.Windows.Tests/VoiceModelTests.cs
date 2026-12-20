using System.Diagnostics;
using Skyfall.Core.Voice;
using Skyfall.Windows.Voice;
using Xunit.Abstractions;

namespace Skyfall.Windows.Tests;

/// <summary>
/// End-to-end check of the voices for spoken replies. Opt-in, because Supertonic is downloaded (145 MB) the
/// first time: set SKYFALL_TTS_TEST=1. When an on-device speech model is installed, what was spoken is also
/// heard back and compared word by word.
/// </summary>
[Collection("desktop")]
public sealed class VoiceModelTests(ITestOutputHelper output)
{
    private const string Sentence = "I opened your downloads folder and sorted the files by date. The newest report is at the top.";

    [Fact]
    public async Task Supertonic_downloads_and_speaks()
    {
        if (!OptedIn()) return;
        var model = VoiceModels.Supertonic;
        if (!LocalSpeech.IsInstalled(model))
        {
            var watch = Stopwatch.StartNew();
            await LocalSpeech.DownloadAsync(model, new Progress<double>(), CancellationToken.None);
            output.WriteLine($"Downloaded {model.Name} ({model.Size}) in {watch.Elapsed.TotalSeconds:0} s and verified its SHA-256.");
        }

        using var voice = new SupertonicVoice(() => "en");
        var load = Stopwatch.StartNew();
        await voice.WarmUpAsync();
        output.WriteLine($"Load: {load.Elapsed.TotalSeconds:0.0} s");

        foreach (var name in new[] { "F1", "M1" })
        {
            voice.Voice = name;
            var first = SpokenReply.Pieces(Sentence, voice.MaxChars)[0];
            var run = Stopwatch.StartNew();
            var wav = await voice.SynthesizeAsync(first, 1.0, CancellationToken.None);
            run.Stop();
            var clip = ToClip(wav);
            output.WriteLine($"{voice.Name}: {clip.Duration.TotalSeconds:0.0} s of speech made in {run.Elapsed.TotalSeconds:0.00} s");
            Assert.True(Wav.IsWav(wav));
            Assert.InRange(clip.Duration.TotalSeconds, 2, 12);
            Assert.True(clip.Peak() > 0.02, "The voice is silent.");
            await HearBackAsync(clip, first);
        }

        // Stopped before it starts: nothing is made.
        using var stopped = new CancellationTokenSource();
        stopped.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => voice.SynthesizeAsync(Sentence, 1.0, stopped.Token));
    }

    [Fact]
    public async Task Windows_voice_speaks_as_wav()
    {
        if (!OptedIn()) return;
        var voice = new WindowsVoice(null);
        var wav = await voice.SynthesizeAsync("I opened your downloads folder.", 1.0, CancellationToken.None);
        Assert.True(Wav.IsWav(wav));
        var clip = ToClip(wav);
        output.WriteLine($"{voice.Name}: {clip.Duration.TotalSeconds:0.0} s");
        Assert.True(clip.Peak() > 0.02);
        await HearBackAsync(clip, "I opened your downloads folder.");
    }

    /// <summary>
    /// Plays a two-sentence reply through the speakers with the real Speaker, watching the output level: it
    /// must make sound, keep going across pieces, and fall silent soon after Stop (as barge-in, Esc and the
    /// talk shortcut do).
    /// </summary>
    [Theory]
    [InlineData("windows")]
    [InlineData("supertonic")]
    public async Task Speaker_plays_and_stops_at_once(string which)
    {
        if (!OptedIn()) return;
        if (which == "supertonic" && !SupertonicVoice.IsInstalled()) { output.WriteLine("Supertonic not downloaded."); return; }
        using var supertonic = new SupertonicVoice(() => "en");
        ITextToSpeech voice = which == "windows" ? new WindowsVoice(null) : supertonic;
        if (which == "supertonic") await supertonic.WarmUpAsync(); // the app loads it while the request runs
        var device = new NAudio.CoreAudioApi.MMDeviceEnumerator().GetDefaultAudioEndpoint(NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.Role.Multimedia);
        var pid = (uint)Environment.ProcessId;
        double Peak() // this process's own audio only, not other apps playing at the same time
        {
            var sessions = device.AudioSessionManager;
            sessions.RefreshSessions();
            double peak = 0;
            for (var i = 0; i < sessions.Sessions.Count; i++)
                if (sessions.Sessions[i].GetProcessID == pid) peak = Math.Max(peak, sessions.Sessions[i].AudioMeterInformation.MasterPeakValue);
            return peak;
        }

        using var speaker = new Speaker();
        var clock = Stopwatch.StartNew();
        var speaking = speaker.SpeakAsync(
            "Here is the first sentence of a longer reply. And here is a second sentence, which keeps going for quite a while so there is time to stop it.",
            voice, 1.0, ex => output.WriteLine($"failed: {ex.Message}"));

        double firstSound = -1, lastSoundBeforeStop = -1;
        while (clock.Elapsed.TotalSeconds < 10)
        {
            if (Peak() > 0.01)
            {
                if (firstSound < 0) firstSound = clock.Elapsed.TotalSeconds;
                lastSoundBeforeStop = clock.Elapsed.TotalSeconds;
            }
            if (firstSound >= 0 && clock.Elapsed.TotalSeconds - firstSound > 3.5) break; // into the second piece
            await Task.Delay(10);
        }
        output.WriteLine($"{voice.Name}: first sound after {firstSound:0.00} s, still sounding at {lastSoundBeforeStop:0.00} s");
        Assert.True(firstSound >= 0, "No sound came out.");
        Assert.True(lastSoundBeforeStop - firstSound > 3, "Speech stopped early (after the first piece?).");

        var stopAt = clock.Elapsed.TotalSeconds;
        speaker.Stop();
        await speaking.WaitAsync(TimeSpan.FromSeconds(5));
        var lastSound = stopAt;
        while (clock.Elapsed.TotalSeconds - stopAt < 1.5)
        {
            if (Peak() > 0.01) lastSound = clock.Elapsed.TotalSeconds;
            await Task.Delay(10);
        }
        output.WriteLine($"Stopped; last sound {(lastSound - stopAt) * 1000:0} ms after Stop");
        Assert.True(lastSound - stopAt < 0.3, "Speech kept playing after Stop.");
    }

    private sealed class ToneVoice(int sampleRate) : ITextToSpeech
    {
        public string? Company => null;
        public string Name => $"tone {sampleRate} Hz";
        public int MaxChars => 25;
        public Task<byte[]> SynthesizeAsync(string text, double speed, CancellationToken ct)
        {
            var samples = new float[sampleRate]; // one second
            for (var i = 0; i < samples.Length; i++) samples[i] = 0.3f * MathF.Sin(2 * MathF.PI * 440 * i / sampleRate);
            return Task.FromResult(Wav.FromFloat(samples, sampleRate));
        }
    }

    [Theory]
    [InlineData(44100)]
    [InlineData(24000)]
    public async Task Generated_wav_pieces_play_back_to_back(int rate)
    {
        if (!OptedIn()) return;
        using var speaker = new Speaker();
        var clock = Stopwatch.StartNew();
        await speaker.SpeakAsync("One two three four five. Six seven eight nine ten. Eleven twelve thirteen.", new ToneVoice(rate), 1.0,
            ex => output.WriteLine($"failed: {ex}")).WaitAsync(TimeSpan.FromSeconds(10));
        output.WriteLine($"{rate} Hz: three one-second pieces took {clock.Elapsed.TotalSeconds:0.00} s");
        Assert.InRange(clock.Elapsed.TotalSeconds, 2.9, 4.0); // one stream: no gap between pieces (with MediaPlayer per piece it was 4.5 s)
    }

    private sealed class Traced(ITextToSpeech inner, Stopwatch clock, ITestOutputHelper output) : ITextToSpeech
    {
        public string? Company => inner.Company;
        public string Name => inner.Name;
        public int MaxChars => inner.MaxChars;
        public async Task<byte[]> SynthesizeAsync(string text, double speed, CancellationToken ct)
        {
            output.WriteLine($"{clock.Elapsed.TotalSeconds:0.00} make start: {text}");
            try
            {
                var wav = await inner.SynthesizeAsync(text, speed, ct);
                output.WriteLine($"{clock.Elapsed.TotalSeconds:0.00} make done: {wav.Length} bytes");
                return wav;
            }
            catch (Exception ex) { output.WriteLine($"{clock.Elapsed.TotalSeconds:0.00} make failed: {ex.GetType().Name} {ex.Message}"); throw; }
        }
    }

    [Fact]
    public async Task Supertonic_reply_timeline()
    {
        if (!OptedIn() || !SupertonicVoice.IsInstalled()) return;
        using var supertonic = new SupertonicVoice(() => "en");
        await supertonic.WarmUpAsync();
        var clock = Stopwatch.StartNew();
        using var speaker = new Speaker();
        await speaker.SpeakAsync("Here is the first sentence of a longer reply. And here is a second sentence, which keeps going for quite a while so there is time to stop it.",
            new Traced(supertonic, clock, output), 1.0, ex => output.WriteLine($"failed: {ex}")).WaitAsync(TimeSpan.FromSeconds(20));
        output.WriteLine($"{clock.Elapsed.TotalSeconds:0.00} done");
    }

    private bool OptedIn()
    {
        if (Environment.GetEnvironmentVariable("SKYFALL_TTS_TEST") == "1") return true;
        output.WriteLine("Skipped: set SKYFALL_TTS_TEST=1 to run (downloads Supertonic the first time).");
        return false;
    }

    /// <summary>Transcribes the speech with an installed on-device model, if any, and checks the words.</summary>
    private async Task HearBackAsync(AudioClip clip, string said)
    {
        using var listener = LocalSpeech.TryLoad("parakeet:v3");
        if (listener is null)
        {
            output.WriteLine("No on-device speech model installed: not heard back.");
            return;
        }
        var heard = await listener.TranscribeAsync(clip, "en", CancellationToken.None);
        output.WriteLine($"Heard back ({listener.Current.Name}): {heard}");
        var words = Normalize(said).Split(' ');
        var got = Normalize(heard);
        var hits = words.Count(w => got.Contains(w, StringComparison.Ordinal));
        Assert.True(hits >= words.Length - 2, $"Too many words missed: {hits}/{words.Length}. Heard: {heard}");
    }

    private static string Normalize(string s) =>
        new string(s.ToLowerInvariant().Where(c => char.IsLetterOrDigit(c) || c == ' ').ToArray());

    /// <summary>A 16-bit mono WAV (any rate) as a 16 kHz clip.</summary>
    private static AudioClip ToClip(byte[] wav)
    {
        var channels = BitConverter.ToInt16(wav, 22);
        var rate = BitConverter.ToInt32(wav, 24);
        var bits = BitConverter.ToInt16(wav, 34);
        Assert.Equal(16, bits);
        var data = 12;
        while (data + 8 <= wav.Length && !(wav[data] == 'd' && wav[data + 1] == 'a' && wav[data + 2] == 't' && wav[data + 3] == 'a'))
            data += 8 + BitConverter.ToInt32(wav, data + 4);
        var length = Math.Min(BitConverter.ToInt32(wav, data + 4), wav.Length - data - 8);
        var frames = length / 2 / channels;
        var src = new float[frames];
        for (var i = 0; i < frames; i++) src[i] = BitConverter.ToInt16(wav, data + 8 + i * 2 * channels) / 32768f;
        var outFrames = (int)((long)frames * 16000 / rate);
        var pcm = new byte[outFrames * 2];
        for (var i = 0; i < outFrames; i++)
        {
            var pos = (double)i * rate / 16000;
            var j = (int)pos;
            var f = pos - j;
            var v = j + 1 < frames ? src[j] * (1 - f) + src[j + 1] * f : src[Math.Min(j, frames - 1)];
            var s = (short)Math.Clamp(Math.Round(v * 32767), short.MinValue, short.MaxValue);
            pcm[2 * i] = (byte)s;
            pcm[2 * i + 1] = (byte)(s >> 8);
        }
        return new AudioClip(pcm);
    }
}
