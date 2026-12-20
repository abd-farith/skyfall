using Skyfall.Core.Providers;

namespace Skyfall.App.Services;

/// <summary>Checks a key with one tiny request before saving it, and says plainly what went wrong.</summary>
public static class KeyCheck
{
    public sealed record Outcome(bool Ok, bool BadKey, string Message);

    public static async Task<Outcome> CheckAsync(Engine engine, VendorInfo vendor, string key, string? model = null)
    {
        var temp = new MemoryKeyStore();
        if (vendor.KeyName is { } name) temp.Set(name, key);
        var spec = new ProviderSpec(vendor.Id == "groq" ? Vendors.OpenAI : vendor, model ?? (vendor.DefaultDecider.Length > 0 ? vendor.DefaultDecider : vendor.DefaultPlanner));
        if (vendor.Id == "groq") return await CheckGroqAsync(key).ConfigureAwait(false);
        IModelProvider provider = spec.Vendor.Id switch
        {
            "anthropic" => new AnthropicProvider(spec.Model, temp),
            "openai" => new OpenAIProvider(spec.Model, temp, engine.Settings.Current.BaseUrlFor("openai")),
            "gemini" => new GeminiProvider(spec.Model, temp),
            _ => new ChatCompletionsProvider(spec.Vendor, spec.Model, temp, engine.Settings.Current.BaseUrlFor(spec.Vendor.Id)),
        };
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            await provider.CompleteAsync(new ModelRequest("Reply with the single word OK.", "Are you there?", [], MaxTokens: 64), cts.Token).ConfigureAwait(false);
            return new Outcome(true, false, $"{vendor.DisplayName} accepted the key.");
        }
        catch (ProviderException ex) when (ex.AuthProblem)
        {
            return new Outcome(false, true, ex.Message);
        }
        catch (OperationCanceledException)
        {
            return new Outcome(false, false, $"{vendor.DisplayName} didn't answer in time, so the key couldn't be checked.");
        }
        catch (Exception ex)
        {
            return new Outcome(false, false, "Couldn't check the key: " + Http.Scrub(ex.Message));
        }
    }

    private static async Task<Outcome> CheckGroqAsync(string key)
    {
        try
        {
            using var msg = new HttpRequestMessage(HttpMethod.Get, $"{Vendors.Groq.DefaultBaseUrl}/models");
            msg.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var r = await Http.Client.SendAsync(msg, cts.Token).ConfigureAwait(false);
            if (r.IsSuccessStatusCode) return new Outcome(true, false, "Groq accepted the key.");
            var auth = (int)r.StatusCode is 401 or 403;
            return new Outcome(false, auth, auth ? "Groq did not accept the key." : $"Groq answered {(int)r.StatusCode}.");
        }
        catch (Exception ex)
        {
            return new Outcome(false, false, "Couldn't check the key: " + ex.Message);
        }
    }
}
