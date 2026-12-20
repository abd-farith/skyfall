using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using SherpaOnnx;
using Skyfall.Core.Voice;

namespace Skyfall.Windows.Voice;

/// <summary>
/// Supertonic 3, the on-device voice for spoken replies, run by sherpa-onnx on the processor. The text never
/// leaves the PC. The model loads on first use (about a second) and stays loaded; one piece is made at a time.
/// </summary>
public sealed class SupertonicVoice : ITextToSpeech, IDisposable
{
    private readonly object _gate = new();
    private readonly Func<string?> _speechLanguage;
    private OfflineTts? _tts;
    private volatile bool _disposed;

    /// <param name="speechLanguage">The speech-language setting, read each time so a change applies at once.</param>
    public SupertonicVoice(Func<string?> speechLanguage) => _speechLanguage = speechLanguage;

    /// <summary>The voice to speak with: F1–F5 or M1–M5.</summary>
    public string Voice { get; set; } = "F1";

    public string? Company => null;
    public string Name => $"Supertonic ({VoiceModels.SupertonicLabel(Voice)}, on this PC)";
    public int MaxChars => 300;

    public static bool IsInstalled() => LocalSpeech.IsInstalled(VoiceModels.Supertonic);

    /// <summary>Loads the model ahead of the first reply. Best effort.</summary>
    public Task WarmUpAsync() => Task.Run(() =>
    {
        try { lock (_gate) Load(); }
        catch { /* a real reply reports problems */ }
    });

    public Task<byte[]> SynthesizeAsync(string text, double speed, CancellationToken ct) => Task.Run(() =>
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ct.ThrowIfCancellationRequested();
            var tts = Load();
            var sid = Math.Max(0, VoiceModels.SupertonicVoices.ToList().FindIndex(v => string.Equals(v, Voice, StringComparison.OrdinalIgnoreCase)));
            var config = new OfflineTtsGenerationConfig
            {
                Sid = sid,
                Speed = (float)Math.Clamp(speed, 0.5, 2.0),
                NumSteps = 5,
                Extra = new Hashtable { ["lang"] = VoiceModels.SupertonicLanguage(_speechLanguage(), CultureInfo.CurrentUICulture) },
            };
            var audio = tts.GenerateWithConfig(text, config, (_, _, _, _) => ct.IsCancellationRequested ? 0 : 1);
            try
            {
                ct.ThrowIfCancellationRequested();
                if (audio.NumSamples == 0)
                    throw new InvalidOperationException("Supertonic couldn't speak that. Windows' voice is used instead.");
                return Wav.FromFloat(audio.Samples, audio.SampleRate);
            }
            finally
            {
                audio.Dispose(); // frees the native samples
            }
        }
    }, ct);

    private OfflineTts Load()
    {
        if (_tts is not null) return _tts;
        var m = VoiceModels.Supertonic;
        if (!LocalSpeech.IsInstalled(m))
            throw new InvalidOperationException("Supertonic isn't fully downloaded. Download it again in Settings › Voice.");
        string P(string name) => LocalSherpa.AnsiPath(LocalSpeech.PathFor(m, m.Files.First(f => f.Name == name)));
        var config = new OfflineTtsConfig();
        config.Model.NumThreads = Math.Clamp(Environment.ProcessorCount / 4, 1, 4);
        config.Model.Provider = "cpu";
        config.Model.Debug = 0;
        config.MaxNumSentences = 1;
        config.Model.Supertonic.DurationPredictor = P("duration_predictor.int8.onnx");
        config.Model.Supertonic.TextEncoder = P("text_encoder.int8.onnx");
        config.Model.Supertonic.VectorEstimator = P("vector_estimator.int8.onnx");
        config.Model.Supertonic.Vocoder = P("vocoder.int8.onnx");
        config.Model.Supertonic.TtsJson = P("tts.json");
        config.Model.Supertonic.UnicodeIndexer = P("unicode_indexer.bin");
        config.Model.Supertonic.VoiceStyle = P("voice.bin");
        var tts = new OfflineTts(config);
        if (HandleOf(tts) == IntPtr.Zero)
        {
            GC.SuppressFinalize(tts);
            throw new InvalidOperationException("Supertonic couldn't load. Remove it in Settings › Voice and download it again.");
        }
        return _tts = tts;
    }

    private static readonly FieldInfo? HandleField = typeof(OfflineTts).GetField("_handle", BindingFlags.Instance | BindingFlags.NonPublic);

    /// <summary>The native engine, which is null when the files couldn't be loaded (the wrapper doesn't check).</summary>
    private static IntPtr HandleOf(OfflineTts t) => HandleField?.GetValue(t) is HandleRef h ? h.Handle : new IntPtr(1);

    /// <summary>Frees the model once a piece still being made is done, without blocking the caller.</summary>
    public void Dispose()
    {
        _disposed = true;
        _ = Task.Run(() =>
        {
            lock (_gate)
            {
                _tts?.Dispose();
                _tts = null;
            }
        });
    }
}
