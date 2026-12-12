using Kodemancer.Core.Models;

namespace Kodemancer.Core.Agents;

/// <summary>What one loop session produced.</summary>
/// <param name="Outcome">How it ended (LTP-002 plus the interruptions).</param>
/// <param name="FinalText">
/// The final answer (<see cref="LoopOutcome.Final"/>), the exhausted Developer summary (LTP-004) or
/// the exhausted Reviewer verdict text (LTP-005); null otherwise.
/// </param>
/// <param name="History">The conversation as it stood at the end (after any compaction).</param>
/// <param name="Steps">Model requests of the tool loop (LTP-001); extra summary calls are not steps.</param>
/// <param name="Usage">Usage of every call, summary and exhausted calls included.</param>
/// <param name="Cost">Priced usage (zero without a pricer).</param>
/// <param name="CommandsRun">run_command calls that ran (LTP-010 gap e).</param>
public sealed record AgentLoopResult(
    LoopOutcome Outcome,
    string? FinalText,
    IReadOnlyList<ChatMessage> History,
    int Steps,
    Usage Usage,
    UsdCost Cost,
    int CommandsRun);

/// <summary>Observable loop events, for logs, calibration and tests. Never model-facing.</summary>
public abstract record LoopEvent
{
    private protected LoopEvent()
    {
    }

    /// <summary>
    /// LTP-030: history changed before <paramref name="FirstChangedIndex"/> was the end, so the next
    /// request's prefix differs from the previous one from that message on. The only declared points.
    /// </summary>
    public sealed record PrefixChanged(int FirstChangedIndex, string Reason) : LoopEvent;

    /// <summary>LTP-023: micro-compaction applied.</summary>
    public sealed record Compacted(int Items, long RemovedTokens, long EstimateAfter) : LoopEvent;

    /// <summary>LTP-026: compaction would not pay (<paramref name="Reason"/> is <c>cost</c> or <c>session_ending</c>).</summary>
    public sealed record CompactionRefused(long RemovedTokens, long InvalidatedTokens, long Horizon, string Reason) : LoopEvent;

    /// <summary>LTP-028: count-based trim.</summary>
    public sealed record Trimmed(int Dropped) : LoopEvent;

    /// <summary>LTP-035/LTP-038: history replaced by a state snapshot.</summary>
    public sealed record Summarized(bool Reactive, long EstimateAfter) : LoopEvent;

    /// <summary>LTP-036: a summary failed; history unchanged. Reason: truncated, empty, larger, provider.</summary>
    public sealed record SummaryFailed(string Reason, bool BreakerOpen) : LoopEvent;

    /// <summary>LTP-031..LTP-033: a result was cut; <paramref name="StoredAt"/> is null when not stored.</summary>
    public sealed record Spilled(string CallId, int TotalBytes, int KeptBytes, string? StoredAt) : LoopEvent;

    /// <summary>LTP-014..LTP-018: a detector note rode on a result.</summary>
    public sealed record GuardNote(string CallId, string Kind) : LoopEvent;

    /// <summary>LTP-003 warning appended.</summary>
    public sealed record NearLimitWarned(int Remaining) : LoopEvent;

    /// <summary>LTP-021 reminder appended.</summary>
    public sealed record ReminderAdded(int Step) : LoopEvent;

    /// <summary>LTP-010: the final check found gaps and asked again.</summary>
    public sealed record FinalCheckGaps(IReadOnlyList<string> Gaps) : LoopEvent;

    /// <summary>LTP-011: the provider refused images; they are gone for the rest of the session.</summary>
    public sealed record ImagesRefused : LoopEvent;

    /// <summary>
    /// M3-22j: a tool call starts (before it runs), so a live view can say what the session is doing now. For
    /// <c>run_command</c>, <paramref name="Command"/> is the command line, redacted (never shown: the runner only compares it
    /// with the task's proof lines); null for every other tool. Logs skip it: the <see cref="ToolCalled"/> line follows.
    /// </summary>
    public sealed record ToolStarted(string CallId, string Tool, string? Command) : LoopEvent;

    /// <summary>
    /// M3-22b: one tool call and how it ended, for the session log. Every text is already redacted, then bounded
    /// (<see cref="LogTail"/>, LTP-077, DLV-048), so a consumer that prints the event leaks nothing.
    /// </summary>
    /// <param name="Arguments">A one-line summary of the arguments.</param>
    /// <param name="Outcome"><c>ok</c>, <c>denied</c> (the permission layer refused it, LTP-018) or <c>failed</c>.</param>
    /// <param name="Reason">For a denied or failed call, the first line of what the tool said.</param>
    /// <param name="Command">For a command that ran: its exit code, how it ended, its duration.</param>
    /// <param name="OutputTail">For a command: the end of what the model read (exit line, output).</param>
    public sealed record ToolCalled(string CallId, string Tool, string Arguments, string Outcome, string? Reason, long ElapsedMs,
        Tools.CommandFacts? Command, string? OutputTail) : LoopEvent
    {
        public const string Ok = "ok";
        public const string Denied = "denied";
        public const string Failed = "failed";

        /// <summary>For a denied call, the stable code of the denial when the tool gave one (<c>policy_denied</c>,
        /// <c>approval_denied</c>, <c>dangerous_command</c>...).</summary>
        public string? ReasonCode { get; init; }
    }
}

/// <summary>M3-22j: loop listeners chained.</summary>
public static class LoopEvents
{
    /// <summary>Both listeners, <paramref name="first"/> first; either may be null.</summary>
    public static Action<LoopEvent>? Both(Action<LoopEvent>? first, Action<LoopEvent>? second) =>
        first is null ? second : second is null ? first : e =>
        {
            first(e);
            second(e);
        };
}
