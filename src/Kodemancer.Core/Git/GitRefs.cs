using Kodemancer.Core.Models;

namespace Kodemancer.Core.Git;

/// <summary>Ref and worktree-admin writes that must be atomic, through libgit2 directly (<see cref="NativeGit"/>).</summary>
public static class GitRefs
{
    /// <summary>The expected tip meaning "the ref must not exist yet".</summary>
    public static readonly string Absent = new('0', 40);

    /// <summary>The commit SHA <paramref name="refName"/> points at (symbolic refs followed), or null when the ref does not exist.</summary>
    public static Result<string?, GitError> Tip(GitRepository repo, string refName)
    {
        ArgumentNullException.ThrowIfNull(repo);
        if (GitNames.CheckRef(refName) is { } invalid)
            return invalid;
        return GitBoundary.Run(() => Result.Ok<string?, GitError>(repo.Repo.Refs[refName]?.ResolveToDirectReference()?.TargetIdentifier));
    }

    /// <summary>
    /// Moves <paramref name="refName"/> from <paramref name="expectedTip"/> to <paramref name="newTip"/> as one
    /// compare-and-swap under the ref lock, writing <paramref name="reflogMessage"/> to the reflog. A ref that
    /// moved gives <see cref="GitCodes.BaseMoved"/>; a held or stale ref <c>.lock</c> gives <see cref="GitCodes.Locked"/>.
    /// An all-zero <paramref name="expectedTip"/> (<see cref="Absent"/>) means "create only if absent": an existing
    /// ref gives <see cref="GitCodes.BaseMoved"/>. A missing ref with any other expected tip is <see cref="GitCodes.NotFound"/>.
    /// The reflog entry is signed by <paramref name="identity"/> (DLV-084).
    /// </summary>
    public static Result<string, GitError> AdvanceFromExpected(GitRepository repo, string refName, string expectedTip, string newTip,
        string reflogMessage, GitIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(identity);
        if ((GitNames.CheckRef(refName) ?? GitNames.CheckSha(expectedTip, "expected tip") ?? GitNames.CheckSha(newTip, "new tip")) is { } invalid)
            return invalid;
        if (string.IsNullOrWhiteSpace(reflogMessage))
            return new GitError(GitCodes.InvalidArgument, "empty reflog message");
        return GitBoundary.Run(() =>
        {
            var (code, message) = NativeGit.CreateMatching(repo.GitDir, refName, newTip, expectedTip, reflogMessage,
                identity.Name, identity.Email);
            return code switch
            {
                NativeGit.Ok => Result.Ok<string, GitError>(newTip),
                NativeGit.EModified => new GitError(GitCodes.BaseMoved, $"'{refName}' no longer points at {expectedTip[..8]}: {message}"),
                NativeGit.ELocked => new GitError(GitCodes.Locked, $"'{refName}' is locked: {message}"),
                NativeGit.ENotFound => new GitError(GitCodes.NotFound, message),
                _ => new GitError(GitCodes.GitFailed, $"libgit2 {code}: {message}"),
            };
        });
    }

    /// <summary>
    /// Removes the admin data (<c>.git/worktrees/&lt;name&gt;</c>) of a worktree whose folder is gone. A still
    /// valid worktree is refused with <see cref="GitCodes.WorktreeStillValid"/> unless <paramref name="evenIfValid"/>;
    /// the working tree folder itself is never deleted here (DLV-025 dirty check and removal are M2-03's).
    /// </summary>
    public static Result<bool, GitError> PruneWorktree(GitRepository main, string name, bool evenIfValid = false)
    {
        ArgumentNullException.ThrowIfNull(main);
        if (GitNames.CheckId(name, "worktree") is { } invalid)
            return invalid;
        return GitBoundary.Run(() =>
        {
            // M2-14: an entry without its gitdir file (a kill inside Add or inside a prune) is prunable for Git itself ("gitdir
            // file does not exist"), but libgit2 cannot even look it up; it is deleted here, or every later prune fails. A
            // locked entry is kept, as Git checks the lock before anything else: it goes on to libgit2, which reports it.
            var admin = Path.Combine(main.GitDir, "worktrees", name);
            // M3-29: NTFS deletes `commondir` before `gitdir`, so an entry without it is the same half-pruned debris.
            if (Directory.Exists(admin) && (!File.Exists(Path.Combine(admin, "gitdir")) || !File.Exists(Path.Combine(admin, "commondir")))
                && !File.Exists(Path.Combine(admin, "locked")))
            {
                Directory.Delete(admin, recursive: true);
                return Result.Ok<bool, GitError>(true);
            }
            var (code, valid, message) = NativeGit.PruneWorktree(main.GitDir, name, evenIfValid ? 1u : 0u);
            if (code == NativeGit.Ok)
                return Result.Ok<bool, GitError>(true);
            if (valid && !evenIfValid)
                return new GitError(GitCodes.WorktreeStillValid, $"worktree '{name}' still has its folder");
            return code switch
            {
                NativeGit.ENotFound => new GitError(GitCodes.NotFound, message),
                NativeGit.ELocked => new GitError(GitCodes.Locked, message),
                _ => new GitError(GitCodes.GitFailed, $"libgit2 {code}: {message}"),
            };
        });
    }
}
