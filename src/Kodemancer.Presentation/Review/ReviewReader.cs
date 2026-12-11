using Kodemancer.Core.Catalog;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Review;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Git;
using Kodemancer.Core.Git.Worktrees;
using Kodemancer.Core.Models;
using Kodemancer.Hosting.Delivery;
using Kodemancer.Presentation.Board;
using DTS = Kodemancer.Core.Delivery.DeliveryTaskStatus;

namespace Kodemancer.Presentation.Review;

/// <summary>Stable codes of the Review page's coded errors (shown behind "Show details", never in the sentence).</summary>
public static class ReviewCodes
{
    /// <summary>Git could not read the change (gap2/StatesA: "The changes could not be shown").</summary>
    public const string GitFailed = "git_failed";

    /// <summary>The task's spec, task file or state could not be read.</summary>
    public const string TaskUnreadable = "task_unreadable";

    /// <summary>The receipt committed with the task could not be read (the rest of the page still shows).</summary>
    public const string ReceiptUnreadable = "receipt_unreadable";
}

/// <summary>
/// M3-12: reads one task for the Review page (<see cref="ReviewFacts"/>) and its diff (<see cref="DiffSet"/>), separately, so a
/// diff Git cannot read leaves the verdict and the proof on screen (gap2/StatesA). Delivered comes from the integration commit
/// (principle 3, DLV-001), and the receipt from that commit's tree, never from the working folder. Called off the UI thread;
/// every failure is a coded result, never an exception.
/// </summary>
public static class ReviewReader
{
    /// <summary>The receipt's path inside the integration commit (M2-13).</summary>
    public static string ReceiptPath(string specId, string taskId) => $"{DeliveryPaths.FolderName}/specs/{specId}/receipts/{taskId}.json";

    /// <summary>What the Review page opens on: a task waiting for the person's acceptance, else the last delivered one; null when none.</summary>
    public static ReviewTarget? Pick(ProjectSnapshot? snapshot)
    {
        if (snapshot?.Active is not { } lane)
            return null;
        var card = lane.Cards.FirstOrDefault(c => c.WaitingFor == NeedsYouKind.Acceptance)
                   ?? lane.Cards.LastOrDefault(c => c.Column == BoardColumn.Delivered);
        return card is null ? null : new ReviewTarget(lane.SpecId, card.TaskId);
    }

    /// <summary>A card the Review page has something for: delivered, approved, or waiting for the person's acceptance.</summary>
    public static bool IsReviewable(TaskCard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        return card.Column == BoardColumn.Delivered || card.WaitingFor == NeedsYouKind.Acceptance || card.Status is DTS.Approved or DTS.Integrating;
    }

    public static Result<ReviewFacts, PresentationError> Read(string root, ReviewTarget target)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        ArgumentNullException.ThrowIfNull(target);
        if (!DeliveryIds.IsValid(target.SpecId) || !DeliveryIds.IsValid(target.TaskId))
            return new PresentationError(ReviewCodes.TaskUnreadable, $"invalid ids '{target.SpecId}' / '{target.TaskId}'");
        try
        {
            return ReadFacts(Path.GetFullPath(root), target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new PresentationError(DeliveryCodes.IoError, ex.Message);
        }
    }

    private static Result<ReviewFacts, PresentationError> ReadFacts(string root, ReviewTarget target)
    {
        var paths = new DeliveryPaths(root);
        var (spec, taskId) = (target.SpecId, target.TaskId);
        var folder = SpecFolder.Load(paths, spec);
        if (!folder.TryGetValue(out var f))
            return new PresentationError(ReviewCodes.TaskUnreadable, folder.Error.ToString());
        var stateRead = new StateStore(paths).Load(spec);
        if (!stateRead.TryGetValue(out var snapshot))
            return new PresentationError(ReviewCodes.TaskUnreadable, stateRead.Error.ToString());
        var docs = f.Tasks.Tasks.ToList();
        if (snapshot.State?.Final?.Fix is { } fix && docs.All(d => d.Id != fix.Id))
            docs.Add(fix.ToDocument());
        var index = docs.FindIndex(d => d.Id == taskId);
        if (index < 0)
            return new PresentationError(ReviewCodes.TaskUnreadable, $"spec {spec} has no task {taskId}");
        var doc = docs[index];
        var task = snapshot.State?.Tasks.FirstOrDefault(t => t.TaskId == taskId) ?? new TaskState { TaskId = taskId };

        var opened = GitRepository.Open(root);
        if (!opened.TryGetValue(out var git))
            return new PresentationError(ReviewCodes.GitFailed, opened.Error.ToString());
        using (git)
        {
            var branch = "refs/heads/" + WorktreeLayout.IntegrationBranch(spec);
            var tip = GitRefs.Tip(git, branch);
            if (!tip.IsSuccess)
                return new PresentationError(ReviewCodes.GitFailed, tip.Error.ToString());
            string? commit = null;
            if (tip.Value is not null)
            {
                var found = GitHistory.FindIntegrationCommit(git, branch, spec, taskId);
                if (!found.TryGetValue(out commit))
                    return new PresentationError(ReviewCodes.GitFailed, found.Error.ToString());
            }
            var stage = commit is not null ? ReviewStage.Delivered
                : task is { Status: DTS.NeedsYou, ResumeStatus: DTS.Approved, NeedsYou: [.., { Kind: NeedsYouKind.Acceptance }] } ? ReviewStage.WaitingForYou
                : task.ReviewedSha is not null && task.Status is DTS.Approved or DTS.Integrating or DTS.NeedsYou ? ReviewStage.Approved
                : ReviewStage.NotReviewed;
            var (receipt, receiptProblem) = commit is null ? (null, null) : ReadReceipt(git, commit, spec, taskId);
            var (diffBase, diffHead) = stage switch
            {
                ReviewStage.Delivered => (null, commit), // its parent is read with the diff, so a failure there is the diff's
                ReviewStage.NotReviewed => (null, null),
                _ => (tip.Value ?? task.BaseSha, task.ReviewedSha),
            };
            // A spend log that cannot be read leaves the cost unknown (null, not shown), never a false $0.00.
            var spend = SpendLog.Read(paths.SpendFile(spec));
            var options = stage == ReviewStage.WaitingForYou ? Unblock.OptionsFor(task, doc.Tier) : [];
            return new ReviewFacts(spec, f.Spec.Title, taskId, doc.Title, index + 1, docs.Count, stage, task, commit, receipt,
                receipt?.Criteria ?? Criteria(doc, task), receipt is { Proof.Count: > 0 } r ? r.Proof : doc.Proof,
                spend.TryGetValue(out var s) ? s.ForTask(taskId).Usd : null, options, diffBase, diffHead)
            {
                ReceiptProblem = receiptProblem,
            };
        }
    }

    /// <summary>
    /// The diff of the task's work: the integration commit against its parent, or (before delivery) the reviewed SHA against
    /// the feature's branch (three-dot, so only the task's own change). The receipt file is not the work and is left out.
    /// The parent is read here, so a Git failure on it is "The changes could not be shown" (and Try again reads it again).
    /// </summary>
    public static Result<DiffSet, PresentationError> ReadDiff(string root, ReviewFacts facts)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        ArgumentNullException.ThrowIfNull(facts);
        if (facts.DiffHead is not { } to || (facts.DiffBase is null && !facts.IsDelivered))
            return DiffSet.Empty;
        try
        {
            var opened = GitRepository.Open(Path.GetFullPath(root));
            if (!opened.TryGetValue(out var git))
                return new PresentationError(ReviewCodes.GitFailed, opened.Error.ToString());
            using (git)
            {
                var from = facts.DiffBase;
                if (from is null)
                {
                    var parent = GitTreeReader.Parent(git, to);
                    if (!parent.TryGetValue(out from))
                        return new PresentationError(ReviewCodes.GitFailed, parent.Error.ToString());
                    if (from is null)
                        return DiffSet.Empty; // a root commit (never an integration commit): nothing to compare with
                }
                var diff = GitTreeReader.ThreeDotDiff(git, from, to);
                if (!diff.TryGetValue(out var files))
                    return new PresentationError(ReviewCodes.GitFailed, diff.Error.ToString());
                var receipt = ReceiptPath(facts.SpecId, facts.TaskId);
                return DiffBuilder.Build(files, path => path == receipt);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OutOfMemoryException)
        {
            return new PresentationError(ReviewCodes.GitFailed, ex.Message);
        }
    }

    /// <summary>
    /// Open in editor: whether the file in the project folder is the version the diff shows (until the feature is handed to
    /// the user's branch, the delivered work lives only on its own branch). Line endings are ignored (Git may convert them).
    /// The value is the validated full path to open (inside the folder: its root plus a separator), or null when the folder
    /// does not hold that version; a coded error when it could not be checked (Git or the disk failed).
    /// </summary>
    public static Result<string?, PresentationError> InProjectFolder(string root, string commit, string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        ArgumentNullException.ThrowIfNull(path);
        try
        {
            if (Contained(root, path) is not { } full || !File.Exists(full))
                return Result.Ok<string?, PresentationError>(null);
            var opened = GitRepository.Open(Path.GetFullPath(root));
            if (!opened.TryGetValue(out var git))
                return new PresentationError(ReviewCodes.GitFailed, opened.Error.ToString());
            using (git)
            {
                var read = GitTreeReader.ReadFile(git, commit, path);
                if (!read.TryGetValue(out var blob))
                    return new PresentationError(ReviewCodes.GitFailed, read.Error.ToString());
                if (blob is null)
                    return Result.Ok<string?, PresentationError>(null);
                var disk = File.ReadAllBytes(full);
                var same = disk.AsSpan().SequenceEqual(blob) || WithoutCr(disk).SequenceEqual(WithoutCr(blob));
                return Result.Ok<string?, PresentationError>(same ? full : null);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return new PresentationError(DeliveryCodes.IoError, ex.Message);
        }
    }

    /// <summary>
    /// The full path of <paramref name="path"/> (a Git path) under <paramref name="root"/>; null when it leaves the folder.
    /// Inside means under the root plus a separator, so a sibling folder that starts with the root's name is outside.
    /// Throws what <see cref="Path.GetFullPath(string)"/> throws for a path Windows cannot name (the caller codes it).
    /// </summary>
    public static string? Contained(string root, string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        ArgumentNullException.ThrowIfNull(path);
        var top = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var full = Path.GetFullPath(Path.Combine(top, path.Replace('/', Path.DirectorySeparatorChar)));
        return full.StartsWith(top + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? full : null;
    }

    private static byte[] WithoutCr(byte[] bytes) => bytes.Where(b => b != (byte)'\r').ToArray();

    private static (Receipt?, PresentationError?) ReadReceipt(GitRepository git, string commit, string spec, string taskId)
    {
        var read = GitTreeReader.ReadFile(git, commit, ReceiptPath(spec, taskId));
        if (!read.TryGetValue(out var bytes))
            return (null, new PresentationError(ReviewCodes.ReceiptUnreadable, read.Error.ToString()));
        if (bytes is null)
            return (null, null); // a delivered task without a receipt is a real state (an older or hand-made commit)
        var parsed = Receipt.FromJson(bytes);
        return parsed.TryGetValue(out var receipt) ? (receipt, null) : (null, new PresentationError(ReviewCodes.ReceiptUnreadable, parsed.Error.ToString()));
    }

    /// <summary>Before the receipt exists: the task file's criteria with the evidence the AI cited, as the receipt will hold them (DLV-052).</summary>
    private static List<CriterionCoverage> Criteria(TaskDocument doc, TaskState task)
    {
        var claims = task.LastResult?.Criteria ?? [];
        return doc.Criteria.Select((c, i) => new CriterionCoverage(i + 1, c, !c.StartsWith(ReviewContract.ManualPrefix, StringComparison.Ordinal),
            claims.FirstOrDefault(k => k.Id == i + 1 && k.Status == Core.Delivery.Executor.ClaimStatus.Met)?.Evidence is { Count: > 0 } ev
                ? string.Join("; ", ev) : null)).ToList();
    }

    /// <summary>The lab of a model by the catalog (<see cref="ModelLabs"/>): only when every entry with that id agrees.</summary>
    public static LabOf Labs(ModelCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        return model =>
        {
            var labs = catalog.Models.Where(m => m.Id == model).Select(m => ModelLabs.Normalize(m.Lab)).Distinct().ToList();
            return labs is [{ } one] ? one : null;
        };
    }
}
