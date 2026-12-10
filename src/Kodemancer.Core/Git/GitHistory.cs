using System.Text.RegularExpressions;
using Kodemancer.Core.Models;
using LibGit2Sharp;

namespace Kodemancer.Core.Git;

/// <summary>
/// Git is the only truth for "integrated" (DLV-001): a task is integrated when the history reachable
/// from the branch tip holds a commit whose message starts exactly with <c>feat(&lt;spec&gt;): &lt;task&gt; - </c>
/// (the trailing <c> - </c> keeps <c>T1</c> from matching <c>T10</c>), searched without a depth limit, and
/// that commit was not reverted (DLV-002).
/// <para>
/// Revert detection: a commit R reverts C when R's message contains <c>This reverts commit &lt;C's full SHA&gt;</c>
/// (the line <c>git revert</c> writes). Only reachable reverts count, and a reverted revert no longer
/// counts: the walk goes newest first, so a revert is known to be reverted before its own line is read.
/// </para>
/// </summary>
public static partial class GitHistory
{
    /// <summary>The exact subject prefix of a task's integration commit; ids must be valid (DLV-007).</summary>
    public static string IntegrationPrefix(string specId, string taskId) => $"feat({specId}): {taskId} - ";

    /// <summary>
    /// The SHA of the newest non-reverted integration commit of the task on <paramref name="branchRef"/>
    /// (a full ref name), or null when there is none.
    /// </summary>
    public static Result<string?, GitError> FindIntegrationCommit(GitRepository repo, string branchRef, string specId, string taskId)
    {
        ArgumentNullException.ThrowIfNull(repo);
        if ((GitNames.CheckRef(branchRef) ?? GitNames.CheckId(specId, "spec") ?? GitNames.CheckId(taskId, "task")) is { } invalid)
            return invalid;
        var prefix = IntegrationPrefix(specId, taskId);
        return GitBoundary.Run(() =>
        {
            if (repo.Repo.Refs[branchRef]?.ResolveToDirectReference()?.Target is not Commit tip)
                return new GitError(GitCodes.NotFound, $"branch '{branchRef}' does not exist or does not point at a commit");
            var filter = new CommitFilter
            {
                IncludeReachableFrom = tip,
                SortBy = CommitSortStrategies.Topological | CommitSortStrategies.Time,
            };
            var reverted = new HashSet<string>(StringComparer.Ordinal);
            foreach (var commit in repo.Repo.Commits.QueryBy(filter))
            {
                if (reverted.Contains(commit.Sha))
                    continue;
                if (commit.Message.StartsWith(prefix, StringComparison.Ordinal))
                    return Result.Ok<string?, GitError>(commit.Sha);
                foreach (Match m in RevertLine().Matches(commit.Message))
                    reverted.Add(m.Groups[1].Value);
            }

            return Result.Ok<string?, GitError>(null);
        });
    }

    [GeneratedRegex(@"This reverts commit ([0-9a-f]{40})\b", RegexOptions.CultureInvariant)]
    private static partial Regex RevertLine();
}
