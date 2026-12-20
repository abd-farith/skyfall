using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Skyfall.Core.Commands;

namespace Skyfall.Core.Providers;

/// <summary>
/// A scripted planner that needs no key and no network. It reads the task and the element list
/// from the prompt and writes plausible commands, so the whole pipeline can be tried offline.
/// </summary>
public sealed partial class DemoProvider : IModelProvider
{
    public VendorInfo Vendor => Vendors.Demo;
    public string Model => "scripted";
    public CoordinateSpace Space => CoordinateSpace.Pixels;

    public TimeSpan LineDelay { get; init; } = TimeSpan.FromMilliseconds(120);

    public async IAsyncEnumerable<ModelChunk> StreamAsync(ModelRequest request, [EnumeratorCancellation] CancellationToken ct)
    {
        var guide = request.System.Contains("MODE: guide", StringComparison.Ordinal);
        foreach (var line in Plan(request.UserText, guide))
        {
            await Task.Delay(LineDelay, ct).ConfigureAwait(false);
            yield return new ModelChunk(line + "\n");
        }
        yield return new ModelChunk("", StopKind.EndOfTurn);
    }

    internal static IEnumerable<string> Plan(string prompt, bool guide = false)
    {
        var task = TaskRegex().Match(prompt) is { Success: true } m ? m.Groups[1].Value.Trim() : "";
        var turn = TurnRegex().Match(prompt) is { Success: true } t ? int.Parse(t.Groups[1].Value) : 1;
        var elements = ElementRegex().Matches(prompt)
            .Select(x => (N: int.Parse(x.Groups[1].Value), Role: x.Groups[2].Value, Name: x.Groups[3].Value))
            .ToList();
        var lower = task.ToLowerInvariant();

        if (turn > 1)
        {
            yield return "done \"That should do it (demo model).\"";
            yield break;
        }

        if (guide || lower.StartsWith("how do i", StringComparison.Ordinal) || lower.StartsWith("where is", StringComparison.Ordinal)
            || lower.StartsWith("where's", StringComparison.Ordinal) || lower.StartsWith("show me", StringComparison.Ordinal))
        {
            var words = lower.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => w.Trim('?', '.', '!', ',')).Where(w => w.Length > 3).ToList();
            var match = elements.FirstOrDefault(e => words.Any(w => e.Name.Contains(w, StringComparison.OrdinalIgnoreCase)));
            var first = match != default ? match : elements.FirstOrDefault(e => e.Role is "button" or "menuitem" or "link");
            if (first != default) yield return $"point #{first.N} \"{(match != default ? match.Name : "Start here")}\"";
            yield return "say \"This is the offline demo model. Pick a real model to get real answers.\"";
            yield return "done \"\"";
            yield break;
        }

        if (SearchRegex().Match(task) is { Success: true } s)
        {
            var what = s.Groups[2].Value.Trim().Trim('"');
            var field = elements.FirstOrDefault(e => e.Role is "edit" or "search" or "combobox"
                && (e.Name.Contains("search", StringComparison.OrdinalIgnoreCase) || e.Name.Contains("find", StringComparison.OrdinalIgnoreCase)));
            if (field == default) field = elements.FirstOrDefault(e => e.Role is "edit" or "search");
            if (field != default)
            {
                yield return $"I'll type into the {field.Name} field.";
                yield return $"type #{field.N} \"{what}\"";
                var button = elements.FirstOrDefault(e => e.Role == "button" && e.Name.Contains("search", StringComparison.OrdinalIgnoreCase));
                yield return button != default ? $"press #{button.N}" : "press enter";
                yield return $"done \"Searched for {what}\"";
                yield break;
            }
            yield return "press ctrl+f";
            yield return $"type \"{what}\"";
            yield return $"done \"Looked for {what}\"";
            yield break;
        }

        if (ClickRegex().Match(task) is { Success: true } c)
        {
            var name = c.Groups[2].Value.Trim().Trim('"');
            var target = elements.FirstOrDefault(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (target == default) target = elements.FirstOrDefault(e => e.Name.Contains(name, StringComparison.OrdinalIgnoreCase));
            if (target != default)
            {
                yield return $"press #{target.N}";
                yield return $"done \"Pressed {target.Name}\"";
                yield break;
            }
            yield return $"say \"I can't find \\\"{name}\\\" on screen.\"";
            yield return "done \"\"";
            yield break;
        }

        yield return "say \"I'm the offline demo model: I can search, click named buttons and scroll. Pick a real model in Settings for anything else.\"";
        yield return "done \"\"";
    }

    [GeneratedRegex(@"^TASK:\s*(.+)$", RegexOptions.Multiline)]
    private static partial Regex TaskRegex();

    [GeneratedRegex(@"Turn (\d+) of \d+")]
    private static partial Regex TurnRegex();

    [GeneratedRegex(@"^#(\d+) (\w+) ""([^""]*)""", RegexOptions.Multiline)]
    private static partial Regex ElementRegex();

    [GeneratedRegex(@"\b(search for|search|find|look up|look for)\s+(.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex SearchRegex();

    [GeneratedRegex(@"^(click|press|tap|hit)\s+(?:on\s+)?(?:the\s+)?(.+?)(?:\s+button)?$", RegexOptions.IgnoreCase)]
    private static partial Regex ClickRegex();
}

/// <summary>Builds providers from a spec string.</summary>
public sealed class ProviderFactory(IKeyStore keys, Func<string, string?>? baseUrlFor = null)
{
    public IModelProvider Create(ProviderSpec spec)
    {
        var baseUrl = baseUrlFor?.Invoke(spec.Vendor.Id);
        return spec.Vendor.Id switch
        {
            "anthropic" => new AnthropicProvider(spec.Model, keys),
            "openai" => new OpenAIProvider(spec.Model, keys, baseUrl),
            "gemini" => new GeminiProvider(spec.Model, keys),
            "openrouter" or "ollama" or "lmstudio" or "openai-compatible" => new ChatCompletionsProvider(spec.Vendor, spec.Model, keys, baseUrl),
            "demo" => new DemoProvider(),
            _ => throw new ProviderException($"{spec.Vendor.DisplayName} cannot plan"),
        };
    }

    public IModelProvider Create(string spec) => Create(ProviderSpec.Parse(spec));
}
