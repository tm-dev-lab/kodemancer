using Kodemancer.Core.Models;
using LibGit2Sharp;

namespace Kodemancer.Core.Git;

/// <summary>
/// The identity of every commit the app makes (DLV-084): the user's configured <c>user.name</c> and
/// <c>user.email</c>, each missing key replaced by the fixed fallback for that commit only. The
/// fallback is never written to any config. LibGit2Sharp has no fallback of its own (M2-01), so every
/// commit takes an explicit signature built from this.
/// </summary>
public sealed record GitIdentity(string Name, string Email)
{
    public const string FallbackName = "Kodemancer";
    public const string FallbackEmail = "kodemancer@localhost";

    /// <summary>Per-key fallback (DLV-084): a missing or blank key takes the fallback, the other key is kept.</summary>
    public static GitIdentity From(string? name, string? email) =>
        new(string.IsNullOrWhiteSpace(name) ? FallbackName : name, string.IsNullOrWhiteSpace(email) ? FallbackEmail : email);

    /// <summary>
    /// Reads the effective identity (repository, global, XDG and system levels) through the MAIN repository.
    /// A worktree repository is refused without touching its config: on a worktree-opened <c>Repository</c>,
    /// the first access to <c>.Config</c> replaces the shared config and drops <c>.git/config</c> and
    /// <c>config.worktree</c> (M2-01 trap, e.g. the <c>core.autocrlf</c> pin). This file is the only place
    /// in <c>Core/Git</c> that reads <c>.Config</c> (an architecture test holds it).
    /// </summary>
    public static Result<GitIdentity, GitError> Resolve(GitRepository main)
    {
        ArgumentNullException.ThrowIfNull(main);
        if (main.IsWorktree)
            return new GitError(GitCodes.WorktreeConfigRefused, $"config is read on the main repository only, not on worktree '{main.OpenedPath}'");
        return GitBoundary.Run(() =>
        {
            var config = main.Repo.Config;
            return Result.Ok<GitIdentity, GitError>(From(config.Get<string>("user.name")?.Value, config.Get<string>("user.email")?.Value));
        });
    }

    internal Signature ToSignature(DateTimeOffset when) => new(Name, Email, when);
}
