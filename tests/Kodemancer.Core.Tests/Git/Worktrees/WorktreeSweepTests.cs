using System.Collections.Concurrent;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Git.Worktrees;
using LibGit2Sharp;

namespace Kodemancer.Core.Tests.Git.Worktrees;

public sealed class WorktreeSweepTests : IDisposable
{
    private readonly WorktreeFixture _fx = new();

    public void Dispose() => _fx.Dispose();

    [Fact]
    public void Run_RegisteredValidWorktree_IsNotAnOrphan()
    {
        var wt = _fx.Create();

        var report = WorktreeSweep.Run(_fx.Main, _fx.Layout).Value;

        Assert.Empty(report.Pruned);
        Assert.Empty(report.Removed);
        Assert.Empty(report.Kept);
        Assert.True(File.Exists(Path.Combine(wt.Path, "a.txt")));
    }

    [Fact]
    public void Run_FolderGone_PrunesAdminNatively_DLV026()
    {
        var wt = _fx.Create();
        WorktreeAdmin.DeleteFolder(wt.Path);

        var report = WorktreeSweep.Run(_fx.Main, _fx.Layout).Value;

        Assert.Equal([wt.Path], report.Pruned);
        Assert.False(Directory.Exists(_fx.AdminDir("S1", "T1")));
        Assert.True(_fx.RefExists("refs/heads/kodemancer-task/S1/T1")); // the branch (the work) is kept
    }

    [Fact]
    public void Run_PruneRefused_FolderStaysRegisteredAndIsNotDeleted()
    {
        var wt = _fx.Create();
        File.Delete(Path.Combine(wt.Path, ".git"));
        File.WriteAllText(Path.Combine(_fx.AdminDir("S1", "T1"), "locked"), "kept by the user\n"); // libgit2 never prunes a locked worktree
        File.WriteAllText(wt.Path + ".removing", "");

        var report = WorktreeSweep.Run(_fx.Main, _fx.Layout).Value;

        Assert.Equal([wt.Path], report.Failed);
        Assert.Empty(report.Removed);
        Assert.True(File.Exists(Path.Combine(wt.Path, "a.txt")));
    }

    [Fact]
    public void Run_UserWorktreeOutsideRoot_IsNeverPruned()
    {
        var outside = Path.Combine(_fx.Root, "user-wt");
        using (var repo = new Repository(_fx.RepoPath))
        {
            repo.Branches.Add("user", repo.Head.Tip);
            repo.Worktrees.Add("user", "userwt", outside, false);
        }

        WorktreeAdmin.DeleteFolder(outside);

        var report = WorktreeSweep.Run(_fx.Main, _fx.Layout).Value;

        Assert.Empty(report.Pruned);
        Assert.True(Directory.Exists(Path.Combine(_fx.Main.GitDir, "worktrees", "userwt")));
    }

    [Fact]
    public void Run_OrphanWithoutRemovalMarker_IsKeptWithItsWork_DLV026()
    {
        var orphan = _fx.Layout.TaskPath("S1", "T9");
        Directory.CreateDirectory(orphan);
        File.WriteAllText(Path.Combine(orphan, "work.txt"), "maybe unsaved\n");

        var report = WorktreeSweep.Run(_fx.Main, _fx.Layout).Value;

        Assert.Equal([orphan], report.Kept);
        Assert.True(File.Exists(Path.Combine(orphan, "work.txt")));
    }

    [Fact]
    public void Run_MarkerOfACreateKilledInsideAdd_DropsAddsStrayBranchSoTheTaskCanBeCreated_M214()
    {
        var name = WorktreeLayout.AdminName("S1", "T1");
        Directory.CreateDirectory(_fx.Layout.SpecDir("S1"));
        File.WriteAllText(_fx.Layout.TaskPath("S1", "T1") + ".removing", ""); // killed before Add made the folder
        using (var repo = new Repository(_fx.RepoPath))
            repo.Branches.Add(name, repo.Head.Tip); // but after it made its stray branch

        _ = WorktreeSweep.Run(_fx.Main, _fx.Layout).Value;

        Assert.False(_fx.RefExists("refs/heads/" + name));
        Assert.False(_fx.Create().Attached); // no worktree_name_taken
    }

    [Fact]
    public void Run_MarkedOrphan_IsRemovedWithMarkerAndEmptySpecFolder_DLV027()
    {
        var orphan = _fx.Layout.TaskPath("S1", "T9");
        Directory.CreateDirectory(Path.Combine(orphan, "sub"));
        File.WriteAllText(Path.Combine(orphan, "sub", "left.txt"), "left by a held file\n");
        File.WriteAllText(orphan + ".removing", "");
        File.WriteAllText(_fx.Layout.TaskPath("S1", "T8") + ".removing", ""); // stale marker without folder

        var report = WorktreeSweep.Run(_fx.Main, _fx.Layout).Value;

        Assert.Equal([orphan], report.Removed);
        Assert.False(Directory.Exists(_fx.Layout.SpecDir("S1")));
    }

    [Fact]
    public void Run_LinkInsideRoot_IsKeptAndItsTargetUntouched_DLV026()
    {
        var outside = Path.Combine(_fx.Root, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "precious.txt"), "x\n");
        var link = _fx.Layout.TaskPath("S1", "T9");
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        if (!TryLink(link, outside))
            return; // Windows without the symlink privilege: covered on ci/M2-03 with a junction-capable runner
        File.WriteAllText(link + ".removing", "");

        var report = WorktreeSweep.Run(_fx.Main, _fx.Layout).Value;

        Assert.Equal([link], report.Kept);
        Assert.True(File.Exists(Path.Combine(outside, "precious.txt")));
    }

    [Fact]
    public void ClearStaleLocks_WithTakeoverProof_ClearsOnlyAppOwnedLocksOfTheSpec()
    {
        var wt = _fx.Create();
        var admin = _fx.AdminDir("S1", "T1");
        var heads = Path.Combine(_fx.Main.GitDir, "refs", "heads");
        Directory.CreateDirectory(Path.Combine(heads, "kodemancer-task", "S1"));
        Directory.CreateDirectory(Path.Combine(heads, "kodemancer"));
        string[] owned = [Path.Combine(admin, "index.lock"), Path.Combine(heads, "kodemancer-task", "S1", "T1.lock"), Path.Combine(heads, "kodemancer", "S1.lock")];
        string[] foreign = [Path.Combine(_fx.Main.GitDir, "index.lock"), Path.Combine(heads, "kodemancer-x.lock"), Path.Combine(heads, "kodemancer", "S2.lock")];
        foreach (var f in owned.Concat(foreign))
            File.WriteAllText(f, "");

        var cleared = WorktreeSweep.ClearStaleLocks(_fx.Main, _fx.Layout, TakeOver("S1")).Value;

        Assert.Equal(owned.Order(), cleared.Order());
        Assert.All(owned, f => Assert.False(File.Exists(f)));
        Assert.All(foreign, f => Assert.True(File.Exists(f)));
        Assert.True(Directory.Exists(wt.Path));
    }

    [Fact]
    public void ClearStaleLocks_StaleLockOfAddsStrayBranch_IsClearedButALookAlikeUserLockIsNot_M228()
    {
        var name = WorktreeLayout.AdminName("S1", "T3");
        Directory.CreateDirectory(_fx.Layout.SpecDir("S1"));
        File.WriteAllText(_fx.Layout.TaskPath("S1", "T3") + ".removing", ""); // killed inside Add
        using (var repo = new Repository(_fx.RepoPath))
            repo.Branches.Add(name, repo.Head.Tip); // after it made its stray branch
        var heads = Path.Combine(_fx.Main.GitDir, "refs", "heads");
        var owned = Path.Combine(heads, name + ".lock");
        var packed = Path.Combine(_fx.Main.GitDir, "packed-refs.lock");
        string[] foreign = [Path.Combine(heads, "S1_T3_000000000000.lock"), Path.Combine(heads, WorktreeLayout.AdminName("S2", "T3") + ".lock"),
            Path.Combine(heads, name + "x.lock"), packed];
        foreach (var f in foreign.Append(owned))
            File.WriteAllText(f, "");

        var cleared = WorktreeSweep.ClearStaleLocks(_fx.Main, _fx.Layout, TakeOver("S1")).Value;

        Assert.Equal([owned], cleared);
        Assert.All(foreign, f => Assert.True(File.Exists(f)));
        File.Delete(packed);
        _ = WorktreeSweep.Run(_fx.Main, _fx.Layout).Value; // the marker's stray branch is no longer git_locked
        Assert.False(_fx.RefExists("refs/heads/" + name));
        Assert.False(_fx.Create().Attached);
    }

    /// <summary>A real takeover: the first holder's process "dies", the second acquire takes the lock over.</summary>
    private StaleRunTakeover TakeOver(string spec)
    {
        var live = new ConcurrentDictionary<int, DateTimeOffset>();
        var path = Path.Combine(_fx.Root, "state", spec + ".lock");
        live[1] = DateTimeOffset.UnixEpoch.AddDays(1);
        _ = RunLock.Acquire(path, new Probe(1, live)).Value;
        live.TryRemove(1, out _);
        live[2] = DateTimeOffset.UnixEpoch.AddDays(2);
        using var second = RunLock.Acquire(path, new Probe(2, live)).Value;
        Assert.NotNull(second.Takeover);
        return second.Takeover;
    }

    private sealed class Probe(int pid, ConcurrentDictionary<int, DateTimeOffset> live) : IProcessProbe
    {
        public int CurrentPid => pid;

        public DateTimeOffset? StartTimeOf(int other) => live.TryGetValue(other, out var t) ? t : null;
    }

    private static bool TryLink(string link, string target)
    {
        try
        {
            Directory.CreateSymbolicLink(link, target);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
