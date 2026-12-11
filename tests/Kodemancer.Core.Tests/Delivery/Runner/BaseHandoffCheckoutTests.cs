using System.Diagnostics;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Git;
using Kodemancer.Core.Tests.Git;
using LibGit2Sharp;

namespace Kodemancer.Core.Tests.Delivery.Runner;

/// <summary>
/// M2-25 (O4): a checked-out base is advanced, files, index and ref, only when that is safe; every other case keeps
/// M2-19's printed command and touches nothing. Real repositories; the git CLI, when installed, is the oracle for "clean".
/// Expectations name their line endings byte by byte, so Windows CI reads them the same.
/// </summary>
public sealed class BaseHandoffCheckoutTests : IDisposable
{
    private const string Spec = "s1";
    private const string Integration = "refs/heads/kodemancer/s1";
    private static readonly GitIdentity Who = new("Ana Dev", "ana@example.invalid");
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
    private readonly GitFixture _fx = new();
    private readonly Repository _repo;
    private Commit _start = null!;
    private Commit _tip = null!;

    public BaseHandoffCheckoutTests()
    {
        _repo = _fx.Init();
        // The fixture's own checkout is LF whatever the machine's config says; the CRLF case turns autocrlf on afterwards.
        _repo.Config.Set("core.autocrlf", false);
        Build(
            new() { ["a.txt"] = "a\n", ["gone.txt"] = "g\n", ["a[1].txt"] = "x\n", ["keep.txt"] = "k\n" },
            new() { ["a.txt"] = "done\n", ["a[1].txt"] = "y\n", ["dir/new.txt"] = "n\n", ["keep.txt"] = "k\n" });
    }

    public void Dispose()
    {
        _repo.Dispose();
        _fx.Dispose();
    }

    private string Root => Path.TrimEndingDirectorySeparator(_repo.Info.WorkingDirectory);

    /// <summary>main checked out at <paramref name="start"/>; the integration branch one plan commit and one task ahead at <paramref name="tip"/>.</summary>
    private void Build(Dictionary<string, string> start, Dictionary<string, string> tip)
    {
        _start = GitFixture.Commit(_repo, start, "init", [], "refs/heads/main");
        Commands.Checkout(_repo, _repo.Branches["main"], new CheckoutOptions { CheckoutModifiers = CheckoutModifiers.Force });
        var plan = GitFixture.Commit(_repo, start, "plan", [_start], null);
        _tip = GitFixture.Commit(_repo, tip, "feat", [plan], Integration);
    }

    private HandoffState Run(string? sha = null)
    {
        using var main = GitRepository.Open(Root).Value;
        return BaseHandoff.Run(main, Spec, "main", sha ?? _start.Sha, Who, Now);
    }

    private string MainTip() => _repo.Refs["refs/heads/main"].ResolveToDirectReference().TargetIdentifier;

    private string Read(string relative, string? root = null) => File.ReadAllText(Path.Combine(root ?? Root, relative));

    private void Exclude(string pattern)
    {
        Directory.CreateDirectory(Path.Combine(_repo.Info.Path, "info"));
        File.WriteAllText(Path.Combine(_repo.Info.Path, "info", "exclude"), pattern + "\n");
    }

    /// <summary>The checkout at <paramref name="folder"/>: HEAD at the tip, every index entry the tip's blob, nothing changed.</summary>
    private void AssertAtTip(string folder)
    {
        using var fresh = new Repository(folder);
        Assert.Equal(_tip.Sha, fresh.Head.Tip.Sha);
        Assert.Equal("refs/heads/main", fresh.Head.CanonicalName);
        var entries = fresh.Index.Select(e => (e.Path.Replace('\\', '/'), e.Id.Sha)).Order().ToList();
        var expected = new List<(string, string)>();
        Walk(_tip.Tree, expected);
        Assert.Equal(expected.Order().ToList(), entries);
        Assert.DoesNotContain(fresh.RetrieveStatus(new StatusOptions { IncludeUntracked = false }), s => s.State != FileStatus.Unaltered);
        // The real git agrees: nothing to commit, nothing modified.
        if (Git(folder, "status", "--porcelain", "--untracked-files=no") is { } status)
        {
            Assert.Equal(0, status.Exit);
            Assert.Equal("", status.Output.Trim());
        }
    }

    [Fact]
    public void Run_BaseCheckedOutClean_AdvancesFilesIndexAndRef()
    {
        var h = Run();
        Assert.Equal(HandoffCodes.AdvancedCheckout, h.Code);
        Assert.True(h.IsDelivered);
        Assert.Null(h.Command);
        Assert.Equal(_tip.Sha, h.Tip);
        Assert.Equal(_tip.Sha, MainTip());
        Assert.Equal("done\n", Read("a.txt"));
        Assert.Equal("y\n", Read("a[1].txt")); // a pattern-like name is a plain path
        Assert.Equal("n\n", Read(Path.Combine("dir", "new.txt")));
        Assert.False(File.Exists(Path.Combine(Root, "gone.txt")));
        AssertAtTip(Root);
    }

    [Fact]
    public void Run_BaseCheckedOutInLinkedWorktree_AdvancesThatWorktree()
    {
        // main leaves the main checkout (same tree, so it stays clean) and is checked out in a real linked worktree.
        _repo.Refs.Add("refs/heads/other", _start.Id);
        _repo.Refs.UpdateTarget("HEAD", "refs/heads/other");
        var wt = Path.Combine(_fx.Root, "wt");
        _repo.Worktrees.Add("main", "wt-main", wt, isLocked: false);
        var h = Run();
        Assert.Equal(HandoffCodes.AdvancedCheckout, h.Code);
        Assert.Equal(_tip.Sha, MainTip());
        Assert.Equal("done\n", Read("a.txt", wt));
        Assert.False(File.Exists(Path.Combine(wt, "gone.txt")));
        AssertAtTip(wt);
        Assert.Equal("a\n", Read("a.txt")); // the main checkout, on another branch, is not touched
    }

    [Fact]
    public void Run_AutocrlfTrue_WritesCrlfLikeGitCheckout()
    {
        _repo.Config.Set("core.autocrlf", true);
        var h = Run();
        Assert.Equal(HandoffCodes.AdvancedCheckout, h.Code);
        Assert.Equal("done\r\n"u8.ToArray(), File.ReadAllBytes(Path.Combine(Root, "a.txt")));
        Assert.Equal("n\r\n"u8.ToArray(), File.ReadAllBytes(Path.Combine(Root, "dir", "new.txt")));
        // The index keeps the committed LF blobs, and both libgit2 and git see a clean checkout.
        AssertAtTip(Root);
    }

    [Fact]
    public void Run_DirtyTrackedFileTheTipDoesNotChange_AdvancesAndLeavesIt_M3_39()
    {
        File.WriteAllText(Path.Combine(Root, "keep.txt"), "mine\n");
        var h = Run();
        Assert.Equal(HandoffCodes.AdvancedCheckout, h.Code);
        Assert.Equal(_tip.Sha, MainTip());
        Assert.Equal("mine\n", Read("keep.txt"));
        Assert.Equal("done\n", Read("a.txt"));
    }

    [Fact]
    public void Run_StagedChangeTheTipDoesNotChange_AdvancesAndKeepsItStaged_M3_39()
    {
        File.WriteAllText(Path.Combine(Root, "keep.txt"), "staged\n");
        Commands.Stage(_repo, "keep.txt");
        var h = Run();
        Assert.Equal(HandoffCodes.AdvancedCheckout, h.Code);
        Assert.Equal("done\n", Read("a.txt"));
        Assert.Equal("staged\n", Read("keep.txt"));
        using var fresh = new Repository(Root);
        Assert.Equal(FileStatus.ModifiedInIndex, fresh.RetrieveStatus("keep.txt"));
    }

    [Fact]
    public void Run_DirtyFileTheTipChanges_Asked_NothingWritten_M3_39()
    {
        File.WriteAllText(Path.Combine(Root, "a.txt"), "mine\n");
        var h = Run();
        Assert.Equal(HandoffCodes.SameFile, h.Code);
        var f = Assert.Single(h.SameFiles);
        Assert.Equal(("a.txt", SameFileSource.Uncommitted), (f.Path, h.SameFileSource));
        Assert.Null(h.Command);
        Assert.Equal(_start.Sha, MainTip());
        Assert.Equal("mine\n", Read("a.txt"));
    }

    [Fact]
    public void Run_UnrelatedUntrackedFile_StillAdvances()
    {
        // Like git merge --ff-only: an untracked file the fast-forward does not write is no reason to stop.
        File.WriteAllText(Path.Combine(Root, "notes.txt"), "mine\n");
        Assert.Equal(HandoffCodes.AdvancedCheckout, Run().Code);
        Assert.Equal("mine\n", Read("notes.txt"));
    }

    [Fact]
    public void Run_UntrackedFileWhereTheTipAddsOne_Asked_LeftAsIs_M3_39()
    {
        // The person and the AI both created dir/new.txt: the same file, asked about (no base version to join from).
        Directory.CreateDirectory(Path.Combine(Root, "dir"));
        File.WriteAllText(Path.Combine(Root, "dir", "new.txt"), "mine\n");
        var h = Run();
        Assert.Equal(HandoffCodes.SameFile, h.Code);
        var f = Assert.Single(h.SameFiles);
        Assert.Equal("dir/new.txt", f.Path);
        Assert.Null(f.Base);
        Assert.Equal(_start.Sha, MainTip());
        Assert.Equal("mine\n", Read(Path.Combine("dir", "new.txt")));
        Assert.Equal("a\n", Read("a.txt"));
    }

    [Fact]
    public void Run_IgnoredFileInTheWay_LeftAsIs()
    {
        // libgit2's safe checkout would replace an ignored file: the hand-off must see it first.
        Exclude("dir/");
        Directory.CreateDirectory(Path.Combine(Root, "dir"));
        File.WriteAllText(Path.Combine(Root, "dir", "new.txt"), "my build output\n");
        var h = Run();
        Assert.Equal(HandoffCodes.FilesInTheWay, h.Code);
        Assert.Equal(_start.Sha, MainTip());
        Assert.Equal("my build output\n", Read(Path.Combine("dir", "new.txt")));
    }

    [Fact]
    public void Run_IgnoredFileWhereTipNeedsFolder_LeftAsIs()
    {
        // An ignored file named like a folder the tip adds: git refuses, libgit2 could delete it.
        Exclude("dir");
        File.WriteAllText(Path.Combine(Root, "dir"), "mine\n");
        var h = Run();
        Assert.Equal(HandoffCodes.FilesInTheWay, h.Code);
        Assert.Contains("dir", h.Detail, StringComparison.Ordinal);
        Assert.Equal(_start.Sha, MainTip());
        Assert.Equal("mine\n", Read("dir"));
    }

    [Fact]
    public void Run_IgnoredFileInFolderTheTipTurnsIntoFile_LeftAsIs()
    {
        Build(new() { ["a.txt"] = "a\n", ["foo/x.txt"] = "x\n" }, new() { ["a.txt"] = "a\n", ["foo"] = "file\n" });
        Exclude("*.log");
        File.WriteAllText(Path.Combine(Root, "foo", "debug.log"), "mine\n");
        var h = Run();
        Assert.Equal(HandoffCodes.FilesInTheWay, h.Code);
        Assert.Contains("foo/debug.log", h.Detail, StringComparison.Ordinal);
        Assert.Equal(_start.Sha, MainTip());
        Assert.Equal("mine\n", Read(Path.Combine("foo", "debug.log")));
    }

    [Fact]
    public void Run_TrackedFolderTurnsIntoFile_Advances()
    {
        Build(new() { ["a.txt"] = "a\n", ["foo/x.txt"] = "x\n" }, new() { ["a.txt"] = "a\n", ["foo"] = "file\n" });
        Assert.Equal(HandoffCodes.AdvancedCheckout, Run().Code);
        Assert.Equal("file\n", Read("foo"));
        AssertAtTip(Root);
    }

    [Theory]
    [InlineData("rebase-merge", "rebase")]
    [InlineData("MERGE_HEAD", "merge")]
    [InlineData("CHERRY_PICK_HEAD", "cherry-pick")]
    public void Run_OperationInProgress_LeftAsIsWithCommand(string marker, string word)
    {
        // HEAD still names main (a rebase of another branch stopped, a merge or cherry-pick waiting): not safe to touch.
        var full = Path.Combine(_repo.Info.Path, marker);
        if (marker == "rebase-merge")
        {
            Directory.CreateDirectory(full);
            File.WriteAllText(Path.Combine(full, "head-name"), "refs/heads/other\n");
        }
        else
        {
            File.WriteAllText(full, _start.Sha + "\n");
        }
        var h = Run();
        Assert.Equal(HandoffCodes.BaseCheckedOut, h.Code);
        Assert.Contains($"a {word} is in progress", h.Detail, StringComparison.Ordinal);
        Assert.Equal(BaseHandoff.Command("main", "kodemancer/s1", fastForward: true), h.Command);
        Assert.Equal(_start.Sha, MainTip());
        Assert.Equal("a\n", Read("a.txt"));
    }

    [Fact]
    public void Run_BaseMoved_LeftAsIs()
    {
        var moved = GitFixture.Commit(_repo, new Dictionary<string, string> { ["a.txt"] = "a\n", ["gone.txt"] = "g\n", ["a[1].txt"] = "x\n", ["keep.txt"] = "user\n" }, "user", [_start]);
        Commands.Checkout(_repo, _repo.Branches["main"], new CheckoutOptions { CheckoutModifiers = CheckoutModifiers.Force });
        var h = Run();
        Assert.Equal(HandoffCodes.BaseMoved, h.Code);
        Assert.Equal(BaseHandoff.Command("main", "kodemancer/s1", fastForward: false), h.Command);
        Assert.Equal(moved.Sha, MainTip());
        Assert.Equal("a\n", Read("a.txt"));
    }

    [Fact]
    public void Run_RefLockedAfterCheck_ReportsFilesAtTipAndBranchNotMoved()
    {
        // The CAS loses after the files moved: reported as it is, with the command that finishes the job once the lock is gone.
        var refLock = Path.Combine(_repo.Info.Path, "refs", "heads", "main.lock");
        File.WriteAllText(refLock, "");
        var h = Run();
        Assert.Equal(HandoffCodes.GitFailed, h.Code);
        Assert.Contains("could not be moved", h.Detail, StringComparison.Ordinal);
        Assert.Equal(_start.Sha, MainTip());
        File.Delete(refLock);
        if (Git(Root, "merge", "--ff-only", "kodemancer/s1") is not { } merge)
            return;
        Assert.True(merge.Exit == 0, merge.Output);
        AssertAtTip(Root);
    }

    [Fact]
    public void Run_RerunAfterStopBetweenCheckoutAndRefMove_OnlyMovesTheRef()
    {
        // A kill between the checkout and the CAS leaves the files and index at the tip, the ref at the old tip.
        var refLock = Path.Combine(_repo.Info.Path, "refs", "heads", "main.lock");
        File.WriteAllText(refLock, "");
        Assert.Equal(HandoffCodes.GitFailed, Run().Code);
        File.Delete(refLock);
        var h = Run();
        Assert.Equal(HandoffCodes.AdvancedCheckout, h.Code);
        Assert.Equal(_tip.Sha, MainTip());
        AssertAtTip(Root);
    }

    [Fact]
    public void Run_RerunWithOwnStagedChangeBesideStoppedAdvance_FinishesTheRefMove_M3_39()
    {
        var refLock = Path.Combine(_repo.Info.Path, "refs", "heads", "main.lock");
        File.WriteAllText(refLock, "");
        Run();
        File.Delete(refLock);
        File.WriteAllText(Path.Combine(Root, "keep.txt"), "mine\n");
        using (var fresh = new Repository(Root)) // the fixture's handle still holds the index from before the advance
            Commands.Stage(fresh, "keep.txt");
        // M3-39: path by path, the stopped advance's files read as already at the tip beside the person's own staged change.
        Assert.Equal(HandoffCodes.AdvancedCheckout, Run().Code);
        Assert.Equal(_tip.Sha, MainTip());
        Assert.Equal("mine\n", Read("keep.txt"));
    }

    [Fact]
    public void Run_IndexLocked_LeftAsIsBeforeAnyFileChanges()
    {
        // Another git command holds the index: git takes that lock before it touches a file, so nothing is written here either.
        var indexLock = Path.Combine(_repo.Info.Path, "index.lock");
        File.WriteAllText(indexLock, "");
        var h = Run();
        Assert.Equal(HandoffCodes.BaseCheckedOut, h.Code);
        Assert.Contains("index is locked", h.Detail, StringComparison.Ordinal);
        Assert.Equal(BaseHandoff.Command("main", "kodemancer/s1", fastForward: true), h.Command);
        Assert.Equal(_start.Sha, MainTip());
        Assert.Equal("a\n", Read("a.txt"));
        Assert.True(File.Exists(Path.Combine(Root, "gone.txt")));
        File.Delete(indexLock);
    }

    [Fact]
    public void Run_FilterAttribute_LeftAsIs()
    {
        // libgit2 runs no filter driver (Git LFS and the like): git's own merge would, so the checkout is left to it.
        Build(
            new() { ["a.txt"] = "a\n", [".gitattributes"] = "*.bin filter=lfs diff=lfs merge=lfs -text\n" },
            new() { ["a.txt"] = "done\n", [".gitattributes"] = "*.bin filter=lfs diff=lfs merge=lfs -text\n" });
        var h = Run();
        Assert.Equal(HandoffCodes.BaseCheckedOut, h.Code);
        Assert.Contains("filter", h.Detail, StringComparison.Ordinal);
        Assert.Equal(_start.Sha, MainTip());
        Assert.Equal("a\n", Read("a.txt"));
    }

    [Fact]
    public void Run_WorkingTreeEncodingAttribute_LeftAsIs()
    {
        // libgit2 does not re-encode on checkout; git would write UTF-16 here.
        Build(
            new() { ["a.txt"] = "a\n", [".gitattributes"] = "*.txt working-tree-encoding=UTF-16LE\n" },
            new() { ["a.txt"] = "done\n", [".gitattributes"] = "*.txt working-tree-encoding=UTF-16LE\n" });
        var h = Run();
        Assert.Equal(HandoffCodes.BaseCheckedOut, h.Code);
        Assert.Contains("working-tree-encoding", h.Detail, StringComparison.Ordinal);
        Assert.Equal(_start.Sha, MainTip());
        Assert.Equal("a\n", Read("a.txt"));
    }

    [Fact]
    public void Run_FilterInCoreAttributesFile_LeftAsIs()
    {
        var attributes = Path.Combine(_fx.Root, "user-attributes");
        File.WriteAllText(attributes, "*.txt filter=lfs\n");
        _repo.Config.Set("core.attributesFile", attributes);
        var h = Run();
        Assert.Equal(HandoffCodes.BaseCheckedOut, h.Code);
        Assert.Contains("filter", h.Detail, StringComparison.Ordinal);
        Assert.Equal(_start.Sha, MainTip());
        Assert.Equal("a\n", Read("a.txt"));
    }

    [Theory]
    [InlineData("--skip-worktree")]
    [InlineData("--assume-unchanged")]
    public void Run_FlaggedIndexEntry_LeftAsIs(string flag)
    {
        // git hides changes to such a path; libgit2 knows nothing of it. The flag is set by the real git (skipped without it).
        if (Git(Root, "update-index", flag, "keep.txt") is not { Exit: 0 })
            return;
        var h = Run();
        Assert.Equal(HandoffCodes.BaseCheckedOut, h.Code);
        Assert.Contains("assume-unchanged, skip-worktree", h.Detail, StringComparison.Ordinal);
        Assert.Equal(BaseHandoff.Command("main", "kodemancer/s1", fastForward: true), h.Command);
        Assert.Equal(_start.Sha, MainTip());
        Assert.Equal("a\n", Read("a.txt"));
    }

    [Fact]
    public void Run_AutocrlfTrueInLinkedWorktree_WritesCrlf()
    {
        // The shared config's autocrlf reaches a linked worktree's checkout, read natively (never the M2-01 config trap).
        _repo.Config.Set("core.autocrlf", true);
        _repo.Refs.Add("refs/heads/other", _start.Id);
        _repo.Refs.UpdateTarget("HEAD", "refs/heads/other");
        var wt = Path.Combine(_fx.Root, "wt");
        _repo.Worktrees.Add("main", "wt-main", wt, isLocked: false);
        Assert.Equal(HandoffCodes.AdvancedCheckout, Run().Code);
        Assert.Equal("done\r\n"u8.ToArray(), File.ReadAllBytes(Path.Combine(wt, "a.txt")));
        AssertAtTip(wt);
    }

    private static void Walk(Tree tree, List<(string, string)> into)
    {
        foreach (var e in tree)
        {
            if (e.Target is Tree sub)
                Walk(sub, into);
            else
                into.Add((e.Path.Replace('\\', '/'), e.Target.Sha));
        }
    }

    /// <summary>Runs the git CLI with no system or global config; null when git is not installed.</summary>
    private (int Exit, string Output)? Git(string cwd, params string[] args)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = cwd, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args)
            psi.ArgumentList.Add(a);
        psi.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        psi.Environment["GIT_CONFIG_GLOBAL"] = Path.Combine(_fx.Root, "no-global-config");
        psi.Environment["GIT_CEILING_DIRECTORIES"] = _fx.Root;
        try
        {
            using var p = Process.Start(psi)!;
            var stderr = p.StandardError.ReadToEndAsync();
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            return (p.ExitCode, output + stderr.Result);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }
}
