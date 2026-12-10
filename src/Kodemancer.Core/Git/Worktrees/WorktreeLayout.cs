using System.Security.Cryptography;
using System.Text;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Git.Worktrees;

/// <summary>
/// Where task worktrees live and what they are called (ch03 q4): outside the user's tree, in local app data,
/// <c>&lt;local data&gt;/Kodemancer/worktrees/&lt;repo-hash&gt;/&lt;spec&gt;/&lt;task&gt;</c>. The task branch is
/// <c>kodemancer-task/&lt;spec&gt;/&lt;task&gt;</c> and the integration branch <c>kodemancer/&lt;spec&gt;</c>: distinct
/// prefixes, since Git cannot hold both <c>a/b</c> and <c>a/b/c</c>. Ids are validated before use (DLV-007).
/// </summary>
public sealed class WorktreeLayout
{
    private WorktreeLayout(string repoHash, string repoRoot)
    {
        RepoHash = repoHash;
        RepoRoot = repoRoot;
    }

    /// <summary>Short stable hash of the main repository's canonical working directory.</summary>
    public string RepoHash { get; }

    /// <summary>The app's worktree root for this repository, canonical (links resolved, DLV-089): nothing is ever deleted outside it (DLV-026).</summary>
    public string RepoRoot { get; }

    /// <summary>
    /// The layout for <paramref name="main"/> (the main checkout; a worktree repository is refused).
    /// <paramref name="localDataRoot"/> defaults to the OS local app data folder; tests inject a temp folder.
    /// </summary>
    public static Result<WorktreeLayout, GitError> For(GitRepository main, string? localDataRoot = null)
    {
        ArgumentNullException.ThrowIfNull(main);
        if (main.IsWorktree || main.WorkingDirectory is not { } wd)
            return new GitError(GitCodes.InvalidArgument, "worktrees are created from the main checkout, not a worktree or bare repository");
        var data = localDataRoot ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(data))
            return new GitError(GitCodes.InvalidArgument, "no local app data folder");
        return GitBoundary.Run(() =>
        {
            var key = Canonical(wd);
            if (OperatingSystem.IsWindows())
                key = key.ToUpperInvariant(); // DLV-089: the same folder in another case is the same repository
            var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..12];
            var root = Canonical(Path.Combine(data, "Kodemancer", "worktrees", hash));
            return Result.Ok<WorktreeLayout, GitError>(new WorktreeLayout(hash, root));
        });
    }

    public static string TaskBranch(string specId, string taskId) => $"kodemancer-task/{specId}/{taskId}";

    public static string IntegrationBranch(string specId) => $"kodemancer/{specId}";

    /// <summary>
    /// The worktree admin name (<c>.git/worktrees/&lt;name&gt;</c>): readable prefixes plus a hash of the exact pair, so
    /// <c>(a_b, c)</c> and <c>(a, b_c)</c> never collide; at most 54 characters, valid for <c>DeliveryIds</c> (no <c>/</c>).
    /// </summary>
    public static string AdminName(string specId, string taskId)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(specId + "/" + taskId)))[..12];
        return $"{specId[..Math.Min(20, specId.Length)]}_{taskId[..Math.Min(20, taskId.Length)]}_{hash}";
    }

    public string SpecDir(string specId) => Path.Combine(RepoRoot, specId);

    public string TaskPath(string specId, string taskId) => Path.Combine(RepoRoot, specId, taskId);

    /// <summary>Written beside a task folder once it was proven clean and is being removed; the sweep deletes only marked leftovers.</summary>
    internal static string RemovalMarker(string taskPath) => taskPath + MarkerSuffix;

    internal const string MarkerSuffix = ".removing";

    /// <summary>DLV-026: the canonical path is strictly inside <see cref="RepoRoot"/>.</summary>
    internal bool Contains(string path)
    {
        var canonical = Canonical(path);
        return canonical.Length > RepoRoot.Length + 1
               && canonical.StartsWith(RepoRoot + Path.DirectorySeparatorChar, GitNames.PathComparison);
    }

    /// <summary>Full path with every symlink or junction on the way resolved (DLV-089); missing parts are kept as written.</summary>
    internal static string Canonical(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var root = Path.GetPathRoot(full) ?? "";
        var current = root;
        foreach (var part in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            if (new FileInfo(current).LinkTarget is not null
                && new FileInfo(current).ResolveLinkTarget(returnFinalTarget: true) is { } target)
                current = Canonical(target.FullName);
        }

        return Path.TrimEndingDirectorySeparator(current);
    }

    internal static bool IsLink(string path)
    {
        var info = new FileInfo(path);
        return info.LinkTarget is not null
               || ((info.Exists || Directory.Exists(path)) && info.Attributes.HasFlag(FileAttributes.ReparsePoint));
    }
}
