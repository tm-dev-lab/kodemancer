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

    /// <summary>M2-25: the base was checked out and clean; its files and its ref were fast-forwarded.</summary>
    public const string AdvancedCheckout = "advanced_checkout";

    /// <summary>M2-25: the safe checkout stopped before the ref moved; nothing of the user's was overwritten.</summary>
    public const string CheckoutFailed = "checkout_failed";

    /// <summary>
    /// M3-13 (BLUEPRINT §4.1, "nothing unproven is integrated"): the final check failed (a proof failed on the integrated work, or
    /// a goal was still not met after the one fix task, or the fix was declined), so the base branch was not moved; the work stays
    /// on the feature's branch and the command to bring it in by hand is given.
    /// </summary>
    public const string HeldNotProven = "held_not_proven";

    /// <summary>M3-13: the final check could not run, so the base branch was not moved either; the next run checks again.</summary>
    public const string HeldNotChecked = "held_not_checked";

    /// <summary>
    /// M3-38: the app asked for the person's name and email before saving the finished work (<see cref="RunnerOptions.IdentityMissing"/>),
    /// and Git has none: nothing was moved; the hand-off is decided again once they are saved (Check again).
    /// </summary>
    public const string IdentityMissing = "identity_missing";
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

    /// <summary>
    /// M3-13: for <see cref="HandoffCodes.FilesInTheWay"/>, the paths in <see cref="RunIn"/> that are in the way (at most
    /// <see cref="BaseHandoff.InTheWayKept"/>, relative, as Git names them), so the app can name them; <see cref="InTheWayCount"/> is how many there are.
    /// </summary>
    public IReadOnlyList<string> InTheWay { get; init; } = [];

    public int InTheWayCount { get; init; }

    /// <summary>
    /// M3-13 review F-03: some files in <see cref="RunIn"/> were already updated when the hand-off stopped (a safe checkout that
    /// stopped part-way, or one done before the branch could move), so "nothing in your folder changed" would be untrue.
    /// </summary>
    public bool FilesApplied { get; init; }

    public bool IsDelivered => Code is HandoffCodes.Delivered or HandoffCodes.AdvancedCheckout;

    /// <summary>M3-13: kept off the base branch because the final check did not prove the work (<see cref="HeldHandoff"/>).</summary>
    public bool IsHeld => Code is HandoffCodes.HeldNotProven or HandoffCodes.HeldNotChecked;

    /// <summary>M3-38: waiting for the person's name and email; nothing moved, no command to give.</summary>
    public bool IsWaitingForIdentity => Code == HandoffCodes.IdentityMissing;

    /// <summary>The detail plus, when there is one, where to run the command; the command alone sits in backticks.</summary>
    public string Advice => Command is null ? Detail : $"{Detail}; run in {RunIn}: `{Command}`";

    /// <summary>Value equality, the list compared item by item (a record compares a list by reference).</summary>
    public bool Equals(HandoffState? other) =>
        other is not null && Code == other.Code && Detail == other.Detail && Command == other.Command && At == other.At && Tip == other.Tip
        && RunIn == other.RunIn && InTheWayCount == other.InTheWayCount && FilesApplied == other.FilesApplied
        && InTheWay.SequenceEqual(other.InTheWay, StringComparer.Ordinal);

    public override int GetHashCode() => HashCode.Combine(Code, Detail, Command, At, Tip, RunIn, InTheWayCount);
}

/// <summary>
/// M2-19 (O4 a): at COMPLETED, fast-forward the user's base branch to <c>kodemancer/&lt;spec&gt;</c> by a ref CAS only when
/// it has not moved (still at the SHA approval started from, or moved only along the integration branch, e.g. by an
/// earlier hand-off of the same spec), the integration tip descends from it, the main checkout is clean outside
/// <c>.kodemancer/</c>, no untracked file sits where the tip adds one, and the branch is in use nowhere (checked out,
/// rebased or bisected in any worktree: moving it would leave that checkout behind). Otherwise nothing is touched and a
/// coded outcome says why, with a command that switches to the base first and names the folder to run it in. Never
/// forces, never rewrites. Crash-safe: a base already at the tip is delivered. M2-25 (O4): a base simply checked out
/// (not rebased or bisected) is advanced too, files and ref, when that checkout is safe to update (see <c>Advance</c>).
/// </summary>
public static class BaseHandoff
{
    /// <summary>M3-13: how many paths in the way the state keeps (the app names them; the count says how many more).</summary>
    public const int InTheWayKept = 20;

    /// <summary>M3-38: the wait for a name and email, for <paramref name="tip"/>; nothing is read or moved.</summary>
    public static HandoffState WaitForIdentity(string specId, string? baseBranch, string? tip, DateTimeOffset now) =>
        new(HandoffCodes.IdentityMissing, $"Git has no user name or email; {baseBranch ?? "the base branch"} left as is until they are saved "
            + $"(the work is on {WorktreeLayout.IntegrationBranch(specId)})", null, now) { Tip = tip };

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
                command, runIn) with { InTheWay = [.. blocking.Take(InTheWayKept)], InTheWayCount = blocking.Count };
        if (!facts.Unmoved)
            return Out(HandoffCodes.BaseMoved, Then($"{baseBranch} moved since approval ({Short(baseSha)} -> {current[..8]}); left as is"), command, runIn);
        if (!facts.FastForward)
            return Out(HandoffCodes.NotFastForward, Then($"{integration} does not descend from {baseBranch} at {current[..8]}; left as is"), command, runIn);
        if (used is not null)
            return Advance(new(main, specId, baseBranch, current, tip, runIn, identity, command), Out, Then);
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

    private sealed record AdvanceContext(GitRepository Main, string SpecId, string BaseBranch, string Current, string Tip, string RunIn,
        GitIdentity Identity, string? Command);

    /// <summary>
    /// M2-25 (O4): the base is checked out in <see cref="AdvanceContext.RunIn"/>, unmoved, and the tip descends from it. Order,
    /// so no user data is lost: every check first (HEAD still names the base at its tip, no operation in progress, no
    /// tracked change, nothing untracked or ignored where the diff writes), then a safe checkout of the changed paths
    /// (working tree and index), then the ref CAS from the old tip. HEAD names the base, so the CAS moves HEAD too, onto an
    /// index that already holds the new tree. Any doubt keeps M2-19's printed command. A failure after the checkout started
    /// is reported as it is, never rolled back by force.
    /// </summary>
    private static HandoffState Advance(AdvanceContext c, Func<string, string, string?, string?, HandoffState> Out, Func<string, string> Then)
    {
        var integration = WorktreeLayout.IntegrationBranch(c.SpecId);
        var baseRef = "refs/heads/" + c.BaseBranch;
        HandoffState LeftAsIs(string why) =>
            Out(HandoffCodes.BaseCheckedOut, Then($"{c.BaseBranch} is checked out in {c.RunIn} and {why}, so kodemancer does not update its files; left as is"), c.Command, c.RunIn);
        var opened = GitRepository.Open(c.RunIn);
        if (!opened.TryGetValue(out var checkout))
            return LeftAsIs($"that checkout cannot be opened ({opened.Error.Detail})");
        using (checkout)
        {
            var read = GitCheckoutAdvance.Check(checkout, baseRef, c.Current, c.Tip);
            if (!read.TryGetValue(out var check))
                return LeftAsIs($"its files cannot be checked ({read.Error.Detail})");
            if (check.Doubt is { } doubt)
                return LeftAsIs(doubt switch
                {
                    AdvanceDoubt.HeadElsewhere => $"its HEAD no longer names {c.BaseBranch} at {c.Current[..8]}",
                    AdvanceDoubt.Submodule => $"{integration} changes a submodule",
                    AdvanceDoubt.IndexLocked => "its index is locked by another git command",
                    AdvanceDoubt.Filter => "the repository uses a filter or working-tree-encoding attribute (such as Git LFS) that only git itself applies",
                    AdvanceDoubt.IndexFlags => "some of its index entries are marked assume-unchanged, skip-worktree or intent-to-add",
                    _ => "it is a sparse checkout",
                });
            if (check.Operation is { } op)
                return Out(HandoffCodes.BaseCheckedOut,
                    Then($"a {op} is in progress in {c.RunIn}; {c.BaseBranch} left as is: once that is over, bring in {integration} there"), c.Command, c.RunIn);
            if (check.TrackedChanges > 0)
                return Out(HandoffCodes.CheckoutDirty,
                    Then($"{c.BaseBranch} is checked out in {c.RunIn} with {check.TrackedChanges} uncommitted change(s) to tracked files; left as is: commit or stash them first"),
                    c.Command, c.RunIn);
            if (check.InTheWay.Count > 0)
                return Out(HandoffCodes.FilesInTheWay,
                    Then($"{check.InTheWay.Count} untracked or ignored item(s) in {c.RunIn} sit where {integration} writes "
                    + $"({string.Join(", ", check.InTheWay.Take(3))}{(check.InTheWay.Count > 3 ? ", ..." : "")}); {c.BaseBranch} left as is: move them out of the checkout first"),
                    c.Command, c.RunIn) with { InTheWay = [.. check.InTheWay.Take(InTheWayKept)], InTheWayCount = check.InTheWay.Count };
            // Applied: a rerun after a stop between the checkout and the ref move; the files are already there.
            var applied = check.Applied ? Result.Ok<int, GitError>(0) : GitCheckoutAdvance.Apply(checkout, c.Tip, check.Paths);
            if (!applied.IsSuccess)
                return Out(HandoffCodes.CheckoutFailed,
                    Then($"updating the files of {c.BaseBranch} in {c.RunIn} stopped ({applied.Error.Detail}); {c.BaseBranch} not moved. The safe checkout "
                    + "writes over no change of yours, but some files may already match the new tip: check git status there before you bring it in"),
                    c.Command, c.RunIn) with { FilesApplied = true };
        }
        var moved = GitRefs.AdvanceFromExpected(c.Main, baseRef, c.Current, c.Tip, $"kodemancer: deliver {c.SpecId} (fast-forward, checkout updated)", c.Identity);
        if (moved.IsSuccess)
            return Out(HandoffCodes.AdvancedCheckout, $"{c.BaseBranch} fast-forwarded {c.Current[..8]} -> {c.Tip[..8]} and its files in {c.RunIn} updated", null, null);
        var stuck = $"the files in {c.RunIn} now match {integration} at {c.Tip[..8]}, but {c.BaseBranch} could not be moved ({moved.Error.Detail}); "
            + "nothing was overwritten: git status there shows the difference";
        // The base moved meanwhile: the files are ahead of a branch that went elsewhere, and no single command fits that state.
        return (moved.Error.Code == GitCodes.BaseMoved
            ? Out(HandoffCodes.BaseMoved, stuck, null, null)
            : Out(HandoffCodes.GitFailed, Then(stuck + $"; once it can be, bring in {integration} there"), c.Command, c.RunIn)) with { FilesApplied = true };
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

    internal static string NoCommand(string baseBranch, string integration, bool fastForward) =>
        $"; no command is printed because a branch name needs quoting: switch to {baseBranch} yourself and merge {integration} into it{(fastForward ? " (fast-forward only)" : "")}";

    internal sealed record BaseFacts(bool Unmoved, bool FastForward);

    /// <summary>
    /// Unmoved: at <paramref name="baseSha"/>, or moved only along the integration branch (from <paramref name="baseSha"/>
    /// to an ancestor of <paramref name="tip"/>: an earlier hand-off of this spec or the user's own fast-forward).
    /// </summary>
    internal static Result<BaseFacts, GitError> Facts(GitRepository main, string baseSha, string current, string tip)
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
