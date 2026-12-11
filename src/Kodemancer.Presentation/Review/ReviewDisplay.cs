using Kodemancer.Core.Delivery;
using Kodemancer.Core.Git.Worktrees;

namespace Kodemancer.Presentation.Review;

/// <summary>The tone of a line or badge: success (met, approved), error (turned down, a mismatch) or muted.</summary>
public enum ReviewTone
{
    Success,
    Error,
    Muted,
}

/// <summary>One "What was proven" item: the criterion, the evidence (muted, may be empty) and whether it was met.</summary>
public sealed record ProvenItem(string Text, string Evidence, bool Met)
{
    public string AutomationName => Evidence.Length == 0 ? Text : Text + ", " + Evidence;
}

/// <summary>One check line under the items (the tests, tested = reviewed).</summary>
public sealed record CheckLine(string Text, ReviewTone Tone);

/// <summary>One try on the timeline (details): "Try 2 · Normal · gpt-5", Approved, or (an earlier try) Replaced by the next try.</summary>
public sealed record AttemptRow(string Name, string Detail, string Result, ReviewTone Tone)
{
    public string AutomationName => Name + ", " + Detail + ", " + Result;
}

/// <summary>One finding in details: "F-01 · HIGH" and the reviewer's words.</summary>
public sealed record FindingRow(string Label, string Text);

/// <summary>One command the app ran (details): the command, exit code, duration and the output's tail.</summary>
public sealed record CommandRow(string Command, string Exit, string Duration, string Output, ReviewTone Tone)
{
    public string AutomationName => Command + ", " + Exit + (Duration.Length == 0 ? "" : ", " + Duration);
}

/// <summary>The page as drawn for one task (main/Review; details from frame 3).</summary>
public sealed record ReviewPage(
    string Crumb,
    string Title,
    string Badge,
    string Verdict,
    string VerdictBody,
    string Models,
    IReadOnlyList<AttemptRow> Attempts,
    IReadOnlyList<FindingRow> Fixed,
    IReadOnlyList<FindingRow> Notes,
    string DeliveredLine,
    string ProofBadge,
    IReadOnlyList<ProvenItem> Proven,
    IReadOnlyList<CheckLine> Checks,
    IReadOnlyList<CommandRow> Commands,
    string CommandsNote,
    string TestedCommit,
    string ReviewedCommit,
    string SameCommit,
    string Tries,
    string Cost, // empty when the spend could not be read: the cost is not shown
    bool Supervised,
    string? CopyableCommit)
{
    public bool HasFixed => Fixed.Count > 0;

    public bool HasNotes => Notes.Count > 0;
}

/// <summary>
/// M3-12: <see cref="ReviewFacts"/> to the words of the page. Pure, so the plain-words rule and each state are tested on Linux.
/// The verdict is composed from facts, never invented: the reviewer's own summary is not saved by the engine, so the page
/// quotes what is saved, the findings' words (a turned-down try's reason, a note that did not block).
/// </summary>
public static class ReviewDisplay
{
    public static ReviewPage Page(ReviewFacts facts, LabOf labs, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(labs);
        var attempts = facts.Attempts;
        var tries = Math.Max(1, attempts.Count);
        var byItself = facts.State.AcceptedSha is null || facts.State.AcceptedSha != facts.ReviewedSha;
        var badge = facts.Stage switch
        {
            ReviewStage.Delivered => byItself ? ReviewText.AddedByItself : ReviewText.AddedAfterYou,
            ReviewStage.WaitingForYou => ReviewText.WaitsForYou,
            ReviewStage.Approved => ReviewText.BeingAdded,
            _ => string.Empty,
        };
        var findings = facts.State.Findings;
        var resolved = findings.Where(f => f.Status == FindingStatus.Resolved).OrderBy(f => f.Severity).ToList();
        var notes = findings.Where(f => f.Status == FindingStatus.Observation).ToList();
        var builder = attempts.Count > 0 ? attempts[^1].Model : null;
        var reviewer = facts.ReviewerModel;
        var tested = facts.TestedSha;
        var reviewed = facts.ReviewedSha;
        return new ReviewPage(
            ReviewText.Crumb(facts.FeatureTitle, facts.TaskNumber, facts.TaskCount),
            facts.Title,
            badge,
            ReviewText.Verdict(tries),
            VerdictBody(tries, resolved, notes),
            ReviewText.Models(builder, builder is null ? null : labs(builder), reviewer, reviewer is null ? null : labs(reviewer)),
            Attempts(attempts, resolved.Count > 0),
            resolved.Select(Row).ToList(),
            notes.Select(Row).ToList(),
            facts.Commit is { } commit
                ? ReviewText.DeliveredLine(ShortSha(commit), WorktreeLayout.IntegrationBranch(facts.SpecId),
                    ReviewText.When((facts.Receipt?.CompletedAt ?? now).ToOffset(now.Offset), now), byItself)
                : string.Empty,
            facts.Stage switch
            {
                ReviewStage.Delivered => ReviewText.ProvenDelivered,
                ReviewStage.WaitingForYou => ReviewText.ProvenWaiting,
                _ => ReviewText.Proven,
            },
            facts.Criteria.Select(c => new ProvenItem(c.Text, c.Met ? c.Evidence ?? string.Empty : ReviewText.CheckedByHand, c.Met)).ToList(),
            Checks(facts, tested, reviewed),
            Commands(facts),
            facts.Receipt is null && facts.Stage != ReviewStage.Delivered ? ReviewText.ResultsAfterDelivery : string.Empty,
            tested is null ? string.Empty : ShortSha(tested),
            reviewed is null ? string.Empty : ShortSha(reviewed),
            tested is not null && tested == reviewed ? ReviewText.SameCommit : string.Empty,
            ReviewText.Tries(tries),
            facts.Usd is { } usd ? Shell.ShellText.Usd(usd) : string.Empty,
            facts.Stage == ReviewStage.WaitingForYou,
            facts.Commit ?? reviewed);
    }

    /// <summary>
    /// "The first try was turned down. The reviewer found: “…”" and the first note that did not block. "Turned down" only when
    /// a finding the reviewer raised was fixed (a rejection happened); an earlier try that failed its tests is not one.
    /// </summary>
    private static string VerdictBody(int tries, List<Finding> resolved, List<Finding> notes)
    {
        var parts = new List<string>();
        if (tries > 1 && resolved.Count > 0)
        {
            parts.Add(tries == 2 ? ReviewText.FirstTryTurnedDown : ReviewText.EarlierTriesTurnedDown);
            parts.Add(ReviewText.TheReviewerFound + " " + ReviewText.Quote(resolved[0].Description));
        }
        if (notes.Count > 0)
            parts.Add(ReviewText.Notes(notes.Count) + " " + ReviewText.Quote(notes[0].Description));
        return string.Join(' ', parts);
    }

    /// <summary>
    /// The state keeps no outcome per try (a try ends turned down by the reviewer, failed by its tests, or reopened by the
    /// person), so an earlier try says only what is certain: the next one replaced it. With two tries and a finding the
    /// reviewer raised that was fixed, the first one was turned down, as the verdict says.
    /// </summary>
    private static List<AttemptRow> Attempts(IReadOnlyList<AttemptRecord> attempts, bool reviewerFoundSomething) =>
        attempts.Select((a, i) => i == attempts.Count - 1 ? new AttemptRow(ReviewText.Try(a.Number), Detail(a), ReviewText.ApprovedWord, ReviewTone.Success)
            : attempts.Count == 2 && reviewerFoundSomething ? new AttemptRow(ReviewText.Try(a.Number), Detail(a), ReviewText.TurnedDownWord, ReviewTone.Error)
            : new AttemptRow(ReviewText.Try(a.Number), Detail(a), ReviewText.ReplacedWord, ReviewTone.Muted)).ToList();

    private static List<CheckLine> Checks(ReviewFacts facts, string? tested, string? reviewed)
    {
        var lines = new List<CheckLine>();
        if (facts.Receipt is { } receipt)
        {
            var failed = receipt.ProofRuns.Count(r => r.TimedOut || r.ExitCode != 0);
            lines.Add(failed == 0 ? new CheckLine(ReviewText.ChecksPassed(receipt.ProofRuns.Count), ReviewTone.Success)
                : new CheckLine(ReviewText.ChecksFailed(failed, receipt.ProofRuns.Count), ReviewTone.Error));
        }
        else if (facts.Stage == ReviewStage.Delivered)
            lines.Add(new CheckLine(facts.ReceiptProblem is null ? ReviewText.NoReceipt : ReviewText.ReceiptUnreadable, ReviewTone.Muted));
        else if (tested is not null)
            lines.Add(new CheckLine(ReviewText.TestsPassedNoCount, ReviewTone.Success)); // review is reached only on a green proof
        if (tested is not null && reviewed is not null)
            lines.Add(tested == reviewed ? new CheckLine(ReviewText.SameCode, ReviewTone.Success) : new CheckLine(ReviewText.DifferentCode, ReviewTone.Error));
        return lines;
    }

    private static List<CommandRow> Commands(ReviewFacts facts) => facts.Receipt is { } receipt
        ? receipt.ProofRuns.Select(r => new CommandRow("$ " + r.Command, ReviewText.Exit(r.ExitCode, r.TimedOut), ReviewText.Duration(r.DurationMs),
            r.OutputTail.Length == 0 ? ReviewText.NoOutput : r.OutputTail.TrimEnd(), r.TimedOut || r.ExitCode != 0 ? ReviewTone.Error : ReviewTone.Success)).ToList()
        : facts.Proof.Select(p => new CommandRow("$ " + p, string.Empty, string.Empty, string.Empty, ReviewTone.Muted)).ToList();

    private static string Detail(AttemptRecord a) =>
        string.Join(" · ", new[] { Settings.ModelsText.TierName(Core.Delivery.Runner.TierPolicy.ModelTier(a.Tier)), a.Model }.OfType<string>());

    private static FindingRow Row(Finding f) => new(f.Id + " · " + f.Severity.ToString().ToUpperInvariant(), f.Description);

    public static string ShortSha(string sha) => sha.Length > 7 ? sha[..7] : sha;
}
