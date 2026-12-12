using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Models;
using Kodemancer.Core.Git;
using Kodemancer.Hosting.Delivery;
using Kodemancer.Presentation.Board;

namespace Kodemancer.Presentation.Finish;

/// <summary>
/// M3-13: reads one feature's <see cref="FinishFacts"/> through the Core and Hosting readers. Delivered comes from the
/// integration commit (principle 3, DLV-001), as on the Board; the final verification and the hand-off from the state the
/// engine saved; spend from the spend log (null when it cannot be read). Called off the UI thread; every failure is a coded
/// result, never an exception.
/// </summary>
public static class FinishReader
{
    public static Result<FinishFacts, PresentationError> Read(string root, string specId, RunCap cap, IProcessProbe? probe = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        ArgumentNullException.ThrowIfNull(cap);
        if (!DeliveryIds.IsValid(specId))
            return new PresentationError(FinishCodes.FeatureUnreadable, $"invalid feature id '{specId}'");
        var opened = GitRepository.Open(Path.GetFullPath(root));
        if (!opened.TryGetValue(out var git))
            return new PresentationError(PresentationCodes.NotAGitRepository, opened.Error.ToString());
        using (git)
        {
            try
            {
                return ReadFacts(git, new DeliveryPaths(Path.GetFullPath(root)), specId, cap, probe ?? new SystemProcessProbe());
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new PresentationError(DeliveryCodes.IoError, ex.Message);
            }
        }
    }

    private static Result<FinishFacts, PresentationError> ReadFacts(GitRepository git, DeliveryPaths paths, string specId, RunCap cap, IProcessProbe probe)
    {
        var folder = SpecFolder.Load(paths, specId);
        if (!folder.TryGetValue(out var f))
            return new PresentationError(FinishCodes.FeatureUnreadable, folder.Error.ToString());
        var loaded = new StateStore(paths).Load(specId);
        if (!loaded.TryGetValue(out var snapshot))
            return new PresentationError(FinishCodes.FeatureUnreadable, loaded.Error.ToString());
        var state = snapshot.State ?? new SpecState { SpecId = specId, Status = f.Spec.Status };
        var docs = f.Tasks.Tasks.ToList();
        var fix = state.Final?.Fix;
        // A proposed fix task is not in the feature yet: it joins once confirmed (its state entry is added then, M2-18).
        var fixInFeature = fix is not null && state.Tasks.Any(t => t.TaskId == fix.Id) && docs.All(d => d.Id != fix.Id);
        // M3-33: the automatic fix came before any fix the person approved, so it is listed before their tasks.
        var planned = state.Fixes.SelectMany(r => r.TaskIds).ToHashSet(StringComparer.Ordinal);
        if (fixInFeature)
            docs.Insert(docs.FindIndex(d => planned.Contains(d.Id)) is var at and >= 0 ? at : docs.Count, fix!.ToDocument());
        var problems = new List<SpecProblem>();
        var commits = LaneProjection.Commits(git, specId, docs.Select(d => d.Id).ToList(), problems);
        if (problems.Count > 0)
            return new PresentationError(problems[0].Code, problems[0].Detail);
        var spend = SpendLog.Read(paths.SpendFile(specId));
        var summary = spend.IsSuccess ? spend.Value : null;
        var tasks = docs.Select((d, i) =>
        {
            var t = state.Tasks.FirstOrDefault(s => s.TaskId == d.Id) ?? new TaskState { TaskId = d.Id };
            var isFix = fixInFeature && d.Id == fix!.Id;
            return new FinishTask(d.Id, isFix ? FinishText.FixTaskTitle : d.Title, i + 1, t.Status, commits.GetValueOrDefault(d.Id), summary?.ForTask(d.Id).Usd, t.AttemptLog.Count, isFix,
                d.Proof, t.AttemptLog.Select(a => a.Model).OfType<string>().Distinct(StringComparer.Ordinal).ToList()) { ProofName = d.ProofName };
        }).ToList();
        var consent = AutonomyConsents.Covering(paths, specId);
        var retried = state.Tasks.Where(t => t.AttemptLog.Count > 1).ToList();
        return new FinishFacts(specId, f.Spec.Title, state.Status, tasks, f.Spec.GlobalCriteria,
            docs.SelectMany(d => d.Proof).Distinct(StringComparer.Ordinal).ToList(), // the final verification's own list (DLV-095)
            state.Final, state.Handoff, state.BaseBranch, summary?.Spec.Usd, AutonomyConsents.EffectiveCap(cap.Usd, consent),
            LaneProjection.Unpriced(paths, specId, summary), state.Approval?.ApprovedAt, RunLock.IsLive(paths.LockFile(specId), probe), consent is not null)
        {
            Observations = state.Tasks.SelectMany(t => t.Findings).Where(x => x.Status == FindingStatus.Observation).Select(x => x.Description).ToList(),
            ReviewerModel = state.Tasks.Select(t => t.ReviewerModel).LastOrDefault(m => !string.IsNullOrEmpty(m)),
            Retried = retried.Count,
            BaseSha = state.BaseSha,
            RetriedAt = retried.Select(t => (DateTimeOffset?)t.AttemptLog[1].StartedAt).Min(),
            Fixes = state.Fixes,
            SameFile = state.SameFile is { } q ? SameFileQuestion.Read(git, q.RunIn ?? git.WorkingDirectory ?? Path.GetDirectoryName(paths.Root)!, q) : null,
            // Every delivery's backups (an ignored file replaced without a question is offered too: review F-02).
            Backups = new FileBackups(paths, specId).List() is { IsSuccess: true } listed ? listed.Value : [],
        };
    }
}
