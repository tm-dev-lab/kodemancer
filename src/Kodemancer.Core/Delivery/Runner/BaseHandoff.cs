using Kodemancer.Core.Git;
using Kodemancer.Core.Git.Worktrees;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Delivery.Runner;

/// <summary>Stable codes of the hand-off to the user's branch (M2-19, O4 a).</summary>
public static class HandoffCodes
{
    public const string Delivered = "delivered";
    public const string BaseMoved = "base_moved";
    public const string CheckoutDirty = "checkout_dirty";
    public const string NotFastForward = "not_fast_forward";
    public const string BaseCheckedOut = "base_checked_out";
    public const string BaseUnknown = "base_unknown";
    public const string FilesInTheWay = "checkout_files_in_the_way";
    public const string GitFailed = "handoff_git_failed";
}

/// <summary>
/// The hand-off result kept in the state. <see cref="Tip"/> is the integration tip it was decided for: a later COMPLETED
/// with another tip decides again. <see cref="Command"/> is what the user can run instead, in <see cref="RunIn"/>; it
/// only ever names the base branch and the integration branch, and runs as shown once the prose before it is done.
/// </summary>
public sealed record HandoffState(string Code, string Detail, string? Command, DateTimeOffset At)
{
    public string? Tip { get; init; }

    public string? RunIn { get; init; }

    public bool IsDelivered => Code == HandoffCodes.Delivered;

    /// <summary>The detail plus, when there is one, where to run the command; the command alone sits in backticks.</summary>
    public string Advice => Command is null ? Detail : $"{Detail}; run in {RunIn}: `{Command}`";
}

/// <summary>
/// M2-19 (O4 a): at COMPLETED, fast-forward the user's base branch to <c>kodemancer/&lt;spec&gt;</c> by a ref CAS only when
/// it has not moved (still at the SHA approval started from, or moved only along the integration branch, e.g. by an
/// earlier hand-off of the same spec), the integration tip descends from it, the main checkout is clean outside
/// <c>.kodemancer/</c>, no untracked file sits where the tip adds one, and the branch is in use nowhere (checked out,
/// rebased or bisected in any worktree: moving it would leave that checkout behind). Otherwise nothing is touched and a
/// coded outcome says why, with a command that switches to the base first and names the folder to run it in. Never
/// forces, never rewrites. Crash-safe: a base already at the tip is delivered.
/// </summary>
public static class BaseHandoff
{
    public static HandoffState Run(GitRepository main, string specId, string? baseBranch, string? baseSha, GitIdentity identity,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(main);
        var integration = WorktreeLayout.IntegrationBranch(specId);
        var root = Path.TrimEndingDirectorySeparator(main.WorkingDirectory ?? main.GitDir);
        var tipRead = GitRefs.Tip(main, "refs/heads/" + integration);
        if (!tipRead.TryGetValue(out var tip) || tip is null)
            return new(HandoffCodes.GitFailed, $"{integration} cannot be read", null, now);
        HandoffState Out(string code, string detail, string? command, string? runIn = null) =>
            new(code, detail, command, now) { Tip = tip, RunIn = command is null ? null : runIn ?? root };
        var baseRef = "refs/heads/" + baseBranch;
        if (baseBranch is null || baseSha is null || GitNames.CheckRef(baseRef) is not null || GitNames.CheckSha(baseSha, "base") is not null)
            return Out(HandoffCodes.BaseUnknown, $"the base branch was not recorded at approval; the work is on {integration}, merge it into the branch you want", null);
        var currentRead = GitRefs.Tip(main, baseRef);
        if (!currentRead.TryGetValue(out var current))
            return Out(HandoffCodes.GitFailed, $"{baseBranch} cannot be read: {currentRead.Error.Detail}", null);
        if (current == tip)
            return Out(HandoffCodes.Delivered, $"{baseBranch} is at {tip[..8]} ({integration})", null);
        if (current is null)
            return Out(HandoffCodes.BaseMoved, $"{baseBranch} was deleted since approval; the work is on {integration}", null);
        var place = GitBranches.CheckedOutAt(main, baseRef);
        if (!place.TryGetValue(out var used))
            return Out(HandoffCodes.GitFailed, place.Error.Detail, null);
        if (used?.Operation is { } op)
            return Out(HandoffCodes.BaseCheckedOut, $"{baseBranch} is being {(op == "rebase" ? "rebased" : "bisected")} in {used.WorktreePath ?? "a linked worktree"}; left as is: once that is over, bring in {integration} there", null);
        if (used is { WorktreePath: null })
            return Out(HandoffCodes.BaseCheckedOut, $"{baseBranch} is checked out in a linked worktree whose folder is unknown (its gitdir file is missing); left as is: bring in {integration} there", null);
        var runIn = used?.WorktreePath ?? root;
        var unmoved = Facts(main, baseSha, current, tip);
        if (!unmoved.TryGetValue(out var facts))
            return Out(HandoffCodes.GitFailed, unmoved.Error.Detail, null);
        var ff = facts.Unmoved && facts.FastForward;
        var command = Command(baseBranch, integration, ff);
        // G-01: a name that would need quoting gets no command, only what to do.
        string Then(string detail) => command is null ? detail + NoCommand(baseBranch, integration, ff) : detail;
        var inTheWay = FilesInTheWay(main, runIn, tip);
        if (!inTheWay.TryGetValue(out var blocking))
            return Out(HandoffCodes.GitFailed, inTheWay.Error.Detail, null);
        if (blocking.Count > 0)
            return Out(HandoffCodes.FilesInTheWay,
                Then($"{blocking.Count} untracked file(s) in {runIn} sit where {integration} adds committed ones and differ or are not ignored "
                + $"({string.Join(", ", blocking.Take(3))}{(blocking.Count > 3 ? ", ..." : "")}); {baseBranch} left as is: move them out of the checkout first"),
                command, runIn);
        if (!facts.Unmoved)
            return Out(HandoffCodes.BaseMoved, Then($"{baseBranch} moved since approval ({Short(baseSha)} -> {current[..8]}); left as is"), command, runIn);
        if (!facts.FastForward)
            return Out(HandoffCodes.NotFastForward, Then($"{integration} does not descend from {baseBranch} at {current[..8]}; left as is"), command, runIn);
        if (used is not null)
            return Out(HandoffCodes.BaseCheckedOut, Then($"{baseBranch} is checked out in {runIn}, so kodemancer does not update its files; left as is"), command, runIn);
        var status = GitStatus.Read(main);
        if (!status.TryGetValue(out var changes))
            return Out(HandoffCodes.GitFailed, status.Error.Detail, null);
        if (!GitStatus.IsCleanExcept(changes, DeliveryPaths.FolderName))
            return Out(HandoffCodes.CheckoutDirty, Then($"the checkout has {changes.Count} uncommitted change(s); {baseBranch} left as is: commit or stash them first"), command);
        var moved = GitRefs.AdvanceFromExpected(main, baseRef, current, tip, $"kodemancer: deliver {specId} (fast-forward)", identity);
        if (moved.IsSuccess)
            return Out(HandoffCodes.Delivered, $"{baseBranch} fast-forwarded {current[..8]} -> {tip[..8]}", null);
        if (moved.Error.Code != GitCodes.BaseMoved)
            return Out(HandoffCodes.GitFailed, moved.Error.Detail, null);
        var merge = Command(baseBranch, integration, fastForward: false);
        var raced = $"{baseBranch} moved during delivery; left as is";
        return Out(HandoffCodes.BaseMoved, merge is null ? raced + NoCommand(baseBranch, integration, false) : raced, merge);
    }

    /// <summary>
    /// The command, run as shown: switch to the base (a no-op where it is already checked out; it fails, touching nothing,
    /// where another worktree holds it) and, only if that worked, bring in the integration branch (fast-forward only when
    /// that is possible). G-02: on Windows <c>; if ($?) { ... }</c>, which Windows PowerShell 5.1 and PowerShell 7 both
    /// run (5.1 has no <c>&amp;&amp;</c>); <c>&amp;&amp;</c> for sh elsewhere. G-01: null when a name is not
    /// <see cref="IsPlainName"/>: nothing is quoted, so no shell can read a name as code.
    /// </summary>
    internal static string? Command(string baseBranch, string integration, bool fastForward, bool? windows = null)
    {
        if (!IsPlainName(baseBranch) || !IsPlainName(integration))
            return null;
        var merge = $"git merge {(fastForward ? "--ff-only " : "")}{integration}";
        return windows ?? OperatingSystem.IsWindows()
            ? $"git switch {baseBranch}; if ($?) {{ {merge} }}"
            : $"git switch {baseBranch} && {merge}";
    }

    /// <summary>
    /// <c>^[A-Za-z0-9._/-]+$</c>: safe bare in PowerShell, sh and cmd. Anything else (a space, <c>;</c>, <c>(</c>, any
    /// quote including the typographic ones PowerShell also reads as quotes) is never printed inside a command.
    /// </summary>
    internal static bool IsPlainName(string name) =>
        name.Length > 0 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '/' or '-');

    private static string NoCommand(string baseBranch, string integration, bool fastForward) =>
        $"; no command is printed because a branch name needs quoting: switch to {baseBranch} yourself and merge {integration} into it{(fastForward ? " (fast-forward only)" : "")}";

    private sealed record BaseFacts(bool Unmoved, bool FastForward);

    /// <summary>
    /// Unmoved: at <paramref name="baseSha"/>, or moved only along the integration branch (from <paramref name="baseSha"/>
    /// to an ancestor of <paramref name="tip"/>: an earlier hand-off of this spec or the user's own fast-forward).
    /// </summary>
    private static Result<BaseFacts, GitError> Facts(GitRepository main, string baseSha, string current, string tip)
    {
        var ff = GitBranches.IsAncestor(main, current, tip);
        if (!ff.TryGetValue(out var isFf))
            return ff.Error;
        if (current == baseSha || !isFf)
            return new BaseFacts(current == baseSha, isFf);
        var along = GitBranches.IsAncestor(main, baseSha, current);
        if (!along.TryGetValue(out var isAlong))
            return along.Error.Code == GitCodes.NotFound ? new BaseFacts(false, isFf) : along.Error;
        return new BaseFacts(isAlong, isFf);
    }

    /// <summary>
    /// F-01: files <paramref name="tip"/> has that sit untracked in <paramref name="runIn"/> (not in its index). Git
    /// refuses to merge or switch over one that is not ignored, and silently replaces one that is (the app's own spec
    /// copies are ignored by <c>.kodemancer/.gitignore</c>), so one that differs from the committed copy would be lost.
    /// Identical ignored copies are fine: the merge writes the same bytes (line endings aside). Tracked files are left to
    /// Git's own checks, which refuse to overwrite local changes.
    /// </summary>
    private static Result<IReadOnlyList<string>, GitError> FilesInTheWay(GitRepository main, string runIn, string tip)
    {
        var tipFiles = GitTreeReader.Files(main, tip);
        if (!tipFiles.TryGetValue(out var files))
            return tipFiles.Error;
        if (!Directory.Exists(runIn))
            return Array.Empty<string>(); // a linked worktree whose folder is gone (prunable): no file there to lose
        // A fresh open of the checkout: its index as it is on disk now, whichever worktree it is.
        var opened = GitRepository.Open(runIn);
        if (!opened.TryGetValue(out var repo))
            return opened.Error;
        using (repo)
        {
            var blocking = new List<string>();
            foreach (var path in files)
            {
                var full = Path.Combine(runIn, path);
                try
                {
                    var isDir = Directory.Exists(full);
                    if (!isDir && !File.Exists(full))
                        continue;
                    var tracked = GitStatus.IsTracked(repo, path);
                    if (!tracked.TryGetValue(out var isTracked))
                        return tracked.Error;
                    if (isTracked)
                        continue;
                    if (isDir)
                    {
                        blocking.Add(path);
                        continue;
                    }
                    var ignored = GitStatus.IsIgnored(repo, path);
                    if (!ignored.TryGetValue(out var isIgnored))
                        return ignored.Error;
                    var committed = GitTreeReader.ReadFile(main, tip, path);
                    if (!committed.TryGetValue(out var bytes))
                        return committed.Error;
                    if (!isIgnored || bytes is null || !SameText(File.ReadAllBytes(full), bytes))
                        blocking.Add(path);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return new GitError(GitCodes.GitFailed, $"{path}: {ex.Message}");
                }
            }
            return blocking;
        }
    }

    /// <summary>Equal bytes, or equal once CRLF is read as LF (a Windows checkout's line endings).</summary>
    private static bool SameText(byte[] onDisk, byte[] committed) =>
        onDisk.AsSpan().SequenceEqual(committed) || Lf(onDisk).AsSpan().SequenceEqual(Lf(committed));

    private static byte[] Lf(byte[] bytes)
    {
        var result = new List<byte>(bytes.Length);
        for (var i = 0; i < bytes.Length; i++)
        {
            if (!(bytes[i] == (byte)'\r' && i + 1 < bytes.Length && bytes[i + 1] == (byte)'\n'))
                result.Add(bytes[i]);
        }
        return [.. result];
    }

    private static string Short(string sha) => sha.Length >= 8 ? sha[..8] : sha;
}
