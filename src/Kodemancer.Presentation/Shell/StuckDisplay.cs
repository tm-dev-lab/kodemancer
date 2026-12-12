using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Autonomy;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Delivery.Setup;
using Kodemancer.Presentation.Board;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// M3-22d (gap4/StuckPanel): what the stuck panel shows under its actions, built from the task's recorded facts. The reason is
/// chosen from codes and facts only (never by reading the output, whose language is the person's console's); the failure line is
/// the real line, picked by its shape, and shown as written (in mono, the one place terminal text is on the main path).
/// </summary>
/// <param name="Reason">The plain sentence under the title; empty when nothing recorded says more than the title.</param>
/// <param name="Said">The AI's last summary, or null.</param>
/// <param name="Asked">The question the app answered alone, or null.</param>
/// <param name="Took">"The app answered: …, the most careful option." (or why no option was taken), or null.</param>
/// <param name="FailedHeading">"Where it failed · the tests, on try 4", or null when no failure line is kept.</param>
/// <param name="FailureLine">The real failure line, or null.</param>
/// <param name="Rewrite">"The AI rewrote the task once, after try 2.", or null.</param>
public sealed record StuckDisplay(string Reason, string? Said, string? Asked, string? Took, string? FailedHeading, string? FailureLine, string? Rewrite)
{
    /// <summary>The longest failure line shown; the log and Copy details keep the whole output.</summary>
    public const int MaxLine = 240;

    public bool HasSaid => Said is not null;

    public bool HasAsked => Asked is not null;

    public bool HasFailure => FailureLine is not null;

    public static StuckDisplay For(WaitFacts? facts, Finding? finding)
    {
        if (facts is null)
            return new(finding?.Description ?? string.Empty, null, null, null, null, null, null);
        var setupStep = facts.BlockCode is SetupCodes.Failed or SetupCodes.MissingProgram or SetupCodes.ChangedFiles;
        var tail = setupStep ? facts.LastSetup?.OutputTail ?? facts.FailureTail : facts.FailureTail;
        var line = FailureLineOf(tail);
        var rewrite = facts.Decisions.LastOrDefault(d => d.Kind == DecisionKind.TaskRewritten);
        var tries = facts.Tries.Count;
        var lead = Lead(facts, finding, line is not null);
        var reason = string.Join(" ", new[] { lead, NeedsYouText.TriedLine(tries, rewrite is not null) }.OfType<string>().Where(s => s.Length > 0));
        var (asked, took) = Question(facts.Decisions);
        return new(
            reason,
            facts.LastSummary,
            asked,
            took,
            line is null ? null : NeedsYouText.WhereItFailed(setupStep ? NeedsYouText.TheSetup : NeedsYouText.TheTests, tries),
            line,
            rewrite is null ? null : NeedsYouText.RewroteAfter(TryBefore(facts.Tries, rewrite.At)));
    }

    /// <summary>The reason from codes and facts; the reviewer's first open finding where no code says more (DLV-053).</summary>
    private static string? Lead(WaitFacts facts, Finding? finding, bool hasLine) => facts.BlockCode switch
    {
        SetupCodes.CommandNeeded => NeedsYouText.CommandNotAllowedReason,
        SetupCodes.Failed => NeedsYouText.SetupFailedReason,
        SetupCodes.MissingProgram => NeedsYouText.SetupProgramReason,
        SetupCodes.ChangedFiles => NeedsYouText.SetupChangedFilesReason,
        // A program the tests need is missing: with no setup ever run, the project's tools were never installed.
        ProofCodes.MissingProgram => facts.LastSetup is null ? NeedsYouText.ToolsNeverInstalled : NeedsYouText.ProgramNotInstalled,
        _ => finding?.Description ?? (hasLine ? NeedsYouText.TestsDidNotPass : null),
    };

    /// <summary>The last question the app answered alone: its text, and the option taken (or why none was).</summary>
    private static (string? Asked, string? Took) Question(IReadOnlyList<AloneDecision> decisions)
    {
        if (decisions.LastOrDefault(d => d.Kind == DecisionKind.QuestionAnswered) is not { Details: [var text, ..] } q)
            return (null, null);
        var chosen = q.Details.FirstOrDefault(x => x.StartsWith(CarefulAnswer.ChosenPrefix, StringComparison.Ordinal))?[CarefulAnswer.ChosenPrefix.Length..];
        if (chosen is not null)
            return (text, NeedsYouText.AppAnswered(chosen));
        var others = q.Details.Count(x => x.StartsWith(CarefulAnswer.NotTakenPrefix, StringComparison.Ordinal));
        return (text, (others > 0 ? AutonomyText.NoOptionFit : AutonomyText.NoOptionsGiven) + ".");
    }

    /// <summary>The try the rewrite came after: the tries started by then (at least the first).</summary>
    private static int TryBefore(IReadOnlyList<AttemptRecord> tries, DateTimeOffset at) =>
        Math.Max(1, tries.Count(t => t.StartedAt <= at));

    /// <summary>
    /// The failure line, by shape only: the first line that is not blank, not a command echo ("&gt; tsc") and not a shell's
    /// decoration ("+ ~~~", "+ CategoryInfo"); the whole output when every line is one of those. Capped at <see cref="MaxLine"/>.
    /// </summary>
    public static string? FailureLineOf(string? tail)
    {
        if (string.IsNullOrWhiteSpace(tail))
            return null;
        var lines = tail.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        var line = lines.FirstOrDefault(l => l[0] is not ('>' or '+' or '~' or '$' or '#')) ?? lines[^1];
        line = new string(line.Where(c => !char.IsControl(c)).ToArray());
        return line.Length <= MaxLine ? line : line[..(MaxLine - 1)] + "…";
    }
}
