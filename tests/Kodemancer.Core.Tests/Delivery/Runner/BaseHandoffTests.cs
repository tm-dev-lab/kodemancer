using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Git;
using Kodemancer.Core.Tests.Git;
using LibGit2Sharp;

namespace Kodemancer.Core.Tests.Delivery.Runner;

/// <summary>M2-19 (O4 a): every branch of the hand-off decision against real Git.</summary>
public sealed class BaseHandoffTests : IDisposable
{
    private const string Spec = "s1";
    private const string Integration = "refs/heads/kodemancer/s1";
    private static readonly GitIdentity Who = new("Ana Dev", "ana@example.invalid");
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
    private readonly GitFixture _fx = new();
    private readonly Repository _repo;
    private readonly Commit _start;
    private readonly Commit _tip;

    public BaseHandoffTests()
    {
        _repo = _fx.Init();
        // Windows CI: a system autocrlf=true would check a.txt out as CRLF; the fixture pins LF like the other Git fixtures.
        _repo.Config.Set("core.autocrlf", false);
        _start = GitFixture.Seed(_repo);
        var plan = GitFixture.Commit(_repo, new Dictionary<string, string> { ["a.txt"] = "a\n", ["p.md"] = "plan\n" }, "plan", [_start], null);
        _tip = GitFixture.Commit(_repo, new Dictionary<string, string> { ["a.txt"] = "done\n", ["p.md"] = "plan\n" }, "feat", [plan], Integration);
    }

    public void Dispose()
    {
        _repo.Dispose();
        _fx.Dispose();
    }

    private string Path0 => _repo.Info.WorkingDirectory;

    /// <summary>HEAD on another branch at the same commit: the working tree stays clean, <c>main</c> is not checked out.</summary>
    private void LeaveMainAt(Commit at)
    {
        _repo.Refs.Add("refs/heads/other", at.Id);
        _repo.Refs.UpdateTarget("HEAD", "refs/heads/other");
    }

    private void LeaveMain()
    {
        _repo.Refs.Add("refs/heads/other", _start.Id);
        _repo.Refs.UpdateTarget("HEAD", "refs/heads/other");
    }

    private HandoffState Run(string? branch = "main", string? sha = null)
    {
        using var main = GitRepository.Open(Path0).Value;
        return BaseHandoff.Run(main, Spec, branch, sha ?? _start.Sha, Who, Now);
    }

    private void Exclude(string pattern)
    {
        Directory.CreateDirectory(Path.Combine(_repo.Info.Path, "info"));
        File.WriteAllText(Path.Combine(_repo.Info.Path, "info", "exclude"), pattern + "\n");
    }

    /// <summary>The command for this OS (the exact strings per shell are pinned by <see cref="Command_PlainNames_ExactPerShell_G02"/>).</summary>
    private static string Cmd(bool fastForward) => BaseHandoff.Command("main", "kodemancer/s1", fastForward)!;

    private string MainTip() => _repo.Refs["refs/heads/main"].ResolveToDirectReference().TargetIdentifier;

    [Fact]
    public void Run_UnmovedCleanNotCheckedOut_FastForwards()
    {
        LeaveMain();
        var h = Run();
        Assert.Equal(HandoffCodes.Delivered, h.Code);
        Assert.Null(h.Command);
        Assert.Equal(_tip.Sha, MainTip());
    }

    [Fact]
    public void Run_KodemancerFolderUntracked_StillDelivers()
    {
        LeaveMain();
        Directory.CreateDirectory(Path.Combine(Path0, ".kodemancer"));
        File.WriteAllText(Path.Combine(Path0, ".kodemancer", ".gitignore"), "state/\n");
        Assert.Equal(HandoffCodes.Delivered, Run().Code);
    }

    [Fact]
    public void Run_BaseCheckedOutMidMerge_LeavesBranchAndSaysMergeFfOnly()
    {
        // M2-25 advances a clean checked-out base; a merge in progress there keeps M2-19's printed command.
        File.WriteAllText(Path.Combine(_repo.Info.Path, "MERGE_HEAD"), _start.Sha + "\n");
        var h = Run();
        Assert.Equal(HandoffCodes.BaseCheckedOut, h.Code);
        Assert.Equal(Cmd(fastForward: true), h.Command);
        Assert.Equal(Path.TrimEndingDirectorySeparator(Path0), h.RunIn);
        Assert.Equal(_tip.Sha, h.Tip);
        Assert.Equal(_start.Sha, MainTip());
        Assert.Equal("a\n", File.ReadAllText(Path.Combine(Path0, "a.txt")));
    }

    [Fact]
    public void Run_BaseCheckedOutInLinkedWorktree_LeavesBranch()
    {
        LeaveMain();
        var admin = Path.Combine(_repo.Info.Path, "worktrees", "wt");
        Directory.CreateDirectory(admin);
        File.WriteAllText(Path.Combine(admin, "HEAD"), "ref: refs/heads/main\n");
        var wt = Path.Combine(_fx.Root, "wt");
        File.WriteAllText(Path.Combine(admin, "gitdir"), Path.Combine(wt, ".git") + "\n");
        var h = Run();
        Assert.Equal(HandoffCodes.BaseCheckedOut, h.Code);
        // F-02: the command switches to main (a no-op there) and names the linked worktree to run it in.
        Assert.Equal(Cmd(fastForward: true), h.Command);
        Assert.Equal(wt, h.RunIn);
        Assert.EndsWith("run in " + wt + ": `" + Cmd(fastForward: true) + "`", h.Advice, StringComparison.Ordinal);
        Assert.Equal(_start.Sha, MainTip());
    }

    [Fact]
    public void Run_BaseMoved_LeavesBranch()
    {
        LeaveMain();
        var moved = GitFixture.Commit(_repo, new Dictionary<string, string> { ["b.txt"] = "b\n" }, "user", [_start]);
        var h = Run();
        Assert.Equal(HandoffCodes.BaseMoved, h.Code);
        Assert.Equal(Cmd(fastForward: false), h.Command);
        Assert.Equal(Path.TrimEndingDirectorySeparator(Path0), h.RunIn);
        Assert.Equal(moved.Sha, MainTip());
    }

    [Fact]
    public void Run_ModifiedFile_CheckoutDirtyAndUntouched()
    {
        LeaveMain();
        File.WriteAllText(Path.Combine(Path0, "a.txt"), "mine\n");
        var h = Run();
        Assert.Equal(HandoffCodes.CheckoutDirty, h.Code);
        // F-02: prose stays outside the command.
        Assert.Equal(Cmd(fastForward: true), h.Command);
        Assert.EndsWith("commit or stash them first", h.Detail, StringComparison.Ordinal);
        Assert.Equal(_start.Sha, MainTip());
        Assert.Equal("mine\n", File.ReadAllText(Path.Combine(Path0, "a.txt")));
    }

    [Fact]
    public void Run_StagedChange_CheckoutDirty()
    {
        LeaveMain();
        File.WriteAllText(Path.Combine(Path0, "a.txt"), "staged\n");
        Commands.Stage(_repo, "a.txt");
        Assert.Equal(HandoffCodes.CheckoutDirty, Run().Code);
    }

    [Fact]
    public void Run_UntrackedFile_CheckoutDirty()
    {
        LeaveMain();
        File.WriteAllText(Path.Combine(Path0, "new.txt"), "x\n");
        Assert.Equal(HandoffCodes.CheckoutDirty, Run().Code);
        Assert.Equal(_start.Sha, MainTip());
    }

    [Fact]
    public void Run_NotFastForward_LeavesBranch()
    {
        LeaveMain();
        var unrelated = GitFixture.Commit(_repo, new Dictionary<string, string> { ["z.txt"] = "z\n" }, "root", [], Integration);
        var h = Run();
        Assert.Equal(HandoffCodes.NotFastForward, h.Code);
        Assert.Equal(Cmd(fastForward: false), h.Command);
        Assert.Equal(_start.Sha, MainTip());
    }

    [Fact]
    public void Run_BaseNotRecorded_BaseUnknown()
    {
        var h = Run(branch: null);
        Assert.Equal(HandoffCodes.BaseUnknown, h.Code);
        // F-02: with no base known, no command could act only on it, so none is printed.
        Assert.Null(h.Command);
        Assert.Equal(h.Detail, h.Advice);
        Assert.Equal(_start.Sha, MainTip());
    }

    [Fact]
    public void Run_CrashAfterRefMoveBeforeSave_RerunIsDelivered()
    {
        LeaveMain();
        Assert.Equal(HandoffCodes.Delivered, Run().Code);
        // The state save never happened: the rerun sees the base already at the tip and reports delivered, no second move.
        var again = Run();
        Assert.Equal(HandoffCodes.Delivered, again.Code);
        Assert.Equal(_tip.Sha, MainTip());
        Assert.Single(_repo.Refs.Log("refs/heads/main"), e => e.Message.Contains("kodemancer: deliver", StringComparison.Ordinal));
    }

    [Fact]
    public void Run_BadBaseSha_BaseUnknownWithoutThrowing()
    {
        var h = Run(sha: "abc");
        Assert.Equal(HandoffCodes.BaseUnknown, h.Code);
        Assert.Null(h.Command);
    }

    [Fact]
    public void Run_BaseDeleted_BaseMovedWithoutCommand()
    {
        LeaveMain();
        _repo.Refs.Remove("refs/heads/main");
        var h = Run();
        Assert.Equal(HandoffCodes.BaseMoved, h.Code);
        Assert.Null(h.Command);
    }

    [Fact]
    public void Run_BaseMovedOnlyAlongIntegration_FastForwardsFromThere()
    {
        // An earlier hand-off of the same spec (or the user's own ff) left main at the plan commit: not a user move.
        LeaveMain();
        var plan = _tip.Parents.Single();
        _repo.Refs.UpdateTarget(_repo.Refs["refs/heads/main"], plan.Id);
        var h = Run();
        Assert.Equal(HandoffCodes.Delivered, h.Code);
        Assert.Equal(_tip.Sha, MainTip());
    }

    [Theory]
    [InlineData("rebase-merge/head-name", "refs/heads/main", "rebased")]
    [InlineData("rebase-apply/head-name", "refs/heads/main", "rebased")]
    [InlineData("BISECT_START", "main", "bisected")]
    public void Run_BaseBusyInMainCheckout_LeftAsIsWithoutCommand_F04(string file, string content, string word)
    {
        // During a rebase or bisect HEAD is detached, yet the branch is the one being worked on.
        Commands.Checkout(_repo, _start);
        var full = Path.Combine(_repo.Info.Path, file);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content + "\n");
        var h = Run();
        Assert.Equal(HandoffCodes.BaseCheckedOut, h.Code);
        Assert.Contains("being " + word, h.Detail, StringComparison.Ordinal);
        Assert.Null(h.Command);
        Assert.Equal(_start.Sha, MainTip());
    }

    [Fact]
    public void Run_BaseBeingRebasedInLinkedWorktree_LeftAsIs_F04()
    {
        LeaveMain();
        var admin = Path.Combine(_repo.Info.Path, "worktrees", "wt");
        Directory.CreateDirectory(Path.Combine(admin, "rebase-merge"));
        File.WriteAllText(Path.Combine(admin, "HEAD"), _start.Sha + "\n");
        File.WriteAllText(Path.Combine(admin, "rebase-merge", "head-name"), "refs/heads/main\n");
        var h = Run();
        Assert.Equal(HandoffCodes.BaseCheckedOut, h.Code);
        Assert.Contains("being rebased", h.Detail, StringComparison.Ordinal);
        Assert.Equal(_start.Sha, MainTip());
    }

    [Fact]
    public void Run_IgnoredCopyDiffersFromCommitted_FilesInTheWayAndBaseLeft_F01()
    {
        // The merge would silently replace an ignored untracked file: an edited copy of a file the tip adds must not be lost.
        LeaveMain();
        Exclude("p.md");
        File.WriteAllText(Path.Combine(Path0, "p.md"), "my edit\n");
        var h = Run();
        Assert.Equal(HandoffCodes.FilesInTheWay, h.Code);
        Assert.Contains("p.md", h.Detail, StringComparison.Ordinal);
        Assert.Equal(["p.md"], h.InTheWay); // M3-13: the app names the files, it never parses the detail
        Assert.Equal(1, h.InTheWayCount);
        Assert.Equal(Cmd(fastForward: true), h.Command);
        Assert.Equal(_start.Sha, MainTip());
        Assert.Equal("my edit\n", File.ReadAllText(Path.Combine(Path0, "p.md")));
    }

    [Fact]
    public void Run_IgnoredIdenticalCopy_Delivers_F01()
    {
        LeaveMain();
        Exclude("p.md");
        File.WriteAllText(Path.Combine(Path0, "p.md"), "plan\r\n"); // a CRLF copy is the same text
        Assert.Equal(HandoffCodes.Delivered, Run().Code);
    }

    [Fact]
    public void Run_UntrackedNotIgnoredCopyUnderKodemancer_FilesInTheWay_F01()
    {
        // Git refuses to merge over an untracked file that is not ignored, even an identical one.
        var plan = GitFixture.Commit(_repo, new Dictionary<string, string> { ["a.txt"] = "a\n", [".kodemancer/specs/s1/spec.md"] = "spec\n" }, "plan", [_start], Integration);
        Directory.CreateDirectory(Path.Combine(Path0, ".kodemancer", "specs", "s1"));
        File.WriteAllText(Path.Combine(Path0, ".kodemancer", "specs", "s1", "spec.md"), "spec\n");
        var h = Run();
        Assert.Equal(HandoffCodes.FilesInTheWay, h.Code);
        Assert.Contains(".kodemancer/specs/s1/spec.md", h.Detail, StringComparison.Ordinal);
        Assert.Equal(plan.Sha, h.Tip);
    }

    [Fact]
    public void Run_TipTurnsTrackedFolderIntoFile_NotInTheWay()
    {
        // A tracked folder where the tip has a file is Git's own business (tracked content), not an untracked copy.
        var start = GitFixture.Commit(_repo, new Dictionary<string, string> { ["a.txt"] = "a\n", ["foo/x.txt"] = "x\n" }, "init2", [_start]);
        Commands.Checkout(_repo, _repo.Branches["main"], new CheckoutOptions { CheckoutModifiers = CheckoutModifiers.Force });
        var tip = GitFixture.Commit(_repo, new Dictionary<string, string> { ["a.txt"] = "a\n", ["foo"] = "file\n" }, "feat", [start], Integration);
        LeaveMainAt(start);
        var h = Run(sha: start.Sha);
        Assert.Equal(HandoffCodes.Delivered, h.Code);
        Assert.Equal(tip.Sha, MainTip());
    }

    [Theory]
    [InlineData(false, true, "git switch main && git merge --ff-only kodemancer/s1")]
    [InlineData(false, false, "git switch main && git merge kodemancer/s1")]
    [InlineData(true, true, "git switch main; if ($?) { git merge --ff-only kodemancer/s1 }")]
    [InlineData(true, false, "git switch main; if ($?) { git merge kodemancer/s1 }")]
    public void Command_PlainNames_ExactPerShell_G02(bool windows, bool fastForward, string expected) =>
        Assert.Equal(expected, BaseHandoff.Command("main", "kodemancer/s1", fastForward, windows));

    [Theory]
    [InlineData("x\u2019;calc;\u2019")]
    [InlineData("a;b")]
    [InlineData("my branch")]
    [InlineData("o'brien")]
    [InlineData("x$(calc)")]
    public void Command_NameNeedsQuoting_NoCommand_G01(string name)
    {
        Assert.Null(BaseHandoff.Command(name, "kodemancer/s1", fastForward: true, windows: true));
        Assert.Null(BaseHandoff.Command(name, "kodemancer/s1", fastForward: true, windows: false));
    }

    [Theory]
    [InlineData("x\u2019;calc;\u2019")]
    [InlineData("a;b")]
    public void Run_BaseNameNeedsQuoting_ExplainsWithoutCommand_G01(string name)
    {
        // The base is checked out: the user must merge, but no command with the name in it is printed.
        _repo.Refs.Add("refs/heads/" + name, _start.Id);
        _repo.Refs.UpdateTarget("HEAD", "refs/heads/" + name);
        File.WriteAllText(Path.Combine(_repo.Info.Path, "MERGE_HEAD"), _start.Sha + "\n"); // not safe to advance (M2-25)
        var h = Run(branch: name);
        Assert.Equal(HandoffCodes.BaseCheckedOut, h.Code);
        Assert.Null(h.Command);
        Assert.Null(h.RunIn);
        Assert.Contains("needs quoting", h.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("`", h.Advice, StringComparison.Ordinal);
    }

    [Fact]
    public void Run_LinkedWorktreeRelativeGitdir_ResolvedAgainstAdminDir()
    {
        LeaveMain();
        var admin = Path.Combine(_repo.Info.Path, "worktrees", "wt");
        Directory.CreateDirectory(admin);
        File.WriteAllText(Path.Combine(admin, "HEAD"), "ref: refs/heads/main\n");
        File.WriteAllText(Path.Combine(admin, "gitdir"), "../../../../wt/.git\n");
        var h = Run();
        Assert.Equal(HandoffCodes.BaseCheckedOut, h.Code);
        Assert.Equal(Path.GetFullPath(Path.Combine(admin, "../../../../wt")), h.RunIn);
    }

    [Fact]
    public void Run_LinkedWorktreeWithoutGitdir_NoCommand()
    {
        LeaveMain();
        var admin = Path.Combine(_repo.Info.Path, "worktrees", "wt");
        Directory.CreateDirectory(admin);
        File.WriteAllText(Path.Combine(admin, "HEAD"), "ref: refs/heads/main\n");
        var h = Run();
        Assert.Equal(HandoffCodes.BaseCheckedOut, h.Code);
        Assert.Null(h.Command);
        Assert.Null(h.RunIn);
        Assert.Equal(_start.Sha, MainTip());
    }
}
