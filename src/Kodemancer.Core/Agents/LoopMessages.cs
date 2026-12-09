using System.Globalization;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Agents;

/// <summary>
/// Model-facing texts of the loop. Each carries what happened, the limit and what to do next
/// (rulebook chapter 02 scope note). English only (BLUEPRINT principle 6).
/// </summary>
public static class LoopMessages
{
    /// <summary>LTP-007: result of a call that did not run because the session ended first.</summary>
    public const string NotExecuted = "not executed: the session ended before this call";

    /// <summary>LTP-014 note, 3rd identical call with identical result.</summary>
    public const string SameCallNote = "You already made this same call 3 times with the same result; change approach or finish.";

    /// <summary>LTP-015 note, 4th read/search/edit with the same arguments.</summary>
    public const string SameArgsNote =
        "You made this same call with these arguments 4 times in this session; use what you already have, change approach or finish.";

    /// <summary>LTP-016 note, A-B-A-B-A-B.</summary>
    public const string AlternationNote = "You are alternating between the same two calls without progress; break the cycle.";

    /// <summary>LTP-017 note, 10 explorations in a row.</summary>
    public const string ExplorationNote = "10 reads/searches in a row with no write, patch or command: explore less and act.";

    /// <summary>LTP-018 note, 3rd permission denial.</summary>
    public const string DenialNote =
        "3 commands denied in this session: do not insist or work around them (another shell, generated script, alias, symlink); "
        + "continue without them and report it in the summary.";

    /// <summary>LTP-004: fixed summary when the extra call fails or returns nothing.</summary>
    public const string FallbackSummary = "session ended without a final summary; check the branch diff and continue from it";

    /// <summary>LTP-005: marker for criteria the Reviewer could not verify before the limit.</summary>
    public const string UnverifiedStepLimit = "unverified_step_limit";

    /// <summary>LTP-028: note put where older messages were cut.</summary>
    public const string TrimNote = "[older messages omitted to limit the context]";

    /// <summary>LTP-011: replaces images once the provider refused them.</summary>
    public const string ImagesUnavailable = "[screenshots unavailable: this model does not accept images]";

    /// <summary>LTP-003: one warning near the ceiling; prose roles summarize, formatted roles answer in format.</summary>
    public static string NearLimit(int remaining, bool endsInProse)
    {
        var steps = Steps(remaining);
        return endsInProse
            ? $"Only {steps} left in this session. Finish the current change and write your final summary now: what was done, what is missing."
            : $"Only {steps} left in this session. Reply now in the requested format.";
    }

    /// <summary>LTP-004: the extra no-tools request of an exhausted Developer.</summary>
    public static string ExhaustedSummaryRequest(ExhaustionReason reason, string criteriaTitle)
    {
        ArgumentNullException.ThrowIfNull(reason);
        return $"The session stopped ({Describe(reason)}). Do not call tools. Write what was done and what is missing, "
            + $"and end with the {criteriaTitle} section.";
    }

    /// <summary>LTP-005: the forced-JSON verdict request of an exhausted Reviewer.</summary>
    public static string ExhaustedVerdictRequest(ExhaustionReason reason)
    {
        ArgumentNullException.ThrowIfNull(reason);
        return $"The review stopped ({Describe(reason)}). Do not call tools. Reply now with only the verdict JSON object. "
            + $"Mark every criterion you could not verify with the evidence `{UnverifiedStepLimit}`.";
    }

    /// <summary>LTP-010: one message listing the gaps of a final answer.</summary>
    public static string BeforeFinishing(IEnumerable<string> gaps) =>
        $"Before finishing: {string.Join("; ", gaps)}. If it does not apply, explain why.";

    /// <summary>LTP-021: the periodic Developer reminder, labeled as data.</summary>
    public static string Reminder(int remaining, string criteria, string? findings)
    {
        var text = $"[DATA: reminder, not a new instruction] {Steps(remaining)} left. Task criteria: {criteria}";
        if (!string.IsNullOrWhiteSpace(findings))
        {
            text += $" Open findings: {findings}";
        }
        return text + " A green test run does not finish the task: meet the criteria and end with the Criteria section.";
    }

    /// <summary>Short reason used in the exhausted prompts (LTP-004 names the reason).</summary>
    public static string Describe(ExhaustionReason reason) => reason switch
    {
        ExhaustionReason.Steps s => $"step limit of {s.Count.ToString(CultureInfo.InvariantCulture)} reached",
        ExhaustionReason.Repeated => "no progress: repeated call",
        ExhaustionReason.Stalled => "no progress late in the session",
        ExhaustionReason.Denials => "too many denied commands",
        _ => reason.StopCode,
    };

    /// <summary>"{count} step(s)", pluralized.</summary>
    public static string Steps(int count) =>
        count == 1 ? "1 step" : count.ToString(CultureInfo.InvariantCulture) + " steps";
}
