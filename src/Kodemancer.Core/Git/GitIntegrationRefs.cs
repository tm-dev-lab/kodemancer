using Kodemancer.Core.Delivery;
using Kodemancer.Core.Models;
using LibGit2Sharp;

namespace Kodemancer.Core.Git;

/// <summary>A feature's integration branch as this clone has it: local, or only as a remote-tracking ref.</summary>
public sealed record IntegrationRef(string SpecId, string RefName, string Tip, bool Local);

/// <summary>
/// M3-23 (a project cloned on another computer): the integration branches (<c>kodemancer/&lt;spec&gt;</c>) this clone holds,
/// local first, then remote-tracking copies of the ones it does not have locally; and the plan commit of a feature (the
/// commit approval made, <c>plan(&lt;spec&gt;): …</c>) on the branch's first-parent line.
/// </summary>
public static class GitIntegrationRefs
{
    private const string LocalPrefix = "refs/heads/kodemancer/";
    private const string RemotePrefix = "refs/remotes/";

    public static Result<IReadOnlyList<IntegrationRef>, GitError> List(GitRepository repo)
    {
        ArgumentNullException.ThrowIfNull(repo);
        return GitBoundary.Run(() =>
        {
            var found = new Dictionary<string, IntegrationRef>(StringComparer.Ordinal);
            foreach (var r in repo.Repo.Refs.OrderBy(r => r.CanonicalName, StringComparer.Ordinal))
            {
                if (r.ResolveToDirectReference()?.Target is not Commit tip)
                    continue;
                var name = r.CanonicalName;
                string? spec = null;
                var local = name.StartsWith(LocalPrefix, StringComparison.Ordinal);
                if (local)
                    spec = name[LocalPrefix.Length..];
                else if (name.StartsWith(RemotePrefix, StringComparison.Ordinal) && name.IndexOf("/kodemancer/", RemotePrefix.Length, StringComparison.Ordinal) is var at and > 0
                         && name.IndexOf('/', RemotePrefix.Length) == at)
                    spec = name[(at + "/kodemancer/".Length)..];
                if (spec is null || !DeliveryIds.IsValid(spec) || (found.TryGetValue(spec, out var had) && had.Local))
                    continue;
                if (local || !found.ContainsKey(spec))
                    found[spec] = new IntegrationRef(spec, name, tip.Sha, local);
            }
            return Result.Ok<IReadOnlyList<IntegrationRef>, GitError>(found.Values.OrderBy(f => f.SpecId, StringComparer.Ordinal).ToList());
        });
    }

    /// <summary>The newest commit on <paramref name="tip"/>'s first-parent line whose subject starts with <paramref name="prefix"/>.</summary>
    public static Result<string?, GitError> FindFirstParent(GitRepository repo, string tip, string prefix, int maxCommits = 2_000)
    {
        ArgumentNullException.ThrowIfNull(repo);
        if (GitNames.CheckSha(tip, "tip") is { } invalid)
            return invalid;
        return GitBoundary.Run(() =>
        {
            var commit = repo.Repo.Lookup<Commit>(tip);
            for (var i = 0; commit is not null && i < maxCommits; i++, commit = commit.Parents.FirstOrDefault())
            {
                if (commit.Message.StartsWith(prefix, StringComparison.Ordinal))
                    return Result.Ok<string?, GitError>(commit.Sha);
            }
            return Result.Ok<string?, GitError>(null);
        });
    }

    /// <summary>
    /// M3-23 review round 3: the newest commit reachable from <paramref name="tip"/> (every parent, not only the first) whose
    /// subject starts with <paramref name="prefix"/>; a delivered feature's plan commit sits on the merged side of its base.
    /// </summary>
    public static Result<string?, GitError> FindReachable(GitRepository repo, string tip, string prefix)
    {
        ArgumentNullException.ThrowIfNull(repo);
        if (GitNames.CheckSha(tip, "tip") is { } invalid)
            return invalid;
        return GitBoundary.Run(() =>
        {
            if (repo.Repo.Lookup<Commit>(tip) is not { } from)
                return new GitError(GitCodes.NotFound, "the commit is missing");
            var filter = new CommitFilter { IncludeReachableFrom = from, SortBy = CommitSortStrategies.Topological | CommitSortStrategies.Time };
            var found = repo.Repo.Commits.QueryBy(filter).FirstOrDefault(c => c.Message.StartsWith(prefix, StringComparison.Ordinal));
            return Result.Ok<string?, GitError>(found?.Sha);
        });
    }
}
