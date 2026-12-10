using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Anthropic;

namespace Kodemancer.Core.Binding;

/// <summary>BLUEPRINT section 5: models bind to tiers, not to agents.</summary>
public enum Tier
{
    /// <summary>Triage, spec, plan, tasks tagged complex, escalations.</summary>
    Deep,

    /// <summary>Normal task execution.</summary>
    Standard,

    /// <summary>Exploration, summaries, mechanical tasks.</summary>
    Fast,
}

/// <summary>
/// A user-configured connection: wire protocol, base URL and a reference to its key (never the key).
/// <see cref="KeyRef"/> is <c>credman:TARGET</c> (Windows Credential Manager, M1-19) or null for a keyless
/// connection; the CLI resolves it.
/// </summary>
public sealed record ConnectionConfig(string Id, ProtocolFamily Protocol, string? BaseUrl, string? KeyRef)
{
    /// <summary>The models.dev provider id for catalog lookups; inferred from protocol and host when null.</summary>
    public string? CatalogProvider { get; init; }

    /// <summary>
    /// The model lab for the cross-provider review rule, canonical (<see cref="Catalog.ModelLabs"/>; the loader
    /// normalizes aliases such as <c>qwen</c> and rejects others as <c>lab_invalid</c>). Wins over the catalog
    /// entry's lab; when both are null the lab is unknown (see <see cref="TierResolver.Lab"/>).
    /// </summary>
    public string? Lab { get; init; }

    /// <summary>Anthropic only: the starting thinking style (PRV-039).</summary>
    public AnthropicThinkingStyle Thinking { get; init; } = AnthropicThinkingStyle.Adaptive;
}

/// <summary>BLUEPRINT section 3: a tier is connection + model + effort.</summary>
public sealed record TierBinding(string Connection, string Model, Effort? Effort);

/// <summary>
/// BLUEPRINT section 5 / RPL-012: the reviewer points to a tier and may require a model lab different from
/// the executor's; <see cref="Fallbacks"/> are tried in order when the preferred tier has the same lab.
/// </summary>
public sealed record ReviewBinding(Tier Tier, bool RequireDifferentLab, EquatableList<Tier> Fallbacks)
{
    public static ReviewBinding Default { get; } = new(Tier.Standard, false, new([]));
}

/// <summary>The connections, the tier bindings and the review preference (the JSON shape is in <see cref="ModelConfigLoader"/>).</summary>
public sealed record ModelConfig(
    EquatableList<ConnectionConfig> Connections,
    IReadOnlyDictionary<Tier, TierBinding> Tiers,
    ReviewBinding Review)
{
    public ConnectionConfig? Connection(string id) => Connections.FirstOrDefault(c => c.Id == id);

    /// <summary>BLUEPRINT section 3: a task's tag picks its tier (complex: Deep, normal: Standard, simple/mechanical: Fast).</summary>
    public static Tier? TierForTask(string complexity) => complexity?.Trim().ToLowerInvariant() switch
    {
        "complex" => Tier.Deep,
        "normal" => Tier.Standard,
        "simple" or "mechanical" => Tier.Fast,
        _ => null,
    };

    /// <summary>RPL-012 default bindings: planner plan/recover/arbitrate Deep; executor and reviewer Standard; planner report Fast.</summary>
    public static Tier DefaultTier(AgentFunction function) => function switch
    {
        AgentFunction.Plan => Tier.Deep,
        AgentFunction.Report => Tier.Fast,
        _ => Tier.Standard,
    };
}

/// <summary>The functions RPL-012 binds by default.</summary>
public enum AgentFunction
{
    /// <summary>Planner <c>plan</c>, <c>recover</c>, <c>arbitrate</c>.</summary>
    Plan,

    Execute,

    /// <summary>Reviewer <c>review_task</c>, <c>final_verification</c>, <c>review_plan</c>.</summary>
    Review,

    /// <summary>Planner <c>report</c>, <c>update_agents_md</c>, <c>answer_question</c>.</summary>
    Report,
}

/// <summary>A config or binding failure with a stable code and the offending name (never a key).</summary>
public sealed record BindingError(string Code, string? Subject = null);
