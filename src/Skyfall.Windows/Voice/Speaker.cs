using System.Runtime.InteropServices.WindowsRuntime;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Skyfall.Core.Voice;

namespace Skyfall.Windows.Voice;

/// <summary>
/// Plays spoken replies with any <see cref="ITextToSpeech"/> voice. One reply at a time: a new reply or
/// <see cref="Stop"/> cancels the current one everywhere (a cloud request, a piece being made, playback),
/// so talking over Skyfall, Esc and Stop silence it at once. A reply plays as one stream (<see cref="ReplyOutput"/>).
/// </summary>
public sealed class Speaker : IDisposable
{
    private readonly object _lock = new();
    private CancellationTokenSource? _current;
    private long _quietSince;

    /// <summary>
    /// True while a reply is being made or played, and for a short moment after, while its sound may still
    /// be in the room. Live mode doesn't listen then, so Skyfall never hears its own voice as you talking.
    /// </summary>
    public bool IsSpeaking
    {
        get
        {
            lock (_lock) return _current is not null || Environment.TickCount64 - _quietSince < EchoTailMs;
        }
    }

    /// <summary>How long after a reply ends its sound can still reach the microphone.</summary>
    public const int EchoTailMs = 700;

    /// <summary>The installed Windows voices, by display name.</summary>
    public static IReadOnlyList<string> Voices() => WindowsVoice.Installed();

    /// <summary>Speaks <paramref name="text"/>. Returns when it has been spoken or stopped; never throws.</summary>
    public async Task SpeakAsync(string text, ITextToSpeech voice, double speed, Action<Exception>? failed = null)
    {
        CancellationTokenSource cts;
        lock (_lock)
        {
            _current?.Cancel();
            _current?.Dispose();
            _current = cts = new CancellationTokenSource();
        }
        try
        {
            var pieces = SpokenReply.Pieces(text, voice.MaxChars);
            using var output = new ReplyOutput();
            await SpokenReply.PlayAsync(pieces, (piece, ct) => voice.SynthesizeAsync(piece, speed, ct), output.PlayAsync, cts.Token).ConfigureAwait(false);
            await output.FinishAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // stopped
        }
        catch (Exception ex)
        {
            failed?.Invoke(ex);
        }
        finally
        {
            lock (_lock)
            {
                if (_current == cts)
                {
                    _current = null;
                    _quietSince = Environment.TickCount64;
                }
            }
            cts.Dispose();
        }
    }

    /// <summary>Stops the reply being spoken, including any piece still being made.</summary>
    public void Stop()
    {
        lock (_lock)
        {
            _current?.Cancel();
        }
    }

    public void Dispose() => Stop();
}

/// <summary>
/// One reply's sound: a single output stream that the pieces are queued into, so they follow each other
/// without a gap and the first sound starts quickly. Each piece is converted to 48 kHz mono, so a reply can
/// switch voices midway (a cloud voice falling back to Windows') without reopening the device.
/// </summary>
internal sealed class ReplyOutput : IDisposable
{
    private static readonly WaveFormat Format = WaveFormat.CreateIeeeFloatWaveFormat(48000, 1);
    private readonly BufferedWaveProvider _buffer = new(Format) { BufferDuration = TimeSpan.FromMinutes(10), ReadFully = true, DiscardOnBufferOverflow = true };
    private WasapiOut? _out;

    /// <summary>
    /// Queues one WAV and returns when little of it is left to play, so the next piece is queued in time to
    /// follow straight on. Cancelling silences it at once.
    /// </summary>
    public async Task PlayAsync(byte[] wav, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var samples = Decode(wav);
        var bytes = new byte[samples.Length * 4];
        Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
        ct.ThrowIfCancellationRequested(); // last check right before any sound
        _buffer.AddSamples(bytes, 0, bytes.Length);
        if (_out is null)
        {
            _out = new WasapiOut(AudioClientShareMode.Shared, useEventSync: true, latency: 60);
            _out.Init(_buffer);
            _out.Play();
        }
        using var stop = ct.Register(Silence);
        await WaitUntilBelowAsync(TimeSpan.FromMilliseconds(150), ct).ConfigureAwait(false);
    }

    /// <summary>Waits for the last piece to finish playing.</summary>
    public async Task FinishAsync(CancellationToken ct)
    {
        using var stop = ct.Register(Silence);
        await WaitUntilBelowAsync(TimeSpan.Zero, ct).ConfigureAwait(false);
        await Task.Delay(100, ct).ConfigureAwait(false); // what's still in the device's own buffer
    }

    private async Task WaitUntilBelowAsync(TimeSpan left, CancellationToken ct)
    {
        while (_buffer.BufferedDuration > left)
            await Task.Delay(20, ct).ConfigureAwait(false);
    }

    private void Silence()
    {
        _buffer.ClearBuffer();
        try { _out?.Stop(); } catch { /* already stopped */ }
    }

    /// <summary>Any PCM or float WAV, as 48 kHz mono float samples.</summary>
    private static float[] Decode(byte[] wav)
    {
        using var reader = new WaveFileReader(new MemoryStream(wav));
        ISampleProvider samples = reader.ToSampleProvider();
        if (samples.WaveFormat.Channels == 2) samples = samples.ToMono();
        if (samples.WaveFormat.SampleRate != Format.SampleRate) samples = new WdlResamplingSampleProvider(samples, Format.SampleRate);
        var list = new List<float>((int)(reader.TotalTime.TotalSeconds * Format.SampleRate) + 1024);
        var chunk = new float[Format.SampleRate];
        int read;
        while ((read = samples.Read(chunk, 0, chunk.Length)) > 0)
            for (var i = 0; i < read; i++) list.Add(chunk[i]);
        return [.. list];
    }

    public void Dispose()
    {
        Silence();
        _out?.Dispose();
    }
}

/// <summary>Windows' built-in voices: offline and free.</summary>
public sealed class WindowsVoice(string? displayName) : ITextToSpeech
{
    public string? Company => null;
    public string Name => displayName ?? "Windows default";
    public int MaxChars => 2000;

    public static IReadOnlyList<string> Installed() =>
        global::Windows.Media.SpeechSynthesis.SpeechSynthesizer.AllVoices.Select(v => v.DisplayName).ToList();

    public async Task<byte[]> SynthesizeAsync(string text, double speed, CancellationToken ct)
    {
        using var synth = new global::Windows.Media.SpeechSynthesis.SpeechSynthesizer();
        if (displayName is not null && global::Windows.Media.SpeechSynthesis.SpeechSynthesizer.AllVoices.FirstOrDefault(v => v.DisplayName == displayName) is { } v)
            synth.Voice = v;
        synth.Options.SpeakingRate = Math.Clamp(speed, 0.5, 3.0);
        using var stream = await synth.SynthesizeTextToStreamAsync(text).AsTask(ct).ConfigureAwait(false);
        var bytes = new byte[stream.Size];
        using var reader = new global::Windows.Storage.Streams.DataReader(stream.GetInputStreamAt(0));
        await reader.LoadAsync((uint)stream.Size).AsTask(ct).ConfigureAwait(false);
        reader.ReadBytes(bytes);
        return bytes;
    }
}
