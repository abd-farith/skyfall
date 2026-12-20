namespace Skyfall.Core.Voice;

/// <summary>Which on-device runtime runs a speech model.</summary>
public enum SpeechModelKind { Whisper }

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
        "Recommended. Nearly as accurate as Large v3 and several times faster. 99 languages.",
        1_624_555_275, "1fc70f774d38eb169993ac391eea357ef47c88757ef72ee5943879b7e8e2bc69");

    public static readonly SpeechModel WhisperLargeV3 = Whisper(
        "large-v3", "Whisper Large v3",
        "The most accurate. Slower, and best with a graphics card. 99 languages.",
        3_095_033_483, "64d182b440b98d5203c4f9bd541544d84c605196c4f7b845dfa11fb23594d1e2");

    public static readonly SpeechModel WhisperBase = Whisper(
        "base", "Whisper Base",
        "Small and fast, but often mishears. Kept only if you already downloaded it.",
        147_951_465, "60ed5bc3dd14eea856493d334349b405782ddcaf0028d4b5df4088345fba2efe", legacy: true);

    /// <summary>Best first: when the chosen model isn't downloaded, the first downloaded one is used.</summary>
    public static IReadOnlyList<SpeechModel> All { get; } = [WhisperLargeV3Turbo, WhisperLargeV3, WhisperBase];

    public static SpeechModel Default => WhisperLargeV3Turbo;

    public static SpeechModel? Find(string? id) => All.FirstOrDefault(m => m.Id == id);
}
