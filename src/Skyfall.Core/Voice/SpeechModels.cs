using System.Globalization;

namespace Skyfall.Core.Voice;

/// <summary>
/// Which on-device runtime runs a model: whisper.cpp for Whisper, sherpa-onnx for NVIDIA's NeMo models and for
/// Supertonic, the on-device voice for spoken replies (text to speech, so never in <see cref="SpeechModels.All"/>).
/// </summary>
public enum SpeechModelKind { Whisper, Parakeet, Canary, Supertonic }

/// <summary>One file of a speech model: where it comes from (a pinned revision) and its SHA-256 fingerprint.</summary>
public sealed record SpeechModelFile(string Name, long Bytes, string Url, string Sha256);

/// <summary>An on-device speech-to-text model that can be downloaded into %LOCALAPPDATA%\Skyfall\models.</summary>
public sealed record SpeechModel(
    string Id, string Name, string Blurb, SpeechModelKind Kind, IReadOnlyList<SpeechModelFile> Files,
    string Languages, bool Legacy = false)
{
    public long Bytes => Files.Sum(f => f.Bytes);

    public string Size => Bytes >= 1_000_000_000 ? $"{Bytes / 1_000_000_000.0:0.0} GB" : $"{Bytes / 1_000_000} MB";

    /// <summary>
    /// Where a file lives under the models folder. Whisper models are one file in the folder itself
    /// (as older versions stored them); other models get a folder of their own.
    /// </summary>
    public string RelativePath(SpeechModelFile file) =>
        Kind == SpeechModelKind.Whisper ? file.Name : Path.Combine(Id.Replace(':', '-'), file.Name);
}

/// <summary>The on-device speech models Skyfall offers, best first.</summary>
public static class SpeechModels
{
    // All pinned to one revision of the official whisper.cpp model repository and checked by SHA-256.
    private const string WhisperRepo = "https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/";

    private static SpeechModel Whisper(string id, string name, string blurb, long bytes, string sha256, bool legacy = false) =>
        new(id, name, blurb, SpeechModelKind.Whisper,
            [new SpeechModelFile($"ggml-{id}.bin", bytes, WhisperRepo + $"ggml-{id}.bin", sha256)],
            "99 languages", legacy);

    public static readonly SpeechModel WhisperLargeV3Turbo = Whisper(
        "large-v3-turbo", "Whisper Large v3 Turbo",
        "Nearly as accurate as Large v3 and several times faster. Best with a graphics card. 99 languages.",
        1_624_555_275, "1fc70f774d38eb169993ac391eea357ef47c88757ef72ee5943879b7e8e2bc69");

    public static readonly SpeechModel WhisperLargeV3 = Whisper(
        "large-v3", "Whisper Large v3",
        "The most accurate. Slower, and best with a graphics card. 99 languages.",
        3_095_033_483, "64d182b440b98d5203c4f9bd541544d84c605196c4f7b845dfa11fb23594d1e2");

    public static readonly SpeechModel WhisperBase = Whisper(
        "base", "Whisper Base",
        "Small and fast, but often mishears. Kept only if you already downloaded it.",
        147_951_465, "60ed5bc3dd14eea856493d334349b405782ddcaf0028d4b5df4088345fba2efe", legacy: true);

    // NVIDIA's NeMo models as exported by sherpa-onnx (int8), from its maintainer's Hugging Face mirrors of the
    // official asr-models release, each pinned to one revision and checked by SHA-256. Both models are CC-BY-4.0.
    private const string HuggingFace = "https://huggingface.co/csukuangfj/";
    private const string ParakeetRepo = HuggingFace + "sherpa-onnx-nemo-parakeet-tdt-0.6b-v3-int8/resolve/47ae16ffe8296c615b38407145d645adf5f9e8c0/";
    private const string CanaryRepo = HuggingFace + "sherpa-onnx-nemo-canary-180m-flash-en-es-de-fr-int8/resolve/9077164e0d3dd1d5353743e89ceaa1d3a770838c/";

    public static readonly SpeechModel Parakeet = new(
        "parakeet:v3", "NVIDIA Parakeet v3",
        "Fast and accurate, with punctuation, and a smaller download. Runs on the processor. 25 European languages.",
        SpeechModelKind.Parakeet,
        [
            new("encoder.int8.onnx", 653_312_901, ParakeetRepo + "encoder.int8.onnx", "269c3819b33395c9a85b68afa6378d76cb52ccb2f38cb9e657285c23e0a1ebe8"),
            new("decoder.int8.onnx", 11_845_274, ParakeetRepo + "decoder.int8.onnx", "0222a86147299d4dee90edf95b6d13827edb42ad8b7c9cf0b2582f030937c0b5"),
            new("joiner.int8.onnx", 6_355_277, ParakeetRepo + "joiner.int8.onnx", "cbd02f3696e9944970111fb439d9c3fd365a80374565f13f2b9c7007d253fc98"),
            new("tokens.txt", 93_939, ParakeetRepo + "tokens.txt", "d58544679ea4bc6ac563d1f545eb7d474bd6cfa467f0a6e2c1dc1c7d37e3c35d"),
        ],
        "25 European languages");

    public static readonly SpeechModel Canary = new(
        "canary:180m-flash", "NVIDIA Canary 180M Flash",
        "The smallest download, quick on the processor. English, French, German and Spanish: set the language below.",
        SpeechModelKind.Canary,
        [
            new("encoder.int8.onnx", 132_678_643, CanaryRepo + "encoder.int8.onnx", "7a75b4e2a5857a6dcc0819503bbe3fad66943db4a3ccf21d3f27c633667d303f"),
            new("decoder.int8.onnx", 74_437_848, CanaryRepo + "decoder.int8.onnx", "e41a2ab9c0c2fe81a1e8ade5a45fb02a74bc4db7d1f91b89a54a25e2cf79cba2"),
            new("tokens.txt", 53_555, CanaryRepo + "tokens.txt", "2dae6fc7815f9640645e0c765522b278ee0cef49b482d91f6913e334628d3e77"),
        ],
        "English, French, German and Spanish");

    /// <summary>Best first: when the chosen model isn't downloaded, the first downloaded one is used.</summary>
    public static IReadOnlyList<SpeechModel> All { get; } = [Parakeet, WhisperLargeV3Turbo, Canary, WhisperLargeV3, WhisperBase];

    public static SpeechModel? Find(string? id) => All.FirstOrDefault(m => m.Id == id);

    /// <summary>The 25 languages Parakeet v3 understands (ISO 639-1).</summary>
    public static readonly IReadOnlySet<string> ParakeetLanguages = new HashSet<string>(StringComparer.Ordinal)
    {
        "bg", "hr", "cs", "da", "nl", "en", "et", "fi", "fr", "de", "el", "hu", "it",
        "lv", "lt", "mt", "pl", "pt", "ro", "sk", "sl", "es", "sv", "ru", "uk",
    };

    /// <summary>The languages Canary 180M Flash transcribes.</summary>
    public static readonly IReadOnlySet<string> CanaryLanguages = new HashSet<string>(StringComparer.Ordinal) { "en", "fr", "de", "es" };

    /// <summary>
    /// The model to recommend and download by default: Parakeet when the user's language is one of its 25
    /// (the speech-language setting when it names one, otherwise the Windows display language), else Whisper Turbo.
    /// </summary>
    public static SpeechModel DefaultFor(string? speechLanguage, CultureInfo ui) =>
        ParakeetLanguages.Contains(Code(speechLanguage) ?? Code(ui.Name) ?? "") ? Parakeet : WhisperLargeV3Turbo;

    /// <summary><see cref="DefaultFor"/> with the current Windows display language.</summary>
    public static SpeechModel Recommended(string? speechLanguage) => DefaultFor(speechLanguage, CultureInfo.CurrentUICulture);

    /// <summary>
    /// The language Canary should transcribe: the speech-language setting when it is one of Canary's four,
    /// else the Windows display language when that is, else English.
    /// </summary>
    public static string CanaryLanguage(string? speechLanguage, CultureInfo ui) =>
        Code(speechLanguage) is { } s && CanaryLanguages.Contains(s) ? s
        : Code(ui.Name) is { } w && CanaryLanguages.Contains(w) ? w
        : "en";

    /// <summary>"fr-CA", "FR", " fr_ca " → "fr"; "auto", empty or junk → null.</summary>
    public static string? Code(string? language)
    {
        if (string.IsNullOrWhiteSpace(language)) return null;
        var code = language.Trim().Split('-', '_')[0].ToLowerInvariant();
        return code.Length is 2 or 3 && code != "auto" && code.All(char.IsAsciiLetterLower) ? code : null;
    }
}

/// <summary>On-device voices for spoken replies (text to speech), downloaded like the speech models.</summary>
public static class VoiceModels
{
    // Supertone's Supertonic 3 as exported by sherpa-onnx (int8), from its maintainer's Hugging Face mirror,
    // pinned to one revision and checked by SHA-256. Code MIT; model weights OpenRAIL-M.
    private const string SupertonicRepo = "https://huggingface.co/csukuangfj2/sherpa-onnx-supertonic-3-tts-int8-2026-05-11/resolve/cca5a0e6c96e1d2c720986bf7e75fcc81dee3ae4/";

    private static SpeechModelFile File(string name, long bytes, string sha256) => new(name, bytes, SupertonicRepo + name, sha256);

    public static readonly SpeechModel Supertonic = new(
        "supertonic:3", "Supertonic 3",
        "A natural on-device voice: 10 voices, 31 languages, quick on the processor. Free and private: the text never leaves this PC.",
        SpeechModelKind.Supertonic,
        [
            File("duration_predictor.int8.onnx", 3_700_147, "c3eb91414d5ff8a7a239b7fe9e34e7e2bf8a8140d8375ffb14718b1c639325db"),
            File("text_encoder.int8.onnx", 36_416_150, "c7befd5ea8c3119769e8a6c1486c4edc6a3bc8365c67621c881bbb774b9902ff"),
            File("vector_estimator.int8.onnx", 78_400_833, "20cd86fa5c6effedfda0e7cffe5b0569ca401c440a0c3a1d72bf39286c0db3fd"),
            File("vocoder.int8.onnx", 25_991_073, "e923d60f53f95eb1ce235f1dc33ec56d9c057823c96fa6f8acf98f32b0da6152"),
            File("tts.json", 8_253, "42078d3aef1cd43ab43021f3c54f47d2d75ceb4e75f627f118890128b06a0d09"),
            File("unicode_indexer.bin", 262_144, "8402ca48e5189a8950138580b0fff64db6f072f24ac07cd54ba8b2fbb9883b30"),
            File("voice.bin", 517_168, "67d5209b0ee8ce6c74105ffbe12fe6a7628aea3b4ba2fcb308a4a67938a93ce8"),
        ],
        "31 languages");

    /// <summary>Supertonic's voices in voice.bin order (sherpa-onnx merges the voice files sorted by name).</summary>
    public static readonly IReadOnlyList<string> SupertonicVoices = ["F1", "F2", "F3", "F4", "F5", "M1", "M2", "M3", "M4", "M5"];

    /// <summary>The languages Supertonic 3 speaks (ISO 639-1).</summary>
    public static readonly IReadOnlySet<string> SupertonicLanguages = new HashSet<string>(StringComparer.Ordinal)
    {
        "en", "ko", "ja", "ar", "bg", "cs", "da", "de", "el", "es", "et", "fi", "fr", "hi", "hr", "hu",
        "id", "it", "lt", "lv", "nl", "pl", "pt", "ro", "ru", "sk", "sl", "sv", "tr", "uk", "vi",
    };

    /// <summary>
    /// The language Supertonic should speak: the speech-language setting when it's one of its 31, else the
    /// Windows display language when that is, else English.
    /// </summary>
    public static string SupertonicLanguage(string? speechLanguage, System.Globalization.CultureInfo ui) =>
        SpeechModels.Code(speechLanguage) is { } s && SupertonicLanguages.Contains(s) ? s
        : SpeechModels.Code(ui.Name) is { } w && SupertonicLanguages.Contains(w) ? w
        : "en";

    /// <summary>"F3" → "Female 3", "M1" → "Male 1".</summary>
    public static string SupertonicLabel(string voice) =>
        voice.Length == 2 && char.IsDigit(voice[1]) ? (voice[0] == 'F' ? "Female " : "Male ") + voice[1] : voice;
}
