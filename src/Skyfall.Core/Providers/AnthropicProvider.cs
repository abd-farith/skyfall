using System.Runtime.CompilerServices;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta.Messages;
using Skyfall.Core.Commands;

namespace Skyfall.Core.Providers;

/// <summary>
/// Claude through the official Anthropic SDK. Streams text; when a request is declined by a
/// safety classifier, the server-side fallback re-serves it with the recommended model.
/// </summary>
public sealed class AnthropicProvider(string model, IKeyStore keys) : IModelProvider
{
    private AnthropicClient? _client;
    private string? _clientKey;

    public VendorInfo Vendor => Vendors.Anthropic;
    public string Model { get; } = model;
    public CoordinateSpace Space => CoordinateSpace.Pixels;

    private AnthropicClient Client(string key)
    {
        if (_client is null || _clientKey != key)
        {
            _client = new AnthropicClient { ApiKey = key };
            _clientKey = key;
        }
        return _client;
    }

    public async IAsyncEnumerable<ModelChunk> StreamAsync(ModelRequest request, [EnumeratorCancellation] CancellationToken ct)
    {
        var key = keys.Get(Vendor.KeyName!) ?? throw new ProviderException("No Anthropic key is saved", authProblem: true);

        var content = new List<BetaContentBlockParam>();
        foreach (var img in request.Images)
        {
            content.Add(new BetaImageBlockParam
            {
                Source = new BetaBase64ImageSource
                {
                    Data = Convert.ToBase64String(img.Data),
                    MediaType = img.MediaType == "image/png" ? MediaType.ImagePng : MediaType.ImageJpeg,
                },
            });
        }
        content.Add(new BetaTextBlockParam { Text = request.UserText });

        var parameters = new MessageCreateParams
        {
            Model = Model,
            MaxTokens = request.MaxTokens,
            // The instructions are the same every turn: cache them so each turn reads them back cheaply and sooner.
            System = new List<BetaTextBlockParam> { new() { Text = request.System, CacheControl = new BetaCacheControlEphemeral() } },
            Messages = [new BetaUserMessageParam { Content = content }],
            OutputConfig = new BetaOutputConfig
            {
                Effort = request.Effort switch
                {
                    Effort.Fast => Anthropic.Models.Beta.Messages.Effort.Low,
                    Effort.Balanced => Anthropic.Models.Beta.Messages.Effort.Medium,
                    _ => Anthropic.Models.Beta.Messages.Effort.High,
                },
            },
        };
        // A declined request is re-served by the recommended model, except on Haiku, which has no server-side fallback.
        if (!Model.Contains("haiku", StringComparison.OrdinalIgnoreCase))
        {
            parameters = parameters with
            {
                Betas = ["server-side-fallback-2026-07-01"],
                Fallbacks = new Default(),
            };
        }

        var stop = StopKind.EndOfTurn;
        string? detail = null;
        var stream = Client(key).Beta.Messages.CreateStreaming(parameters, ct);
        await using var e = stream.GetAsyncEnumerator(ct);
        while (true)
        {
            BetaRawMessageStreamEvent evt;
            try
            {
                if (!await e.MoveNextAsync().ConfigureAwait(false)) break;
                evt = e.Current;
            }
            catch (AnthropicApiException ex)
            {
                var auth = ex is AnthropicUnauthorizedException or AnthropicForbiddenException;
                throw new ProviderException(
                    (auth ? "Anthropic did not accept the key: " : "Anthropic refused the request: ") + Http.Scrub(ex.Message),
                    auth, ex);
            }

            if (evt.TryPickContentBlockDelta(out var delta) && delta.Delta.TryPickText(out var text))
            {
                yield return new ModelChunk(text.Text);
            }
            else if (evt.TryPickDelta(out var messageDelta))
            {
                var reason = messageDelta.Delta.StopReason?.ToString();
                if (reason is not null)
                {
                    if (reason.Contains("max_tokens", StringComparison.OrdinalIgnoreCase) || reason.Contains("MaxTokens", StringComparison.Ordinal))
                        stop = StopKind.Truncated;
                    else if (reason.Contains("refusal", StringComparison.OrdinalIgnoreCase))
                    {
                        stop = StopKind.Refused;
                        detail = "Claude declined this request";
                    }
                }
            }
        }
        yield return new ModelChunk("", stop, detail);
    }
}
