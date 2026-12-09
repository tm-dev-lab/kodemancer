using Kodemancer.Core.Agents;
using Kodemancer.Core.Catalog;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Anthropic;
using Kodemancer.Core.Providers.ChatCompletions;
using Kodemancer.Core.Providers.Gemini;
using Kodemancer.Core.Providers.Relax;
using Kodemancer.Core.Providers.Responses;
using Kodemancer.Core.Providers.Transport;

namespace Kodemancer.Core.Binding;

/// <summary>The shared collaborators every resolved backend uses (one HttpClient, the process registries).</summary>
public sealed record BackendServices(HttpClient Client)
{
    public TransportOptions Transport { get; init; } = TransportOptions.Default;

    public TimeProvider Time { get; init; } = TimeProvider.System;

    public PacerRegistry Pacers { get; init; } = PacerRegistry.Shared;

    public RelaxMemory Relax { get; init; } = RelaxMemory.Shared;

    public Action<TransportNotice>? OnNotice { get; init; }

    public Action<CutDiagnosis>? OnCut { get; init; }
}

/// <summary>A tier resolved to a ready backend plus what the catalog knows about its model.</summary>
/// <param name="Lab">The model lab for the cross-provider review rule; null when it is not known (see <see cref="TierResolver.Lab"/>).</param>
public sealed record ResolvedModel(Tier Tier, string ConnectionId, string Model, Effort? Effort, ProtocolFamily Protocol, string? Lab, IModelBackend Backend)
{
    /// <summary>The catalog entry of the model; null when the catalog does not list it.</summary>
    public CatalogModel? Entry { get; init; }

    public int? MaxOutputTokens => Entry?.MaxOutputTokens;

    public int? ContextWindow => Entry?.ContextWindow;

    public ModelPricing? Pricing => Entry?.Pricing;

    /// <summary>
    /// The loop options for this model: model and effort, the catalog's output cap (never raising a lower
    /// configured one), its context window, and its pricing as the budget's Pricer and cache prices.
    /// A cost cap (<see cref="RunBudget.MaxUsd"/>) with no known pricing and no Pricer of the caller is
    /// <c>pricing_unknown</c>: the cap could never be measured.
    /// </summary>
    public Result<AgentLoopOptions, BindingError> Apply(AgentLoopOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var maxOutput = options.MaxOutputTokens;
        if (MaxOutputTokens is { } known && (maxOutput is null || known < maxOutput))
        {
            maxOutput = known;
        }
        var pricing = Pricing;
        if (pricing is null && options.Pricer is null && options.Budget?.MaxUsd is not null)
        {
            return new BindingError("pricing_unknown", Model);
        }
        return options with
        {
            Model = Model,
            Effort = Effort,
            MaxOutputTokens = maxOutput,
            ContextWindowTokens = ContextWindow ?? options.ContextWindowTokens,
            Pricer = pricing is null ? options.Pricer : pricing.Price,
            CachePrices = pricing?.CachePrices ?? options.CachePrices,
        };
    }
}

/// <summary>
/// Resolves tiers to backends (BLUEPRINT section 3 and 5, RPL-012). Keys come from <c>resolveKey</c> (the CLI's
/// environment or Credential Manager lookup); the catalog feeds the Anthropic and Gemini per-model output
/// limits (PRV-038, PRV-022) and the loop's pricing. Pure: no I/O besides what the backends do when called.
/// </summary>
public sealed class TierResolver(ModelConfig config, ModelCatalog catalog, Func<string, SecretValue?> resolveKey, BackendServices services)
{
    public Result<ResolvedModel, BindingError> Resolve(Tier tier)
    {
        if (!config.Tiers.TryGetValue(tier, out var binding))
        {
            return new BindingError("tier_unbound", tier.ToString());
        }
        if (config.Connection(binding.Connection) is not { } connection)
        {
            return new BindingError("tier_unknown_connection", tier.ToString());
        }
        var catalogProvider = CatalogProvider(connection);
        var entry = catalogProvider is null ? null : catalog.Find(catalogProvider, binding.Model);
        var backend = Backend(connection, catalogProvider);
        if (!backend.TryGetValue(out var built))
        {
            return backend.Error;
        }
        return new ResolvedModel(tier, connection.Id, binding.Model, binding.Effort, connection.Protocol, Lab(connection, entry), built)
        {
            Entry = entry,
        };
    }

    /// <summary>RPL-012: the default tier of an agent function, resolved.</summary>
    public Result<ResolvedModel, BindingError> Resolve(AgentFunction function) => Resolve(ModelConfig.DefaultTier(function));

    /// <summary>
    /// BLUEPRINT section 5 / RPL-012: the reviewer's tier; with <see cref="ReviewBinding.RequireDifferentLab"/>, the
    /// first of the review tier and its fallbacks whose lab is known and differs from the executor's. Fails closed:
    /// an unknown lab never counts as different, so an unknown executor lab is <c>lab_unknown</c> (naming its
    /// connection), and when no candidate qualifies the result is <c>lab_unknown</c> for the first candidate whose
    /// lab is unknown, else <c>review_same_lab</c>.
    /// </summary>
    public Result<ResolvedModel, BindingError> ResolveReviewer(Tier executorTier)
    {
        var review = config.Review;
        if (!review.RequireDifferentLab)
        {
            return Resolve(review.Tier);
        }
        var executor = LabOf(executorTier);
        if (!executor.TryGetValue(out var known))
        {
            return executor.Error;
        }
        if (known.Lab is not { } executorLab)
        {
            return new BindingError("lab_unknown", known.Connection);
        }
        string? unknown = null;
        foreach (var candidate in new[] { review.Tier }.Concat(review.Fallbacks))
        {
            if (!LabOf(candidate).TryGetValue(out var other))
            {
                continue;
            }
            if (other.Lab is null)
            {
                unknown ??= other.Connection;
            }
            else if (!string.Equals(other.Lab, executorLab, StringComparison.OrdinalIgnoreCase))
            {
                return Resolve(candidate);
            }
        }
        return unknown is null ? new BindingError("review_same_lab", executorLab) : new BindingError("lab_unknown", unknown);
    }

    private Result<(string Connection, string? Lab), BindingError> LabOf(Tier tier)
    {
        if (!config.Tiers.TryGetValue(tier, out var binding) || config.Connection(binding.Connection) is not { } connection)
        {
            return new BindingError("tier_unbound", tier.ToString());
        }
        var provider = CatalogProvider(connection);
        return (connection.Id, Lab(connection, provider is null ? null : catalog.Find(provider, binding.Model)));
    }

    /// <summary>
    /// The canonical lab (<see cref="ModelLabs"/>), or null when unknown: the connection's explicit <c>lab</c> wins,
    /// else the lab the catalog entry of the model lists (looked up by the full id as the catalog has it, e.g.
    /// <c>qwen/qwen3-coder</c> on OpenRouter). Nothing is guessed: no router prefix, provider id or connection id.
    /// </summary>
    public static string? Lab(ConnectionConfig connection, CatalogModel? entry)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (connection.Lab is not null)
        {
            return ModelLabs.Normalize(connection.Lab); // outside the canonical set: unknown, so it fails closed
        }
        return ModelLabs.Normalize(entry?.Lab);
    }

    /// <summary>The models.dev provider id: explicit, else by protocol, else by well-known host.</summary>
    public static string? CatalogProvider(ConnectionConfig connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (!string.IsNullOrWhiteSpace(connection.CatalogProvider))
        {
            return connection.CatalogProvider;
        }
        switch (connection.Protocol)
        {
            case ProtocolFamily.AnthropicMessages:
                return "anthropic";
            case ProtocolFamily.Gemini:
                return "google";
            default:
                break;
        }
        var host = Uri.TryCreate(connection.BaseUrl, UriKind.Absolute, out var uri) ? uri.Host.ToLowerInvariant() : string.Empty;
        return host switch
        {
            "api.openai.com" => "openai",
            "api.deepseek.com" => "deepseek",
            "openrouter.ai" => "openrouter",
            _ when host.EndsWith("aliyuncs.com", StringComparison.Ordinal) => "alibaba",
            _ when uri is { Port: 11434 } => "ollama",
            _ => null,
        };
    }

    private Result<IModelBackend, BindingError> Backend(ConnectionConfig connection, string? catalogProvider)
    {
        SecretValue? key = null;
        if (connection.KeyRef is { } keyRef)
        {
            key = resolveKey(keyRef);
            if (key is null)
            {
                return new BindingError("key_unavailable", connection.Id);
            }
        }
        var known = catalogProvider is null ? new Dictionary<string, int>() : catalog.MaxOutputTokens(catalogProvider);
        return connection.Protocol switch
        {
            ProtocolFamily.ChatCompletions => Wrap(connection, ChatCompletionsConnection.Create(connection.Id, connection.BaseUrl ?? string.Empty, key),
                c => new ChatCompletionsBackend(c, services.Client, new ChatCompletionsBackendOptions
                {
                    Transport = services.Transport, Time = services.Time, Pacers = services.Pacers, Relax = services.Relax,
                    OnNotice = services.OnNotice, OnCut = services.OnCut,
                })),
            ProtocolFamily.OpenAIResponses => Wrap(connection, ResponsesConnection.Create(connection.Id, connection.BaseUrl ?? string.Empty, key),
                c => new ResponsesBackend(c, services.Client, new ResponsesBackendOptions
                {
                    Transport = services.Transport, Time = services.Time, Pacers = services.Pacers, Relax = services.Relax,
                    OnNotice = services.OnNotice, OnCut = services.OnCut,
                })),
            ProtocolFamily.AnthropicMessages => Wrap(connection, AnthropicConnection.Create(connection.Id, key, connection.BaseUrl, connection.Thinking),
                c => new AnthropicBackend(c with { KnownMaxTokens = known }, services.Client, new AnthropicBackendOptions
                {
                    Transport = services.Transport, Time = services.Time, Pacers = services.Pacers, Relax = services.Relax,
                    OnNotice = services.OnNotice, OnCut = services.OnCut,
                })),
            ProtocolFamily.Gemini => Wrap(connection, GeminiConnection.Create(connection.Id, key, connection.BaseUrl),
                c => new GeminiBackend(c with { KnownMaxTokens = known }, services.Client, new GeminiBackendOptions
                {
                    Transport = services.Transport, Time = services.Time, Pacers = services.Pacers, Relax = services.Relax,
                    OnNotice = services.OnNotice, OnCut = services.OnCut,
                })),
            _ => new BindingError("unknown_protocol", connection.Id),
        };
    }

    private static Result<IModelBackend, BindingError> Wrap<TConnection>(
        ConnectionConfig connection, Result<TConnection, ProviderError> created, Func<TConnection, IModelBackend> build)
    {
        if (!created.TryGetValue(out var value))
        {
            var code = created.Error is ProviderError.InvalidConfig invalid ? invalid.ReasonCode : "invalid_connection";
            return new BindingError("invalid_connection:" + code, connection.Id);
        }
        return Result.Ok<IModelBackend, BindingError>(build(value));
    }
}
