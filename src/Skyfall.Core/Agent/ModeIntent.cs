using System.Text.RegularExpressions;

namespace Skyfall.Core.Agent;

/// <summary>
/// Lets the wording of a request pick its mode, so nobody has to switch first: "how do I…", "where is…"
/// or "show me how…" is a Guide request (point and explain, touch nothing), and "what would you do…" or
/// "dry run…" is a Dry run. Only ever moves away from acting modes, never into one, and never into Drive.
/// </summary>
public static partial class ModeIntent
{
    /// <summary>The mode this request should run in, or null to keep the chosen one.</summary>
    public static AgentMode? For(string text, AgentMode chosen)
    {
        if (chosen is AgentMode.Guide or AgentMode.DryRun) return null;
        var t = text.Trim().ToLowerInvariant();
        if (DryRunWords().IsMatch(t)) return AgentMode.DryRun;
        if (GuideWords().IsMatch(t)) return AgentMode.Guide;
        return null;
    }

    [GeneratedRegex(@"^(please\s+)?(do\s+a\s+)?dry[\s-]?run\b|^(please\s+)?(just\s+)?(show|tell)\s+me\s+what\s+you\s+would\s+do\b|^what\s+would\s+you\s+do\b")]
    private static partial Regex DryRunWords();

    [GeneratedRegex(@"^(please\s+)?(how\s+(do|can|would|should)\s+i\b|where\s+(is|are|do|can|would)\b|show\s+me\s+(how|where)\b|teach\s+me\b|guide\s+me\b|walk\s+me\s+through\b|which\s+(button|menu|setting|option)\b)")]
    private static partial Regex GuideWords();
}
