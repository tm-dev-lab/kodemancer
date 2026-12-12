using System.Diagnostics;
using System.Text.Json;
using Kodemancer.Core.Binding;
using Kodemancer.Core.Models;
using Kodemancer.Core.Permissions;

namespace Kodemancer.Core.Delivery.Events;

/// <summary>
/// M3-03: what the delivery engine tells a live listener (the app's board). Every event is raised after the state it
/// reports is durably written, so a listener that reloads the state sees it. Events carry ids and codes, never free text
/// (no model text, no command text, no secrets). A listener must not block; one that throws never breaks the run.
/// </summary>
public interface IDeliveryEvents
{
    void Publish(DeliveryEvent e);
}

/// <summary>The default listener: nothing.</summary>
public sealed class NoDeliveryEvents : IDeliveryEvents
{
    public static readonly NoDeliveryEvents Instance = new();

    public void Publish(DeliveryEvent e)
    {
    }
}

public abstract record DeliveryEvent(string SpecId);

/// <summary>A task's status or phase changed (the board moves the card).</summary>
public sealed record TaskPhaseChanged(string SpecId, string TaskId, DeliveryTaskStatus Status, TaskPhase? Phase) : DeliveryEvent(SpecId);

public sealed record AttemptStarted(string SpecId, string TaskId, int Number, TaskTier Tier, string? Model) : DeliveryEvent(SpecId);

/// <summary>A proof entry starts; <paramref name="TaskId"/> null is the final verification (M2-18).</summary>
public sealed record ProofEntryStarted(string SpecId, string? TaskId, int Index, bool Rerun) : DeliveryEvent(SpecId);

/// <param name="Outcome">The <see cref="Proof.ProofEntryProgress"/> outcome code (passed, failed, cancelled, a termination or a refusal code).</param>
public sealed record ProofEntryFinished(string SpecId, string? TaskId, int Index, bool Rerun, string Outcome, int? ExitCode) : DeliveryEvent(SpecId);

/// <summary>A review starts; <paramref name="TaskId"/> null is the final verification's review.</summary>
public sealed record ReviewStarted(string SpecId, string? TaskId, int Attempt, Tier ExecutorTier) : DeliveryEvent(SpecId);

/// <param name="Verdict"><c>approved</c>, <c>changes_requested</c>, a review error code, or the final verification's status code.</param>
/// <param name="OpenFindings">The ids of the task's findings still open after the review.</param>
public sealed record ReviewVerdictGiven(string SpecId, string? TaskId, string Verdict, IReadOnlyList<string> OpenFindings) : DeliveryEvent(SpecId);

/// <summary>The task is DONE; DONE itself comes from Git (DLV-001), so the listener reads the commit there.</summary>
public sealed record Integrated(string SpecId, string TaskId, string? ReviewedSha) : DeliveryEvent(SpecId);

/// <summary>
/// Something waits for the human: a task in NEEDS_YOU (<paramref name="Kind"/> set), a BLOCKED task (kind null, the block
/// code), a proposed final-fix task (kind null, <c>final_fix_proposed</c>), or the planner's questions (no task).
/// </summary>
public sealed record NeedsYouRaised(string SpecId, string? TaskId, NeedsYouKind? Kind, string Code) : DeliveryEvent(SpecId);

public sealed record NeedsYouCleared(string SpecId, string? TaskId, NeedsYouKind? Kind, string Code) : DeliveryEvent(SpecId);

public sealed record SpecStatusChanged(string SpecId, SpecStatus Status) : DeliveryEvent(SpecId);

/// <summary>One model call appended to the spend log.</summary>
public sealed record SpendAppended(string SpecId, string? TaskId, string Role, string Model, long InputTokens, long OutputTokens, decimal Usd)
    : DeliveryEvent(SpecId)
{
    public static SpendAppended From(SpendEntry e)
    {
        ArgumentNullException.ThrowIfNull(e);
        return new(e.Spec, e.Task, e.Role, e.Model, e.InputTokens, e.OutputTokens, e.Usd);
    }
}

/// <summary>
/// M3-24 (8): an Autonomous feature's spending reached 80% of its limit (code <c>spend_limit_80</c>); raised once per run,
/// when first seen at or above the mark. The card warns; nothing stops until the limit itself.
/// </summary>
public sealed record SpendLimitWarning(string SpecId, string? TaskId, decimal SpentUsd, decimal LimitUsd) : DeliveryEvent(SpecId)
{
    public const string Code = Autonomy.AutonomyCodes.SpendWarning;
}

/// <summary>
/// M3-22h: the final verification starts (again, on M3-36's second try: <paramref name="Attempt"/> 2), at the run's clock time,
/// so the Board can say "Running for 2:14" and start its steps over.
/// </summary>
public sealed record FinalCheckStarted(string SpecId, DateTimeOffset At, int Attempt) : DeliveryEvent(SpecId);

/// <summary>
/// M3-22h: the final verification's clean copy is ready: the scratch worktree on the integration tip exists and the tasks'
/// approved setup ran in it, so the proofs start next (the Board's first step resolves).
/// </summary>
public sealed record FinalCopyReady(string SpecId) : DeliveryEvent(SpecId);

/// <summary>M3-22h: how a feature's run ended, from its durable state (<see cref="FeatureEnded"/>).</summary>
public enum FeatureEnding
{
    /// <summary>The hand-off put the feature into the person's project (every goal met, or a plan with no goals).</summary>
    Delivered,

    /// <summary>The final check found a gap the first time; a fix task was proposed and the run fixes it by itself.</summary>
    FixStarted,

    /// <summary>The hand-off held the feature off the person's branch (a goal still not met, or the check could not run).</summary>
    Held,

    /// <summary>The work is finished but the hand-off waits for the person (name and email, the same file changed, the branch moved).</summary>
    WaitsForYou,
}

/// <summary>
/// M3-22h: a feature reached an ending (gap5/DeliveredBanner, DeliveredToasts). Raised once per change of the durable state
/// (a new hand-off, a newly proposed fix), never on the first sight of a state, so opening a finished project raises nothing.
/// </summary>
public sealed record FeatureEnded(string SpecId, FeatureEnding Ending) : DeliveryEvent(SpecId);

/// <summary>Stable codes of the event seam.</summary>
public static class DeliveryEventCodes
{
    /// <summary>A listener threw; the run went on and the failure is reported as a warning.</summary>
    public const string ListenerFailed = "event_listener_failed";

    public const string Approved = "approved";
    public const string ChangesRequested = "changes_requested";
    public const string Questions = "questions";

    /// <summary>An enum member as its stable snake_case code (<c>FixProposed</c> → <c>fix_proposed</c>).</summary>
    public static string Of<T>(T value)
        where T : struct, Enum => JsonNamingPolicy.SnakeCaseLower.ConvertName(value.ToString());
}

/// <summary>
/// Wraps the host's listener: an exception from it never reaches the engine. It is traced and kept as a coded warning
/// (the runner adds it to its report), never swallowed silently.
/// </summary>
internal sealed class EventGuard(IDeliveryEvents? inner) : IDeliveryEvents
{
    private readonly IDeliveryEvents _inner = inner ?? NoDeliveryEvents.Instance;
    private readonly List<DeliveryWarning> _failures = [];

    public void Publish(DeliveryEvent e)
    {
        try
        {
            _inner.Publish(e);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            var detail = $"{e.GetType().Name}: {ex.GetType().Name}: {ProofRedact(ex.Message)}";
            Trace.TraceWarning($"{DeliveryEventCodes.ListenerFailed}: {detail}");
            lock (_failures)
                _failures.Add(new DeliveryWarning(DeliveryEventCodes.ListenerFailed, detail));
        }
    }

    public void Publish(IEnumerable<DeliveryEvent> events)
    {
        foreach (var e in events)
            Publish(e);
    }

    /// <summary>The failures since the last call, for the caller's report.</summary>
    public IReadOnlyList<DeliveryWarning> Drain()
    {
        lock (_failures)
        {
            var taken = _failures.ToList();
            _failures.Clear();
            return taken;
        }
    }

    private static string ProofRedact(string text) => Proof.ProofRunner.RedactOrWithhold(SecretRedactor.Redact, text);
}
