using Kodemancer.Core.Agents.Spill;
using Kodemancer.Core.Models;
using Kodemancer.Core.Permissions;

namespace Kodemancer.Core.Agents;

/// <summary>Configuration of one loop session, set by the host (never by the model).</summary>
public sealed record AgentLoopOptions
{
    /// <summary>LTP-001 range for a configured ceiling; values outside are clamped.</summary>
    public const int MinSteps = 10;

    public const int MaxStepsCeiling = 1000;

    public required AgentRole Role { get; init; }

    /// <summary>Model id sent in every request (one model per session, BLUEPRINT section 4).</summary>
    public required string Model { get; init; }

    /// <summary>LTP-001: null uses the role default; a value is clamped to 10..1000.</summary>
    public int? MaxSteps { get; init; }

    public Effort? Effort { get; init; }

    /// <summary>
    /// Completion tokens the budget reserves before a call when <see cref="MaxOutputTokens"/> is unset.
    /// 4096 is the usual default output limit of the providers we target; a longer reply can still
    /// pass the cap by its excess, so a run with a tight cap should set MaxOutputTokens.
    /// </summary>
    public const int DefaultCompletionReserve = 4096;

    /// <summary>Sent to the provider, and the completion reserve of the budget check (BLUEPRINT 4.1).</summary>
    public int? MaxOutputTokens { get; init; }

    /// <summary>
    /// LTP-030 prompt-cache key. Null with <see cref="SessionId"/> set computes it from the workspace
    /// root, the session id and the opening (<see cref="PromptCacheKey"/>); null without a session id sends none.
    /// </summary>
    public string? CacheKey { get; init; }

    /// <summary>LTP-030 session id: <c>role:task:attempt</c>. Also names the spill folder (LTP-033).</summary>
    public string? SessionId { get; init; }

    /// <summary>Per-run budget cap; null means no cap (the step ceiling still applies).</summary>
    public RunBudget? Budget { get; init; }

    /// <summary>Prices a call's usage for the cost cap and the result's cost; null counts cost as zero.</summary>
    public Func<Usage, UsdCost>? Pricer { get; init; }

    /// <summary>LTP-026: cache prices of the model; null applies compaction without the cost check.</summary>
    public CachePrices? CachePrices { get; init; }

    /// <summary>LTP-035: context window of the model in tokens (default 128 000).</summary>
    public int ContextWindowTokens { get; init; } = 128_000;

    /// <summary>LTP-023..LTP-028 thresholds (initial values, to calibrate from events).</summary>
    public ContextPolicy Context { get; init; } = new();

    /// <summary>LTP-010 seam: the Developer's local check before "done" (filled by the M2 flow).</summary>
    public IFinalCheck FinalCheck { get; init; } = NoFinalCheck.Instance;

    /// <summary>LTP-021 content for the Developer reminder; null sends no reminder.</summary>
    public DeveloperReminder? Reminder { get; init; }

    /// <summary>LTP-004: title of the criteria section the exhausted summary must end with.</summary>
    public string CriteriaTitle { get; init; } = "Criteria";

    /// <summary>LTP-033 store for full outputs; null only cuts (the marker says nothing was stored).</summary>
    public IOutputSpillStore? Spill { get; init; }

    /// <summary>Loop events (compaction, summary, spill, notes...). Must not throw.</summary>
    public Action<LoopEvent>? OnEvent { get; init; }

    /// <summary>LTP-001 default ceilings per role.</summary>
    public static int DefaultSteps(AgentRole role) => role switch
    {
        AgentRole.Developer => 150,
        AgentRole.Reviewer => 40,
        _ => 25,
    };

    /// <summary>The ceiling in force: the role default, or the configured value clamped to 10..1000 (LTP-001).</summary>
    public int EffectiveMaxSteps => MaxSteps is { } n ? Math.Clamp(n, MinSteps, MaxStepsCeiling) : DefaultSteps(Role);
}

/// <summary>Per-run cap. Reaching it, or a next call that would pass it, stops the run as an escalation.</summary>
public sealed record RunBudget(long? MaxTokens = null, decimal? MaxUsd = null);

/// <summary>Cache prices in USD per million tokens (LTP-026).</summary>
public sealed record CachePrices(decimal CacheReadPerMTok, decimal CacheWritePerMTok);

/// <summary>Content of the Developer reminder (LTP-021): criteria and open findings, cut by the loop.</summary>
public sealed record DeveloperReminder(string Criteria, string? OpenFindings = null);

/// <summary>Context thresholds (LTP-023, LTP-028, LTP-035). Initial values, to calibrate from events.</summary>
public sealed record ContextPolicy
{
    /// <summary>LTP-023: compaction runs above max(next_at, this).</summary>
    public int CompactAtTokens { get; init; } = 24_000;

    /// <summary>LTP-023: compaction cleans until the estimate drops to this, and next_at = estimate + this.</summary>
    public int CompactLowWatermarkTokens { get; init; } = 12_000;

    /// <summary>LTP-023: the most recent results per tool name that are never compacted.</summary>
    public int KeepRecentPerTool { get; init; } = 5;

    /// <summary>LTP-023: results and string arguments above this become notes.</summary>
    public int LargeItemBytes { get; init; } = 1024;

    /// <summary>LTP-028: trim when history has more than this many messages...</summary>
    public int TrimAboveMessages { get; init; } = 320;

    /// <summary>LTP-028: ...keeping this many recent ones.</summary>
    public int TrimKeepMessages { get; init; } = 200;

    /// <summary>LTP-035: absolute summary threshold (the other bound is 85% of the window).</summary>
    public int SummaryMaxThresholdTokens { get; init; } = 48_000;
}
