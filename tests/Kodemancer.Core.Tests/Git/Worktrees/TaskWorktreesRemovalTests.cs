using Kodemancer.Core.Git;
using Kodemancer.Core.Git.Worktrees;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Tests.Git.Worktrees;

/// <summary>M3-29 review: a marked removal still checks dirt, the prune fallback, and dropping a DONE task's branch.</summary>
public sealed class TaskWorktreesRemovalTests : IDisposable
{
    private readonly WorktreeFixture _fx = new();

    public void Dispose() => _fx.Dispose();

    private static string Branch => "refs/heads/" + WorktreeLayout.TaskBranch("S1", "T1");

    private static Result<bool, GitError> Refused(GitRepository main, string name) => new GitError(GitCodes.GitFailed, "libgit2 -1: refused");

    private Result<bool, GitError> Remove(Func<GitRepository, string, Result<bool, GitError>>? prune = null) =>
        TaskWorktrees.Remove(_fx.Main, _fx.Layout, "S1", "T1", WorktreeAdmin.DeleteFolder, prune: prune);

    [Fact]
    public void Remove_MarkedButIntactWorktreeWithAChange_IsDirtyAndKeepsEverything_DLV025()
    {
        var wt = _fx.Create();
        File.WriteAllText(wt.Path + ".removing", ""); // a removal began, then stopped (a lock, a kill) with the worktree whole
        File.WriteAllText(Path.Combine(wt.Path, "a.txt"), "edited after the marker\n");

        var removed = Remove();

        Assert.False(removed.IsSuccess);
        Assert.Equal(WorktreeCodes.Dirty, removed.Error.Code);
        Assert.Equal("edited after the marker\n", File.ReadAllText(Path.Combine(wt.Path, "a.txt")));
        Assert.True(Directory.Exists(_fx.AdminDir("S1", "T1")));
        Assert.True(_fx.RefExists(Branch));
        Assert.False(File.Exists(wt.Path + ".removing")); // no longer proven clean: Undo and the sweep must not delete it
    }

    /// <summary>As <c>git switch mine</c> in the worktree: a branch at the same commit, the admin HEAD on it.</summary>
    private void SwitchOffTheTaskBranch()
    {
        _fx.Main.Repo.Refs.Add("refs/heads/mine", _fx.BaseSha);
        File.WriteAllText(Path.Combine(_fx.AdminDir("S1", "T1"), "HEAD"), "ref: refs/heads/mine\n");
    }

    [Fact]
    public void Remove_MarkedWorktreeSwitchedOffItsBranchWithAnEdit_IsDirtyAndKeepsTheFolder_DLV025()
    {
        var wt = _fx.Create();
        File.WriteAllText(wt.Path + ".removing", "");
        SwitchOffTheTaskBranch();
        File.WriteAllText(Path.Combine(wt.Path, "a.txt"), "edited on my branch\n");

        var removed = Remove();

        Assert.False(removed.IsSuccess);
        Assert.Equal(WorktreeCodes.Dirty, removed.Error.Code);
        Assert.Equal("edited on my branch\n", File.ReadAllText(Path.Combine(wt.Path, "a.txt")));
        Assert.True(Directory.Exists(_fx.AdminDir("S1", "T1")));
        Assert.False(File.Exists(wt.Path + ".removing"));
        Assert.True(_fx.RefExists("refs/heads/mine"));
    }

    [Fact]
    public void Remove_MarkedWorktreeSwitchedOffItsBranchAndClean_IsRemovedAndTheOtherBranchKept_M329()
    {
        var wt = _fx.Create();
        File.WriteAllText(wt.Path + ".removing", "");
        SwitchOffTheTaskBranch();

        var removed = Remove();

        Assert.True(removed.IsSuccess, removed.IsSuccess ? null : removed.Error.ToString());
        Assert.False(Directory.Exists(wt.Path));
        Assert.False(Directory.Exists(_fx.AdminDir("S1", "T1")));
        Assert.True(_fx.RefExists("refs/heads/mine"));
    }

    [Fact]
    public void Remove_CommondirGoneWithoutMarker_ReturnsTheErrorAndDeletesNothing_DLV025()
    {
        var wt = _fx.Create();
        File.Delete(Path.Combine(_fx.AdminDir("S1", "T1"), "commondir"));

        var removed = Remove();

        Assert.False(removed.IsSuccess);
        Assert.Equal(GitCodes.NotARepository, removed.Error.Code);
        Assert.True(File.Exists(Path.Combine(wt.Path, "a.txt")));
        Assert.True(Directory.Exists(_fx.AdminDir("S1", "T1")));
        Assert.True(_fx.RefExists(Branch));
        Assert.False(File.Exists(wt.Path + ".removing"));
    }

    [Fact]
    public void Remove_MarkedAndThePruneRefused_DeletesAdminFolderAndBranch_M329()
    {
        var wt = _fx.Create();
        File.WriteAllText(wt.Path + ".removing", "");

        var removed = Remove(Refused);

        Assert.True(removed.IsSuccess, removed.IsSuccess ? null : removed.Error.ToString());
        Assert.False(Directory.Exists(_fx.AdminDir("S1", "T1")));
        Assert.False(Directory.Exists(wt.Path));
        Assert.False(_fx.RefExists(Branch));
        Assert.False(File.Exists(wt.Path + ".removing"));
    }

    [Fact]
    public void Remove_MarkedPruneRefusedAndLocked_IsLockedAndKeepsAdminAndBranch_M329()
    {
        var wt = _fx.Create();
        File.WriteAllText(wt.Path + ".removing", "");
        File.WriteAllText(Path.Combine(_fx.AdminDir("S1", "T1"), "locked"), "kept by the user\n");

        var removed = Remove(Refused);

        Assert.False(removed.IsSuccess);
        Assert.Equal(GitCodes.Locked, removed.Error.Code);
        Assert.True(File.Exists(Path.Combine(_fx.AdminDir("S1", "T1"), "locked")));
        Assert.True(Directory.Exists(wt.Path));
        Assert.True(_fx.RefExists(Branch));
    }

    [Fact]
    public void Remove_LockedWorktreeWithTheRealPrune_IsLockedAndKeepsEverything_M329()
    {
        var wt = _fx.Create();
        File.WriteAllText(Path.Combine(_fx.AdminDir("S1", "T1"), "locked"), "kept by the user\n");

        var removed = TaskWorktrees.Remove(_fx.Main, _fx.Layout, "S1", "T1");

        Assert.False(removed.IsSuccess);
        Assert.Equal(GitCodes.Locked, removed.Error.Code);
        Assert.True(Directory.Exists(_fx.AdminDir("S1", "T1")));
        Assert.True(File.Exists(Path.Combine(wt.Path, "a.txt")));
        Assert.True(_fx.RefExists(Branch));
    }

    [Fact]
    public void DropIntegratedBranch_TipIsTheReviewedCommit_DeletesIt_M329()
    {
        _fx.Main.Repo.Refs.Add(Branch, _fx.BaseSha);

        var dropped = TaskWorktrees.DropIntegratedBranch(_fx.Main, "S1", "T1", _fx.BaseSha);

        Assert.True(dropped.Value);
        Assert.False(_fx.RefExists(Branch));
    }

    [Fact]
    public void DropIntegratedBranch_TipMovedPastTheReviewedCommit_KeepsIt_RCN01()
    {
        _fx.Main.Repo.Refs.Add(Branch, _fx.BaseSha);

        var dropped = TaskWorktrees.DropIntegratedBranch(_fx.Main, "S1", "T1", new string('1', 40));

        Assert.False(dropped.Value);
        Assert.True(_fx.RefExists(Branch));
    }

    [Fact]
    public void DropIntegratedBranch_CheckedOutInARegisteredWorktree_KeepsIt_M329()
    {
        _ = _fx.Create(); // the task branch sits at the base commit, checked out in the task worktree

        var dropped = TaskWorktrees.DropIntegratedBranch(_fx.Main, "S1", "T1", _fx.BaseSha);

        Assert.False(dropped.Value);
        Assert.True(_fx.RefExists(Branch));
    }

    [Fact]
    public void DropIntegratedBranch_BranchAbsent_IsTrue_M329()
    {
        var dropped = TaskWorktrees.DropIntegratedBranch(_fx.Main, "S1", "T1", _fx.BaseSha);

        Assert.True(dropped.Value);
    }
}
