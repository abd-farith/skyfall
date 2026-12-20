using System.Text;
using System.Text.RegularExpressions;

namespace Skyfall.Core.Voice;

/// <summary>
/// Speaking a reply: the text is cut into pieces a voice accepts (the first one short, so speech starts
/// quickly), each piece is made while the one before it plays, and stopping cancels everything at once.
/// </summary>
public static partial class SpokenReply
{
    /// <summary>The speech-rate setting (-10..10, 0 normal) as a speed factor.</summary>
    public static double Speed(int rate) => Math.Clamp(1.0 + rate / 10.0, 0.5, 3.0);

    private static readonly HashSet<string> Abbreviations = new(StringComparer.OrdinalIgnoreCase)
    {
        "e.g.", "i.e.", "etc.", "vs.", "mr.", "mrs.", "ms.", "dr.", "st.", "no.", "approx.", "fig.", "p.m.", "a.m.",
    };

    /// <summary>
    /// The text without markdown, cut into pieces of at most <paramref name="maxChars"/>: the first sentence on
    /// its own, then sentences joined up to the limit. Long sentences are cut after commas, then between words;
    /// a word is only ever cut if it is longer than the limit on its own.
    /// </summary>
    public static IReadOnlyList<string> Pieces(string text, int maxChars)
    {
        maxChars = Math.Max(20, maxChars);
        var sentences = Sentences(Plain(text)).SelectMany(s => Fit(s, maxChars)).ToList();
        var pieces = new List<string>();
        var current = new StringBuilder();
        foreach (var s in sentences)
        {
            if (pieces.Count == 0 && current.Length == 0)
            {
                pieces.Add(s); // the first sentence alone: the voice starts sooner
                continue;
            }
            if (current.Length > 0 && current.Length + 1 + s.Length > maxChars)
            {
                pieces.Add(current.ToString());
                current.Clear();
            }
            if (current.Length > 0) current.Append(' ');
            current.Append(s);
        }
        if (current.Length > 0) pieces.Add(current.ToString());
        return pieces;
    }

    /// <summary>Markdown symbols, links and code marks removed; whitespace tidied, line breaks kept as sentence ends.</summary>
    public static string Plain(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var t = LinkRegex().Replace(text, "$1");
        t = UrlRegex().Replace(t, "");
        t = t.Replace("**", "").Replace("__", "").Replace("`", "");
        var lines = t.Split('\n')
            .Select(l => ListMarkRegex().Replace(l.Trim(), ""))
            .Select(l => l.TrimStart('#', '>', ' ').Trim())
            .Where(l => l.Length > 0)
            .Select(l => l[^1] is '.' or '!' or '?' or ':' or ';' or ',' or '…' ? l : l + ".");
        return SpacesRegex().Replace(string.Join("\n", lines), " ").Trim();
    }

    private static IEnumerable<string> Sentences(string text)
    {
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var sb = new StringBuilder();
            for (var i = 0; i < words.Length; i++)
            {
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(words[i]);
                if (EndsSentence(words[i]) && i < words.Length - 1)
                {
                    yield return sb.ToString();
                    sb.Clear();
                }
            }
            if (sb.Length > 0) yield return sb.ToString();
        }
    }

    private static bool EndsSentence(string word)
    {
        var w = word.TrimEnd('"', '\'', ')', '\u201D', '\u2019');
        if (w.Length == 0 || w[^1] is not ('.' or '!' or '?' or '…' or '。' or '！' or '？')) return false;
        if (Abbreviations.Contains(w)) return false;
        return !(w.Length == 2 && char.IsLetter(w[0]) && w[1] == '.'); // an initial, as in "J. Smith"
    }

    /// <summary>One sentence cut to the limit: after commas and similar marks first, then between words.</summary>
    private static IEnumerable<string> Fit(string sentence, int maxChars)
    {
        if (sentence.Length <= maxChars)
        {
            yield return sentence;
            yield break;
        }
        var words = sentence.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var sb = new StringBuilder();
        var lastBreak = -1; // length of sb just after the last word ending in , ; : —
        foreach (var raw in words)
        {
            var word = raw;
            while (word.Length > maxChars) // a single overlong "word" (a long path or number): cut it
            {
                if (sb.Length > 0) { yield return sb.ToString(); sb.Clear(); lastBreak = -1; }
                yield return word[..maxChars];
                word = word[maxChars..];
            }
            if (sb.Length > 0 && sb.Length + 1 + word.Length > maxChars)
            {
                if (lastBreak > 0 && lastBreak < sb.Length)
                {
                    var head = sb.ToString(0, lastBreak);
                    var tail = sb.ToString(lastBreak, sb.Length - lastBreak).Trim();
                    yield return head;
                    sb.Clear();
                    if (tail.Length + 1 + word.Length > maxChars) yield return tail;
                    else sb.Append(tail);
                }
                else
                {
                    yield return sb.ToString();
                    sb.Clear();
                }
                lastBreak = -1;
            }
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(word);
            if (word[^1] is ',' or ';' or ':' or '—' or '–') lastBreak = sb.Length;
        }
        if (sb.Length > 0) yield return sb.ToString();
    }

    /// <summary>
    /// Speaks the pieces in order: piece n+1 is made while piece n plays. Cancelling stops at once, and a
    /// piece that finished being made after the cancel is never played.
    /// </summary>
    public static async Task PlayAsync(
        IReadOnlyList<string> pieces,
        Func<string, CancellationToken, Task<byte[]>> synthesize,
        Func<byte[], CancellationToken, Task> play,
        CancellationToken ct)
    {
        if (pieces.Count == 0) return;
        var next = Observe(synthesize(pieces[0], ct));
        for (var i = 0; i < pieces.Count; i++)
        {
            var audio = await next.ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (i + 1 < pieces.Count) next = Observe(synthesize(pieces[i + 1], ct));
            ct.ThrowIfCancellationRequested();
            await play(audio, ct).ConfigureAwait(false);
        }
    }

    /// <summary>A piece abandoned by a stop may still fail later; that failure is expected, not an error.</summary>
    private static Task<byte[]> Observe(Task<byte[]> task)
    {
        _ = task.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
        return task;
    }

    [GeneratedRegex(@"\[([^\]]+)\]\((?:https?://|mailto:)[^)]*\)")]
    private static partial Regex LinkRegex();

    [GeneratedRegex(@"https?://\S+")]
    private static partial Regex UrlRegex();

    [GeneratedRegex(@"^([-*+•]|\d+[.)])\s+")]
    private static partial Regex ListMarkRegex();

    [GeneratedRegex(@"[ \t\r\f\v]+")]
    private static partial Regex SpacesRegex();
}
