using Skyfall.Core.Commands;

namespace Skyfall.Core.Providers;

public enum Effort { Fast, Balanced, Careful }

/// <summary>An image sent with a request.</summary>
public sealed record ImageInput(byte[] Data, string MediaType = "image/jpeg");

/// <summary>A single-turn request: the agent rebuilds its context every turn.</summary>
public sealed record ModelRequest(
    string System,
    string UserText,
    IReadOnlyList<ImageInput> Images,
    int MaxTokens = 800,
    Effort Effort = Effort.Fast,
    /// <summary>Ask for a JSON object only (decider questions).</summary>
    bool Json = false);

public enum StopKind { None, EndOfTurn, Truncated, Refused, Error }

/// <summary>A piece of streamed text. The final chunk carries <see cref="Stop"/>.</summary>
public sealed record ModelChunk(string Text, StopKind Stop = StopKind.None, string? Detail = null);

public sealed class ProviderException(string message, bool authProblem = false, Exception? inner = null)
    : Exception(message, inner)
{
    /// <summary>The key is missing, wrong or not allowed to use this model.</summary>
    public bool AuthProblem { get; } = authProblem;
}

/// <summary>A model that plans. Every implementation is a thin client; keys come from the key store at call time.</summary>
public interface IModelProvider
{
    VendorInfo Vendor { get; }
    string Model { get; }

    /// <summary>How this model writes coordinates.</summary>
    CoordinateSpace Space { get; }

    IAsyncEnumerable<ModelChunk> StreamAsync(ModelRequest request, CancellationToken ct);
}

public static class ModelProviderExtensions
{
    /// <summary>Collects a whole reply.</summary>
    public static async Task<(string Text, StopKind Stop)> CompleteAsync(this IModelProvider provider, ModelRequest request, CancellationToken ct)
    {
        var sb = new System.Text.StringBuilder();
        var stop = StopKind.None;
        await foreach (var chunk in provider.StreamAsync(request, ct).ConfigureAwait(false))
        {
            sb.Append(chunk.Text);
            if (chunk.Stop != StopKind.None) stop = chunk.Stop;
        }
        return (sb.ToString(), stop);
    }

    public static string Spec(this IModelProvider p) => $"{p.Vendor.Id}:{p.Model}";
}

/// <summary>A supported model vendor and its defaults.</summary>
public sealed record VendorInfo(
    string Id,
    string DisplayName,
    /// <summary>The company that receives your screen when this vendor is used. Null when nothing leaves the PC.</summary>
    string? Company,
    /// <summary>Name the key is stored under (and the environment variable it can also come from).</summary>
    string? KeyName,
    string DefaultPlanner,
    string DefaultDecider,
    CoordinateSpace Space,
    string? DefaultBaseUrl,
    string KeyHelpUrl,
    string? SpeechModel = null)
{
    public bool NeedsKey => KeyName is not null;
    public bool IsLocal => Company is null;
}

public static class Vendors
{
    public static readonly VendorInfo Anthropic = new(
        "anthropic", "Anthropic (Claude)", "Anthropic", "ANTHROPIC_API_KEY",
        "claude-opus-5-5", "claude-haiku-5-5", CoordinateSpace.Pixels, null,
        "https://platform.claude.com/settings/keys");

    public static readonly VendorInfo OpenAI = new(
        "openai", "OpenAI", "OpenAI", "OPENAI_API_KEY",
        "gpt-6.1-terra", "gpt-6-luna", CoordinateSpace.Pixels, "https://api.openai.com/v1",
        "https://platform.openai.com/api-keys", SpeechModel: "gpt-4o-mini-transcribe");

    public static readonly VendorInfo Gemini = new(
        "gemini", "Google Gemini", "Google", "GEMINI_API_KEY",
        "gemini-3.5-flash-lite", "gemini-3.1-flash-lite", CoordinateSpace.Grid1000,
        "https://generativelanguage.googleapis.com/v1beta", "https://aistudio.google.com/apikey",
        SpeechModel: "gemini-3.1-flash-lite");

    public static readonly VendorInfo OpenRouter = new(
        "openrouter", "OpenRouter (many models)", "OpenRouter", "OPENROUTER_API_KEY",
        "anthropic/claude-opus-5.5", "anthropic/claude-haiku-5.5", CoordinateSpace.Pixels,
        "https://openrouter.ai/api/v1", "https://openrouter.ai/settings/keys");

    public static readonly VendorInfo Groq = new(
        "groq", "Groq (voice only)", "Groq", "GROQ_API_KEY",
        "", "", CoordinateSpace.Pixels, "https://api.groq.com/openai/v1", "https://console.groq.com/keys",
        SpeechModel: "whisper-large-v3-turbo");

    public static readonly VendorInfo Ollama = new(
        "ollama", "Ollama (on this PC)", null, null,
        "qwen3-vl:8b", "qwen3-vl:8b", CoordinateSpace.Pixels, "http://127.0.0.1:11434/v1", "https://ollama.com/download");

    public static readonly VendorInfo LmStudio = new(
        "lmstudio", "LM Studio (on this PC)", null, null,
        "local-model", "local-model", CoordinateSpace.Pixels, "http://127.0.0.1:1234/v1", "https://lmstudio.ai");

    public static readonly VendorInfo Compatible = new(
        "openai-compatible", "Other OpenAI-compatible server", "your server", "OPENAI_COMPATIBLE_API_KEY",
        "model", "model", CoordinateSpace.Pixels, "http://127.0.0.1:8000/v1", "");

    public static readonly VendorInfo Demo = new(
        "demo", "Demo (offline, no key)", null, null,
        "scripted", "scripted", CoordinateSpace.Pixels, null, "");

    /// <summary>Vendors that can plan, in the order onboarding shows them.</summary>
    public static IReadOnlyList<VendorInfo> Planners { get; } =
        [Anthropic, OpenAI, Gemini, OpenRouter, Ollama, LmStudio, Compatible, Demo];

    public static IReadOnlyList<VendorInfo> All { get; } = [.. Planners, Groq];

    public static VendorInfo? Find(string id) =>
        All.FirstOrDefault(v => v.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
}

/// <summary>"vendor:model", for example "anthropic:claude-opus-5-5".</summary>
public sealed record ProviderSpec(VendorInfo Vendor, string Model)
{
    public static ProviderSpec Parse(string spec)
    {
        var colon = spec.IndexOf(':');
        var vendorId = colon < 0 ? spec : spec[..colon];
        var vendor = Vendors.Find(vendorId) ?? throw new FormatException($"Unknown model vendor '{vendorId}'");
        var model = colon < 0 || colon == spec.Length - 1 ? vendor.DefaultPlanner : spec[(colon + 1)..];
        return new ProviderSpec(vendor, model);
    }

    public override string ToString() => $"{Vendor.Id}:{Model}";
}

/// <summary>Reads API keys. The Windows app stores them in Credential Manager; tests use a dictionary.</summary>
public interface IKeyStore
{
    string? Get(string keyName);
    void Set(string keyName, string value);
    void Remove(string keyName);
}

public sealed class MemoryKeyStore : IKeyStore
{
    private readonly Dictionary<string, string> _keys = new(StringComparer.Ordinal);
    public string? Get(string keyName) => _keys.GetValueOrDefault(keyName) ?? Environment.GetEnvironmentVariable(keyName);
    public void Set(string keyName, string value) => _keys[keyName] = value;
    public void Remove(string keyName) => _keys.Remove(keyName);
}

/// <summary>What a saved key is used for, so Model &amp; keys can group keys by use and say so on each card.</summary>
public static class KeyUses
{
    public const string Planning = "planning";
    public const string SpeechToText = "speech-to-text";
    public const string SpokenReplies = "spoken replies";

    public static IReadOnlyList<string> For(VendorInfo vendor)
    {
        var uses = new List<string>();
        if (Vendors.Planners.Contains(vendor)) uses.Add(Planning);
        if (vendor.SpeechModel is not null) uses.Add(SpeechToText);
        if (vendor == Vendors.Gemini || vendor == Vendors.Groq) uses.Add(SpokenReplies);
        return uses;
    }

    /// <summary>A key that can't plan, only listen or speak (Groq).</summary>
    public static bool IsVoiceOnly(VendorInfo vendor) => !For(vendor).Contains(Planning) && For(vendor).Count > 0;

    /// <summary>"Used for planning, speech-to-text and spoken replies."</summary>
    public static string Sentence(VendorInfo vendor) => For(vendor) switch
    {
        [] => "",
        [var one] => $"Used for {one}.",
        var many => $"Used for {string.Join(", ", many.Take(many.Count - 1))} and {many[^1]}.",
    };
}
