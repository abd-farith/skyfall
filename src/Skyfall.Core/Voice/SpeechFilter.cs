using System.Text.RegularExpressions;

namespace Skyfall.Core.Voice;

/// <summary>
/// Speech models, given noise or near-silence, tend to invent the same few things: Whisper writes stock
/// phrases ("Thank you.", "Thanks for watching!", a lone "you"), Canary a few stray letters ("T T S F").
/// These are dropped so they never become a request. A real request that is only one of these isn't a
/// useful instruction anyway.
/// </summary>
public static partial class SpeechFilter
{
    private static readonly HashSet<string> Invented = new(StringComparer.Ordinal)
    {
        "thank you", "thank you very much", "thanks", "thanks for watching", "thank you for watching",
        "thanks for watching and see you next time", "please subscribe", "subscribe", "like and subscribe",
        "you", "bye", "bye bye", "goodbye", "see you", "see you next time", "okay", "ok", "so", "oh", "uh", "um",
        "hmm", "mm", "huh", "ah", "the", "i", "a", "yeah", "yes", "no", "music", "applause", "laughter",
        "silence", "blank audio", "inaudible", "foreign", "subtitles by the amaraorg community",
        "transcribed by", "satsang with mooji",
        // The same stock phrases in other languages (auto-detect guesses a language from noise).
        "gracias", "muchas gracias", "gracias por ver", "merci", "merci beaucoup", "merci davoir regardé", "danke",
        "danke schön", "vielen dank", "grazie", "grazie mille", "obrigado", "obrigada", "dank je", "bedankt",
        "спасибо", "продолжение следует", "дякую", "شكرا", "धन्यवाद", "ありがとう", "ありがとうございました",
        "ご視聴ありがとうございました", "谢谢", "谢谢观看", "감사합니다", "teşekkürler", "terima kasih", "cảm ơn",
        "sous titres réalisés par la communauté damaraorg", "untertitel im auftrag des zdf",
    };

    /// <summary>True when the transcript is almost certainly noise turned into words, not something said to Skyfall.</summary>
    public static bool IsLikelyNoise(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return true;
        var t = Simplify(text);
        if (t.Length < 2) return true;
        if (Invented.Contains(t)) return true;
        // Bracketed sound tags like "[Music]" or "(keyboard clicking)".
        if (TagOnly().IsMatch(text.Trim())) return true;
        // One word repeated ("you you you", "the the the").
        var words = t.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length >= 3 && words.Distinct().Count() == 1) return true;
        // Only stray single letters ("T T S F").
        return words.Length >= 2 && words.All(w => w.Length == 1 && char.IsLetter(w[0]));
    }

    private static string Simplify(string text) =>
        Regex.Replace(new string(text.ToLowerInvariant().Where(c => char.IsLetterOrDigit(c) || char.IsWhiteSpace(c)).ToArray()), @"\s+", " ").Trim();

    [GeneratedRegex(@"^[\[\(\*♪].*[\]\)\*♪]$")]
    private static partial Regex TagOnly();
}
