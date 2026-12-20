using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using SherpaOnnx;
using Skyfall.Core.Voice;

namespace Skyfall.Windows.Voice;

/// <summary>
/// On-device speech recognition with NVIDIA's NeMo models (Parakeet TDT v3, Canary 180M Flash), run by
/// sherpa-onnx on ONNX Runtime. The voice never leaves the PC. Runs on the processor: sherpa-onnx's
/// Windows package has no GPU build that doesn't need the full CUDA stack.
/// </summary>
public sealed partial class LocalSherpa : ILocalSpeech
{
    /// <summary>Canary is made for audio under 40 s; longer clips are cut at pauses into pieces this long at most.</summary>
    private const double CanaryMaxSeconds = 30;

    private readonly SpeechModel _model;
    private readonly object _gate = new();
    private OfflineRecognizer? _recognizer;
    private OfflineRecognizerConfig _config;
    private string? _canaryLanguage;
    private volatile bool _disposed;
    private Task? _warm;

    internal LocalSherpa(SpeechModel model) => _model = model;

    public SpeechModel Current => _model;

    public string? Accelerator { get; private set; }

    public string? Company => null;

    public string Name => $"On this PC ({_model.Name}{(Accelerator is { } a ? $", {a}" : "")})";

    /// <summary>Loads the model and runs one second of silence through it, so the first request doesn't wait for loading.</summary>
    public Task WarmUpAsync() => _warm ??= Task.Run(async () =>
    {
        try { await TranscribeAsync(new AudioClip(new byte[16000 * 2]), "auto", CancellationToken.None).ConfigureAwait(false); }
        catch { /* warming is best effort; a real request will report problems */ }
    });

    public Task<string> TranscribeAsync(AudioClip clip, string language, CancellationToken ct) =>
        Task.Run(() => Transcribe(clip, language, ct), ct);

    private string Transcribe(AudioClip clip, string language, CancellationToken ct)
    {
        // One decode at a time: a preview and the final transcript can overlap, and Dispose must wait for both.
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ct.ThrowIfCancellationRequested();
            var recognizer = Recognizer(language);
            var pieces = _model.Kind == SpeechModelKind.Canary ? clip.SplitAtPauses(CanaryMaxSeconds) : [clip];
            var text = new System.Text.StringBuilder();
            foreach (var piece in pieces)
            {
                ct.ThrowIfCancellationRequested();
                var samples = new float[piece.Pcm16.Length / 2];
                for (var i = 0; i < samples.Length; i++) samples[i] = BitConverter.ToInt16(piece.Pcm16, i * 2) / 32768f;
                using var stream = recognizer.CreateStream();
                stream.AcceptWaveform(piece.SampleRate, samples);
                recognizer.Decode(stream);
                var words = stream.Result.Text.Trim();
                if (words.Length == 0) continue;
                if (text.Length > 0) text.Append(' ');
                text.Append(words);
            }
            return text.ToString();
        }
    }

    /// <summary>The loaded recognizer, created on first use; Canary is switched to the request's language.</summary>
    private OfflineRecognizer Recognizer(string language)
    {
        if (_recognizer is null)
        {
            foreach (var f in _model.Files)
                if (!File.Exists(LocalSpeech.PathFor(_model, f)))
                    throw new InvalidOperationException($"{_model.Name} isn't fully downloaded. Download it again in Settings › Voice.");

            var config = new OfflineRecognizerConfig();
            config.ModelConfig.Tokens = FilePath("tokens.txt");
            config.ModelConfig.NumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 8);
            config.ModelConfig.Provider = "cpu";
            config.ModelConfig.Debug = 0;
            if (_model.Kind == SpeechModelKind.Canary)
            {
                _canaryLanguage = CanaryLanguage(language);
                config.ModelConfig.Canary.Encoder = FilePath("encoder.int8.onnx");
                config.ModelConfig.Canary.Decoder = FilePath("decoder.int8.onnx");
                config.ModelConfig.Canary.SrcLang = _canaryLanguage;
                config.ModelConfig.Canary.TgtLang = _canaryLanguage; // the same language: transcribe, don't translate
                config.ModelConfig.Canary.UsePnc = 1;
            }
            else
            {
                config.ModelConfig.Transducer.Encoder = FilePath("encoder.int8.onnx");
                config.ModelConfig.Transducer.Decoder = FilePath("decoder.int8.onnx");
                config.ModelConfig.Transducer.Joiner = FilePath("joiner.int8.onnx");
                config.ModelConfig.ModelType = "nemo_transducer";
            }
            var recognizer = new OfflineRecognizer(config);
            if (HandleOf(recognizer) == IntPtr.Zero)
            {
                GC.SuppressFinalize(recognizer);
                throw new InvalidOperationException($"{_model.Name} couldn't load. Remove it in Settings › Voice and download it again.");
            }
            _config = config;
            _recognizer = recognizer;
            Accelerator = "CPU";
        }
        else if (_model.Kind == SpeechModelKind.Canary && CanaryLanguage(language) is var lang && lang != _canaryLanguage)
        {
            _config.ModelConfig.Canary.SrcLang = lang;
            _config.ModelConfig.Canary.TgtLang = lang;
            _recognizer.SetConfig(_config);
            _canaryLanguage = lang;
        }
        return _recognizer;
    }

    private static string CanaryLanguage(string language) => SpeechModels.CanaryLanguage(language, CultureInfo.CurrentUICulture);

    private string FilePath(string name) => AnsiPath(LocalSpeech.PathFor(_model, _model.Files.First(f => f.Name == name)));

    /// <summary>
    /// The .NET wrapper passes paths as ANSI strings while sherpa-onnx reads them as UTF-8, so only plain ASCII
    /// paths survive. For a folder with other letters (an accented Windows user name), use its short 8.3 form,
    /// which is ASCII when Windows keeps one; without one, say so plainly instead of failing to load.
    /// </summary>
    internal static string AnsiPath(string path)
    {
        if (path.All(char.IsAscii)) return path;
        var buffer = new char[1024];
        var length = UseShortPaths ? GetShortPathName(path, buffer, buffer.Length) : 0;
        if (length > 0 && length < buffer.Length && new string(buffer, 0, (int)length) is var shortPath && shortPath.All(char.IsAscii))
            return shortPath;
        throw new InvalidOperationException("This speech model can't open files in a folder whose name has accented or non-Latin letters. Use a Whisper model instead.");
    }

    /// <summary>Tests turn this off to see what happens on a drive without short 8.3 names.</summary>
    internal static bool UseShortPaths { get; set; } = true;

    [LibraryImport("kernel32.dll", EntryPoint = "GetShortPathNameW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint GetShortPathName(string longPath, [Out] char[] shortPath, int bufferLength);

    private static readonly FieldInfo? HandleField = typeof(OfflineRecognizer).GetField("_handle", BindingFlags.Instance | BindingFlags.NonPublic);

    /// <summary>The native recognizer, which is null when the model files couldn't be loaded (the wrapper doesn't check).</summary>
    private static IntPtr HandleOf(OfflineRecognizer r) => HandleField?.GetValue(r) is HandleRef h ? h.Handle : new IntPtr(1);

    /// <summary>
    /// Frees the model once a decode or load that is still running has finished. Doesn't wait for that, so
    /// switching models from the UI never freezes it.
    /// </summary>
    public void Dispose()
    {
        _disposed = true;
        _ = Task.Run(() =>
        {
            lock (_gate)
            {
                _recognizer?.Dispose();
                _recognizer = null;
            }
        });
    }
}
