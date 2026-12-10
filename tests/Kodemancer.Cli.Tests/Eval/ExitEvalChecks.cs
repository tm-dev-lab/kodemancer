using Kodemancer.Core.Delivery;
using Kodemancer.Core.Git;
using Kodemancer.Testing.Fakes;
using LibGit2Sharp;

namespace Kodemancer.Cli.Tests.Eval;

/// <summary>M2-14: the exit criterion of a delivered spec, read from the state, Git, the receipts and the spend log.</summary>
internal static class ExitEvalChecks
{
    /// <summary>5 DONE; one single-parent <c>feat(...)</c> per task; receipts agree with Git; nothing left behind; spend per task.</summary>
    public static void Delivered(ExitEval eval)
    {
        var state = eval.State();
        Assert.All(ExitEval.TaskIds, id => Assert.Equal(DeliveryTaskStatus.Done, state.Tasks.Single(t => t.TaskId == id).Status));
        using var repo = new Repository(eval.Repo);
        var tip = repo.Branches["kodemancer/" + ExitEval.Spec].Tip;
        var feats = repo.Commits.QueryBy(new CommitFilter { IncludeReachableFrom = tip })
            .Where(c => c.Message.StartsWith($"feat({ExitEval.Spec}): ", StringComparison.Ordinal)).ToList();
        Assert.Equal(ExitEval.TaskIds.Length, feats.Count);
        foreach (var id in ExitEval.TaskIds)
        {
            var feat = Assert.Single(feats, c => c.Message.StartsWith(GitHistory.IntegrationPrefix(ExitEval.Spec, id), StringComparison.Ordinal));
            Assert.Single(feat.Parents);
            var blob = (Blob)feat[$".kodemancer/specs/{ExitEval.Spec}/receipts/{id}.json"].Target;
            var receipt = Receipt.FromJson(System.Text.Encoding.UTF8.GetBytes(blob.GetContentText())).Value;
            Assert.Equal(id, receipt.TaskId);
            Assert.Equal(receipt.TestedSha, receipt.Review.ReviewedSha);
            Assert.Equal(ReviewVerdict.Approved, receipt.Review.Verdict);
            // The integration commit carries exactly the reviewed work (outside the app's folder, DLV-062).
            var reviewed = repo.Lookup<Commit>(receipt.TestedSha);
            Assert.NotNull(reviewed);
            Assert.Equal(Work(reviewed.Tree), Work(feat.Tree));
            Assert.Equal(id == "T4" ? 2 : 1, receipt.Attempts.Count);
            Assert.Equal(id == "T4" ? ["F-01"] : [], receipt.FindingsResolved.Select(f => f.Id));
            Assert.All(receipt.ProofRuns, r => Assert.Equal(0, r.ExitCode));
            // M3-27: `deliver` recorded the price source of its models (offline here: the embedded snapshot).
            Assert.Contains(receipt.Prices, p => p.Priced && p.Source == "embedded snapshot");
        }
        Assert.Equal("T5 done\n", ((Blob)tip["t5.txt"].Target).GetContentText());
        Assert.Equal("T4 done, findings fixed\n", ((Blob)tip["t4.txt"].Target).GetContentText());
        Assert.Equal("T2 done\n", ((Blob)tip["t2.txt"].Target).GetContentText());
        // Nothing left behind (DLV-028): no task branch nor Add's stray one, no worktree admin entry (read from disk, since
        // libgit2 does not list an entry without its gitdir file) and nothing under the app's worktree root.
        Assert.Equal(new[] { eval.SeedBranch, "kodemancer/" + ExitEval.Spec }.Order(StringComparer.Ordinal),
            repo.Branches.Select(b => b.FriendlyName).Order(StringComparer.Ordinal));
        Assert.Empty(repo.Worktrees);
        var admin = Path.Combine(repo.Info.Path, "worktrees");
        Assert.Empty(Directory.Exists(admin) ? Directory.EnumerateFileSystemEntries(admin) : []);
        var worktrees = Path.Combine(eval.LocalData, "Kodemancer", "worktrees");
        // Only the repository's own folder may stay, empty: the app removes empty spec folders (DLV-028), not that one.
        static bool EmptyRepoFolder(string root, string e) =>
            Path.GetDirectoryName(e) == root && Directory.Exists(e) && !Directory.EnumerateFileSystemEntries(e).Any();
        Assert.Empty(Directory.Exists(worktrees)
            ? Directory.EnumerateFileSystemEntries(worktrees, "*", SearchOption.AllDirectories)
                .Where(e => !EmptyRepoFolder(worktrees, e)).Select(e => Path.GetRelativePath(worktrees, e))
            : []);
        var spend = SpendLog.Read(eval.Paths.SpendFile(ExitEval.Spec)).Value;
        Assert.All(ExitEval.TaskIds, id => Assert.True(spend.ForTask(id).Calls > 0, id + " has no spend"));
    }

    /// <summary>In-process: <c>spend.jsonl</c> has one entry per executor call and one per review (each review here is one call).</summary>
    public static void EveryCallSpent(ExitEval eval)
    {
        var requests = eval.Backends.SelectMany(b => b.Requests).ToList();
        var spend = SpendLog.Read(eval.Paths.SpendFile(ExitEval.Spec)).Value;
        Assert.Equal(0, spend.SkippedLines);
        Assert.Equal(requests.Count, spend.Spec.Calls);
        Assert.Equal(requests.Count * FakeScript.DefaultUsage.PromptTokens, spend.Spec.InputTokens);
        Assert.Equal(requests.Count(r => FakeKey.From(r).Role == FakeRole.Reviewer),
            requests.Count(r => FakeKey.From(r).Role == FakeRole.Reviewer && FakeKey.From(r).Calls.Count == 0));
    }

    private static Dictionary<string, string> Work(Tree tree) => ExitEval.Files(tree, "")
        .Where(f => !f.Path.StartsWith(DeliveryPaths.FolderName + "/", StringComparison.Ordinal))
        .ToDictionary(f => f.Path, f => f.Blob.Sha, StringComparer.Ordinal);
}
