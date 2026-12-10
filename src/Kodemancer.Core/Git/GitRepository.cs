using Kodemancer.Core.Models;
using LibGit2Sharp;

namespace Kodemancer.Core.Git;

/// <summary>
/// A repository opened by explicit path (DLV-087): libgit2's plain open neither searches parent folders
/// nor reads <c>GIT_DIR</c>, <c>GIT_WORK_TREE</c>, <c>GIT_INDEX_FILE</c> and friends (measured in M2-01).
/// Opening a linked worktree's folder gives a worktree repository: its config must never be read
/// (see <see cref="GitIdentity"/>).
/// </summary>
public sealed class GitRepository : IDisposable
{
    private GitRepository(Repository repo, string path)
    {
        Repo = repo;
        OpenedPath = path;
        GitDir = repo.Info.Path;
        WorkingDirectory = repo.Info.WorkingDirectory;
        // libgit2 marks a linked worktree by a `commondir` file in its admin dir (.git/worktrees/<name>/).
        IsWorktree = File.Exists(System.IO.Path.Combine(GitDir, "commondir"));
    }

    internal Repository Repo { get; }

    /// <summary>The path given to <see cref="Open"/>, made absolute.</summary>
    public string OpenedPath { get; }

    /// <summary>The Git directory; for a linked worktree, its admin dir <c>.git/worktrees/&lt;name&gt;/</c>.</summary>
    public string GitDir { get; }

    /// <summary>The working directory, or null for a bare repository.</summary>
    public string? WorkingDirectory { get; }

    /// <summary>True when opened on a linked worktree (not the main checkout).</summary>
    public bool IsWorktree { get; }

    /// <summary>True while HEAD names a branch with no commit yet (right after <c>git init</c>).</summary>
    public Result<bool, GitError> IsHeadUnborn() => GitBoundary.Run(() => Result.Ok<bool, GitError>(Repo.Info.IsHeadUnborn));

    /// <summary>Opens exactly <paramref name="path"/> (a working directory or Git directory); a subfolder is refused.</summary>
    public static Result<GitRepository, GitError> Open(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return new GitError(GitCodes.InvalidArgument, "empty repository path");
        return GitBoundary.Run(() =>
        {
            var full = System.IO.Path.GetFullPath(path); // throws on a malformed path: mapped to invalid_argument
            return Result.Ok<GitRepository, GitError>(new GitRepository(new Repository(full), full));
        });
    }

    public void Dispose() => Repo.Dispose();
}

/// <summary>Maps LibGit2Sharp's exceptions to coded results at the boundary of every public operation.</summary>
internal static class GitBoundary
{
    public static Result<T, GitError> Run<T>(Func<Result<T, GitError>> op)
    {
        try
        {
            return op();
        }
        catch (LockedFileException ex)
        {
            return new GitError(GitCodes.Locked, ex.Message);
        }
        catch (RepositoryNotFoundException ex)
        {
            return new GitError(GitCodes.NotARepository, ex.Message);
        }
        catch (NotFoundException ex)
        {
            return new GitError(GitCodes.NotFound, ex.Message);
        }
        catch (LibGit2SharpException ex)
        {
            return new GitError(GitCodes.GitFailed, ex.Message);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return new GitError(GitCodes.InvalidArgument, ex.Message);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return new GitError(GitCodes.NativeUnavailable, ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new GitError(GitCodes.IoError, ex.Message);
        }
    }
}
