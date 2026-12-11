using Kodemancer.Core.Git;
using Kodemancer.Core.Models;
using Kodemancer.Hosting.Processes;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// M3-05, owner decision (M3-00a, frames S3 and S3b): "Create Git repository here…" runs exactly <see cref="InitArgs"/>
/// and then <see cref="CommitArgs"/> in the folder, nothing else that writes: no add, no config, no <c>.kodemancer</c>.
/// Before them it only reads <c>user.name</c> and <c>user.email</c> (<see cref="IdentityQueries"/>); when either is
/// missing it stops with <c>git_identity_missing</c> before <c>git init</c>, so "Nothing was created" holds; M3-38's form then
/// asks for them and writes them only on Save (Hosting's <c>GitIdentityWriter</c>), never this class. When the commit fails after the init
/// worked, <see cref="CommitAsync"/> makes only the commit on the retry: never a second init, never a deleted <c>.git</c>.
/// </summary>
public sealed class GitRepositoryCreator(IProcessRunner runner)
{
    public const string Git = "git";

    public static readonly IReadOnlyList<string> InitArgs = ["init"];

    public static readonly IReadOnlyList<string> CommitArgs = ["commit", "--allow-empty", "-m", "Initial commit"];

    /// <summary>Read-only queries: Git's effective identity as the commit will see it.</summary>
    public static readonly IReadOnlyList<IReadOnlyList<string>> IdentityQueries =
    [
        ["config", "--get", "user.name"],
        ["config", "--get", "user.email"],
    ];

    /// <summary>
    /// Identity, init, commit. A failure after the init succeeded is <see cref="ShellCodes.GitCommitFailed"/> (or
    /// <see cref="ShellCodes.GitCanceled"/>): the folder is then a repository with no commit, see <see cref="CommitAsync"/>.
    /// </summary>
    public async Task<Result<bool, PresentationError>> CreateAsync(string folder, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        if (ProjectOpener.Check(folder) != FolderCheck.NotGit)
            return new PresentationError(ShellCodes.GitInitRefused, $"{folder} is not a folder outside a Git repository");
        var identity = await CheckIdentityAsync(folder, ct).ConfigureAwait(false);
        if (!identity.IsSuccess)
            return identity;
        var init = Outcome(await runner.RunAsync(Git, InitArgs, folder, ct).ConfigureAwait(false), ShellCodes.GitInitFailed);
        if (!init.IsSuccess)
            return init;
        return await CommitOnlyAsync(folder, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The retry after a failed first commit: refused unless <paramref name="folder"/> is a repository root whose HEAD has
    /// no commit yet; then the identity is read again and only <see cref="CommitArgs"/> runs.
    /// </summary>
    public async Task<Result<bool, PresentationError>> CommitAsync(string folder, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        if (!IsUnbornRepository(folder))
            return new PresentationError(ShellCodes.GitCommitRefused, $"{folder} is not a Git repository without commits");
        var identity = await CheckIdentityAsync(folder, ct).ConfigureAwait(false);
        if (!identity.IsSuccess)
            return identity;
        return await CommitOnlyAsync(folder, ct).ConfigureAwait(false);
    }

    private async Task<Result<bool, PresentationError>> CommitOnlyAsync(string folder, CancellationToken ct) =>
        Outcome(await runner.RunAsync(Git, CommitArgs, folder, ct).ConfigureAwait(false), ShellCodes.GitCommitFailed);

    private async Task<Result<bool, PresentationError>> CheckIdentityAsync(string folder, CancellationToken ct)
    {
        var name = await UserNameAsync(runner, folder, ct).ConfigureAwait(false);
        return name.IsSuccess ? true : name.Error;
    }

    /// <summary>
    /// Reads Git's effective identity in <paramref name="folder"/> with <see cref="IdentityQueries"/> only (read-only; M3-38's
    /// form is the one place that sets it, on Save) and returns <c>user.name</c>; <see cref="ShellCodes.GitIdentityMissing"/> when either key is empty.
    /// M3-24 reuses it: the Autonomous consent is saved with this name, and the dialog's primary stays off without one.
    /// </summary>
    public static async Task<Result<string, PresentationError>> UserNameAsync(IProcessRunner runner, string folder, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentException.ThrowIfNullOrEmpty(folder);
        string? name = null;
        foreach (var query in IdentityQueries)
        {
            var read = await runner.RunAsync(Git, query, folder, ct).ConfigureAwait(false);
            if (read is null)
                return new PresentationError(ShellCodes.GitNotFound, "git could not be started");
            if (read.End == ProcessEnd.Canceled)
                return new PresentationError(ShellCodes.GitCanceled, read.Output.Trim());
            if (read.ExitCode != 0 || string.IsNullOrWhiteSpace(read.Output))
                return new PresentationError(ShellCodes.GitIdentityMissing, $"git {string.Join(' ', query)} found nothing");
            name ??= read.Output.Trim();
        }
        return name ?? string.Empty;
    }

    private static Result<bool, PresentationError> Outcome(ProcessOutcome? run, string failedCode) => run switch
    {
        null => new PresentationError(ShellCodes.GitNotFound, "git could not be started"),
        { End: ProcessEnd.Canceled } => new PresentationError(ShellCodes.GitCanceled, run.Output.Trim()),
        { ExitCode: not 0 } => new PresentationError(failedCode, run.Output.Trim()),
        _ => true,
    };

    private static bool IsUnbornRepository(string folder)
    {
        if (ProjectOpener.Check(folder) != FolderCheck.Repository)
            return false;
        var opened = GitRepository.Open(folder);
        if (!opened.TryGetValue(out var repo))
            return false;
        using (repo)
            return repo.IsHeadUnborn().TryGetValue(out var unborn) && unborn;
    }
}

public static class ShellCodes
{
    public const string FolderNotFound = "folder_not_found";
    public const string NotAGitRepository = PresentationCodes.NotAGitRepository;
    public const string InsideGitRepository = "inside_git_repository";
    public const string GitIdentityMissing = "git_identity_missing";
    public const string GitNotFound = "git_not_found";
    public const string GitInitFailed = "git_init_failed";
    public const string GitCommitFailed = "git_commit_failed";
    public const string GitInitRefused = "git_init_refused";

    /// <summary>The retry's commit was refused: the folder is not a repository still waiting for its first commit.</summary>
    public const string GitCommitRefused = "git_commit_refused";

    /// <summary>The caller stopped Git (not the 30 s limit, which is the step's own failure code).</summary>
    public const string GitCanceled = "git_canceled";
}
