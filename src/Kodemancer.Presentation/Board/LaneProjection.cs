using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Git;
using Kodemancer.Core.Git.Worktrees;
using Kodemancer.Hosting.Delivery;
using DTS = Kodemancer.Core.Delivery.DeliveryTaskStatus;

namespace Kodemancer.Presentation.Board;

/// <summary>
/// M3-04: the active feature's lane from its spec folder (task files, through <see cref="SpecFolder"/>), its state, its
/// spend log and Git. Delivered is the integration commit on <c>kodemancer/&lt;spec&gt;</c> (principle 3, DLV-001), found by
/// <see cref="GitHistory.FindIntegrationCommit"/>; the state's DONE is never trusted on its own.
/// </summary>
internal static class LaneProjection
{
    public static LaneView Build(GitRepository git, DeliveryPaths paths, SpecFolder folder, SpecState state, bool running, RunCap runCap)
    {
        var problems = new List<SpecProblem>();
        var specId = folder.SpecId;
        problems.AddRange(folder.Tasks.Problems.Select(p => new SpecProblem(specId, p.FileName, p.Error.Code, p.Error.Detail)));

        var spend = SpendLog.Read(paths.SpendFile(specId));
        if (!spend.IsSuccess)
            problems.Add(new SpecProblem(specId, paths.SpendFile(specId), spend.Error.Code, spend.Error.Detail));
        var summary = spend.IsSuccess ? spend.Value : new SpendSummary(new Dictionary<string, SpendTotals>(), SpendTotals.Zero, 0);

        var docs = folder.Tasks.Tasks.ToList();
        if (state.Final?.Fix is { } fix && docs.All(d => d.Id != fix.Id))
            docs.Add(fix.ToDocument());
        var known = docs.Select(d => d.Id).ToHashSet(StringComparer.Ordinal);
        problems.AddRange(state.Tasks.Where(t => !known.Contains(t.TaskId))
            .Select(t => new SpecProblem(specId, null, PresentationCodes.UnknownTask, $"the state names task '{t.TaskId}', which has no task file")));

        var commits = Commits(git, specId, docs.Select(d => d.Id).ToList(), problems);
        var numbers = docs.Select((d, i) => (d.Id, Number: i + 1)).ToDictionary(x => x.Id, x => x.Number, StringComparer.Ordinal);
        var cards = docs.Select(d => Card(d, state.Tasks.FirstOrDefault(t => t.TaskId == d.Id), commits.GetValueOrDefault(d.Id), summary, problems, specId)
                with
                {
                    // M3-22d: the plan's numbering and order, the proof's name, as the plan pane shows them
                    Number = numbers[d.Id],
                    After = d.DependsOn.Select(id => numbers.GetValueOrDefault(id)).Where(n => n > 0).ToList(),
                    LogFolder = Path.Combine(paths.Root, "logs", specId, d.Id), // M3-22j: the flyout's "Open the log"
                })
            .ToList();
        var delivered = cards.Count(c => c.Column == BoardColumn.Delivered);
        var usd = summary.Spec.Usd;
        var consent = AutonomyConsents.Covering(paths, specId); // M3-15: the feature's own or the project's (review F-04)
        var cap = AutonomyConsents.EffectiveCap(runCap.Usd, consent); // review F-02: the limit the run will use
        var spendView = new SpendView(usd, cap, cap is > 0m ? (double)(usd / cap.Value) : null,
            summary.Spec.InputTokens + summary.Spec.OutputTokens, summary.SkippedLines)
        { RunCapUsd = runCap.Usd, RunCapFromSettings = runCap.FromSettings };
        var tokens = SpendOverlay.Tokens(summary);
        return new LaneView(specId, folder.Spec.Title, state.Status, ProjectGate.Activity(state, running), cards, delivered, cards.Count,
            Line(cards, state, running), spendView, tokens, problems)
        {
            Consent = consent, // M3-24/M3-15: the covering consent; the run path follows the same one (review F-04)
            Unpriced = SpendOverlay.Unpriced(PriceLog.Read(paths.PriceFile(specId)), summary.Bindings), // M3-09
            // M3-13: every planned task is on the feature's branch, so the final check is due, running or saved. Review F-05: never
            // for a plan with no overall goals (the engine skips the check) or a feature that finished without one.
            AtFinalCheck = folder.Spec.GlobalCriteria.Count > 0 && !(state.Status == SpecStatus.Completed && state.Final is null)
                && folder.Tasks.Tasks.Count > 0 && folder.Tasks.Tasks.All(d => commits.GetValueOrDefault(d.Id) is not null),
            // M3-22h: the check passed and the hand-off has not run yet ("Adding to your project").
            FinalPassed = state.Final?.Status == FinalVerificationStatus.Passed && state.Handoff is null,
        };
    }

    /// <summary>M3-13: the models that spent on the feature with no price found (M3-09's rule, the one the CLI's report uses too).</summary>
    public static IReadOnlyList<UnpricedModel> Unpriced(DeliveryPaths paths, string specId, SpendSummary? spend) =>
        SpendOverlay.Unpriced(PriceLog.Read(paths.PriceFile(specId)), spend?.Bindings ?? new HashSet<(string Connection, string Model)>());

    private static TaskCard Card(TaskDocument doc, TaskState? task, string? commit, SpendSummary spend, List<SpecProblem> problems, string specId)
    {
        task ??= new TaskState { TaskId = doc.Id };
        // M3-37 (F-02): an acceptance wait Supervised left behind waits for no one; the next run integrates it, so it reads as approved.
        if (LegacyWaits.IsOldAcceptance(task))
            task = task with { Status = DTS.Approved, ResumeStatus = null, NeedsYou = [] };
        if (task.Status == DTS.Done && commit is null)
            problems.Add(new SpecProblem(specId, null, PresentationCodes.DoneWithoutCommit,
                $"{doc.Id} is DONE on disk but its integration commit is not on the spec's branch"));
        var (column, badge) = BoardMapping.Place(task.Status, task.Phase, task.ResumeStatus, commit is not null);
        var last = task.AttemptLog.Count > 0 ? task.AttemptLog[^1] : null;
        return new TaskCard(doc.Id, doc.Title, column, badge, task.Status, task.Phase, last?.Number ?? 0, task.Attempts, last?.Tier ?? doc.Tier,
            last?.Model, spend.ForTask(doc.Id).Usd, commit,
            task.Status == DTS.NeedsYou && task.NeedsYou.Count > 0 ? task.NeedsYou[^1].Kind : null,
            task.Status == DTS.Blocked ? task.Block?.Code : null)
        {
            DecidedAlone = task.DecidedAlone.Count, // M3-24: the card's "Decided alone · N" chip
            Decisions = task.DecidedAlone,
            ProofName = doc.ProofName,
            FirstProof = doc.Proof.Count > 0 ? doc.Proof[0] : null,
            Setup = doc.Setup,
            LastSetup = task.LastSetup,
            ModelName = last?.ModelName, // M3-22j
            Effort = last?.Effort,
            AttemptStartedAt = last?.StartedAt,
        };
    }

    /// <summary>Each task's integration commit; an absent integration branch means none yet (a queued or new spec), not an error.</summary>
    internal static Dictionary<string, string?> Commits(GitRepository git, string specId, IReadOnlyList<string> taskIds, List<SpecProblem> problems)
    {
        var found = new Dictionary<string, string?>(StringComparer.Ordinal);
        var baseRef = "refs/heads/" + WorktreeLayout.IntegrationBranch(specId);
        var tip = GitRefs.Tip(git, baseRef);
        if (!tip.IsSuccess)
        {
            problems.Add(new SpecProblem(specId, null, PresentationCodes.GitUnreadable, tip.Error.ToString()));
            return found;
        }
        if (tip.Value is null)
            return found;
        foreach (var id in taskIds)
        {
            var commit = GitHistory.FindIntegrationCommit(git, baseRef, specId, id);
            if (!commit.IsSuccess)
            {
                problems.Add(new SpecProblem(specId, null, PresentationCodes.GitUnreadable, commit.Error.ToString()));
                return [];
            }
            found[id] = commit.Value;
        }
        return found;
    }

    /// <summary>
    /// Running: the run lock is live, on the first task in flight that is not waiting for the human (only that task waits,
    /// BLUEPRINT §4.1), else the first open one. Otherwise a BLOCKED task, then a NEEDS_YOU one, then the first started task
    /// (stopped, resumable); null when none has started. A command approval waiting in the broker is live only, not on
    /// disk (a parked approval is saved when the run ends): M3-10 adds it from the broker's events.
    /// </summary>
    private static RunningLine? Line(IReadOnlyList<TaskCard> cards, SpecState state, bool running)
    {
        var open = cards.Where(c => c.Column != BoardColumn.Delivered && c.Status != DTS.Todo).ToList();
        var (kind, card) = running ? (RunningKind.Running, open.FirstOrDefault(c => c.Badge == CardBadge.None) ?? open.FirstOrDefault())
            : open.FirstOrDefault(c => c.Status == DTS.Blocked) is { } blocked ? (RunningKind.Blocked, blocked)
            : open.FirstOrDefault(c => c.Status == DTS.NeedsYou) is { } waiting ? (RunningKind.WaitingForYou, waiting)
            : (RunningKind.Stopped, open.FirstOrDefault());
        if (card is null)
            return running ? new RunningLine(RunningKind.Running, null, 0, null, null, null)
                : null; // M3-37 (F-02): a proposed final fix waits for no one either; the next run confirms it (Stopped, Continue)
        return new RunningLine(kind, card.TaskId, card.Attempt, card.Tier, card.Model, card.Phase);
    }
}
