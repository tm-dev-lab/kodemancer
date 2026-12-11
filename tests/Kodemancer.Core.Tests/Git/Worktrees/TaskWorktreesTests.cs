using System.Diagnostics;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Git;
using Kodemancer.Core.Git.Worktrees;
using LibGit2Sharp;

namespace Kodemancer.Core.Tests.Git.Worktrees;

public sealed class TaskWorktreesTests : IDisposable
{
    private readonly WorktreeFixture _fx = new();

    public void Dispose() => _fx.Dispose();

    [Fact]
    public void Layout_PathsBranchesAndAdminName_FollowThePlan()
    {
        var expectedRoot = Path.Combine(_fx.DataRoot, "Kodemancer", "worktrees", _fx.Layout.RepoHash);
        Assert.Equal(WorktreeLayout.Canonical(expectedRoot), _fx.Layout.RepoRoot);
        Assert.Matches("^[0-9a-f]{12}$", _fx.Layout.RepoHash);
        Assert.Equal(_fx.Layout.RepoHash, WorktreeLayout.For(_fx.Main, _fx.DataRoot).Value.RepoHash);
        Assert.Equal(Path.Combine(_fx.Layout.RepoRoot, "S1", "T1"), _fx.Layout.TaskPath("S1", "T1"));
        Assert.Equal("kodemancer-task/S1/T1", WorktreeLayout.TaskBranch("S1", "T1"));
        Assert.Equal("kodemancer/S1", WorktreeLayout.IntegrationBranch("S1"));
        var longId = new string('x', DeliveryIds.MaxLength);
        Assert.True(DeliveryIds.IsValid(WorktreeLayout.AdminName(longId, longId)));
        Assert.NotEqual(WorktreeLayout.AdminName("a_b", "c"), WorktreeLayout.AdminName("a", "b_c"));
    }

    [Fact]
    public void Create_FreshTask_ChecksOutTaskBranchWithPinsAndNoStrayBranch_DLV089()
    {
        var wt = _fx.Create();

        Assert.False(wt.Attached);
        Assert.Equal("b1\nb2\n", File.ReadAllText(Path.Combine(wt.Path, "src", "deep", "b.txt")));
        using (var w = new Repository(wt.Path))
            Assert.Equal("refs/heads/kodemancer-task/S1/T1", w.Head.CanonicalName);
        Assert.False(_fx.RefExists("refs/heads/" + wt.AdminName)); // M2-01: Add's stray branch is deleted
        Assert.Contains("worktreeConfig = true", File.ReadAllText(Path.Combine(_fx.Main.GitDir, "config")), StringComparison.Ordinal);
        foreach (var file in new[] { "config.worktree", "config" })
        {
            var text = File.ReadAllText(Path.Combine(_fx.AdminDir("S1", "T1"), file));
            Assert.Contains("autocrlf = false", text, StringComparison.Ordinal);
            Assert.Contains("longpaths = true", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Create_SharedConfigAutocrlfTrue_WorktreeBytesExactAndTreeEqualsHead_DLV089()
    {
        File.AppendAllText(Path.Combine(_fx.Main.GitDir, "config"), "[core]\n\tautocrlf = true\n");

        var wt = _fx.Create();

        // The second checkout applied the pin: LF on disk in a subfolder, even under autocrlf=true.
        Assert.Equal("b1\nb2\n"u8.ToArray(), File.ReadAllBytes(Path.Combine(wt.Path, "src", "deep", "b.txt")));
        foreach (var f in Directory.EnumerateFiles(wt.Path, "*.txt", SearchOption.AllDirectories))
            File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddMinutes(5)); // defeat the stat cache
        using (var w = GitRepository.Open(wt.Path).Value)
            Assert.Empty(GitStatus.Read(w).Value);
        // A CRLF file staged in the worktree is stored as written (autocrlf=false), and the pin survives staging.
        File.WriteAllBytes(Path.Combine(wt.Path, "crlf.txt"), "x\r\ny\r\n"u8.ToArray());
        Assert.True(GitStaging.StageAll(wt.Path).IsSuccess);
        using var repo = new Repository(wt.Path);
        Assert.Equal("x\r\ny\r\n", ((Blob)repo.Lookup(repo.Index["crlf.txt"].Id)).GetContentText());
        repo.Index.Remove("crlf.txt");
        repo.Index.Write();
        Assert.Equal(repo.Head.Tip.Tree.Id, repo.ObjectDatabase.CreateTree(repo.Index).Id);
    }

    [Fact]
    public void Create_GitAttributesAndDotFolder_AreHonouredAfterTheSecondCheckout_DLV089()
    {
        using var fx = new WorktreeFixture(new Dictionary<string, string>
        {
            [".gitattributes"] = "*.bat eol=crlf\n", ["run.bat"] = "@echo off\nexit /b 0\n", [".config/x.txt"] = "x\n",
        });

        var wt = fx.Create();

        Assert.Equal("@echo off\r\nexit /b 0\r\n", File.ReadAllText(Path.Combine(wt.Path, "run.bat")));
        Assert.Equal("x\n", File.ReadAllText(Path.Combine(wt.Path, ".config", "x.txt")));
        Assert.True(File.Exists(Path.Combine(wt.Path, ".gitattributes")));
        using var w = GitRepository.Open(wt.Path).Value;
        Assert.Empty(GitStatus.Read(w).Value);
    }

    [Fact]
    public void Create_PathOver300Chars_ChecksOutAndStaysClean_DLV089()
    {
        var rel = string.Join("/", Enumerable.Range(0, 5).Select(i => $"segment{i}_" + new string('x', 40))) + "/deep_" + new string('y', 30) + ".txt";
        using var fx = new WorktreeFixture(new Dictionary<string, string> { [rel] = "deep\n" }, longPaths: true);

        var wt = fx.Create();

        var full = Path.Combine(wt.Path, rel);
        Assert.True(full.Length > 300, $"{full.Length}");
        Assert.Equal("deep\n", File.ReadAllText(full));
        using var w = GitRepository.Open(wt.Path).Value;
        Assert.Empty(GitStatus.Read(w).Value);
    }

    [Fact]
    public void Create_MarkerLeftByAKilledCreate_RebuildsInsteadOfAttaching()
    {
        var first = _fx.Create();
        File.Delete(Path.Combine(first.Path, "a.txt")); // killed between emptying the folder and the second checkout
        File.WriteAllText(first.Path + ".removing", "");
        using (var repo = new Repository(_fx.RepoPath))
            repo.Branches.Add(first.AdminName, repo.Head.Tip); // and before the stray branch was deleted

        var again = _fx.Create();

        Assert.False(again.Attached);
        Assert.Equal("a\n", File.ReadAllText(Path.Combine(again.Path, "a.txt")));
        Assert.False(File.Exists(first.Path + ".removing"));
        Assert.False(_fx.RefExists("refs/heads/" + first.AdminName));
    }

    [Fact]
    public void Remove_KilledInsideAdd_DropsTheDebrisInsteadOfRefusingThePrune_M214()
    {
        var first = _fx.Create();
        File.Delete(Path.Combine(first.Path, "a.txt"));
        File.WriteAllText(first.Path + ".removing", "");
        using (var repo = new Repository(_fx.RepoPath))
            repo.Branches.Add(first.AdminName, repo.Head.Tip);
        // Still on Add's stray branch: not registered as the task's worktree, yet a plain prune sees a valid one.
        File.WriteAllText(Path.Combine(_fx.Main.GitDir, "worktrees", first.AdminName, "HEAD"), $"ref: refs/heads/{first.AdminName}\n");

        var removed = TaskWorktrees.Remove(_fx.Main, _fx.Layout, "S1", "T1");

        Assert.True(removed.IsSuccess, removed.IsSuccess ? null : removed.Error.ToString());
        Assert.False(Directory.Exists(first.Path));
        Assert.False(File.Exists(first.Path + ".removing"));
        Assert.False(Directory.Exists(Path.Combine(_fx.Main.GitDir, "worktrees", first.AdminName)));
        Assert.False(_fx.RefExists("refs/heads/" + first.AdminName));
        Assert.False(_fx.RefExists("refs/heads/" + first.Branch));
    }

    [Fact]
    public void Remove_AdminWithoutGitdirAndFolderGone_PrunesItInsteadOfFailingForever_M214()
    {
        var first = _fx.Create();
        Directory.Delete(first.Path, recursive: true);
        File.Delete(Path.Combine(_fx.AdminDir("S1", "T1"), "gitdir")); // a kill inside a prune (or inside Add)

        var removed = TaskWorktrees.Remove(_fx.Main, _fx.Layout, "S1", "T1");

        Assert.True(removed.IsSuccess, removed.IsSuccess ? null : removed.Error.ToString());
        Assert.False(Directory.Exists(_fx.AdminDir("S1", "T1")));
        Assert.False(_fx.RefExists("refs/heads/" + first.Branch));
    }

    [Fact]
    public void Remove_KilledInsidePruneWithCommondirGone_FinishesTheRemoval_M329()
    {
        var first = _fx.Create();
        File.WriteAllText(first.Path + ".removing", ""); // the removal began on a clean worktree
        File.Delete(Path.Combine(_fx.AdminDir("S1", "T1"), "commondir")); // NTFS deletes it before gitdir and HEAD

        var removed = TaskWorktrees.Remove(_fx.Main, _fx.Layout, "S1", "T1");

        Assert.True(removed.IsSuccess, removed.IsSuccess ? null : removed.Error.ToString());
        Assert.False(Directory.Exists(first.Path));
        Assert.False(Directory.Exists(_fx.AdminDir("S1", "T1")));
        Assert.False(_fx.RefExists("refs/heads/" + first.Branch));
    }

    [Fact]
    public void Create_Again_AttachesAndKeepsWork_DLV021()
    {
        var first = _fx.Create();
        File.WriteAllText(Path.Combine(first.Path, "work.txt"), "unsaved\n");

        var again = _fx.Create();

        Assert.True(again.Attached);
        Assert.Equal(first.Path, again.Path);
        Assert.Equal("unsaved\n", File.ReadAllText(Path.Combine(first.Path, "work.txt")));
    }

    [Fact]
    public void Create_ExistingBranchAhead_IsCheckedOutWithoutReset_DLV021()
    {
        string ahead;
        using (var repo = new Repository(_fx.RepoPath))
        {
            var c = GitFixture.Commit(repo, new Dictionary<string, string> { ["a.txt"] = "task\n" }, "work", [repo.Head.Tip], "refs/heads/kodemancer-task/S1/T1");
            ahead = c.Sha;
        }

        var wt = _fx.Create();

        Assert.Equal("task\n", File.ReadAllText(Path.Combine(wt.Path, "a.txt")));
        using var w = new Repository(wt.Path);
        Assert.Equal(ahead, w.Head.Tip.Sha);
    }

    [Fact]
    public void Create_PlainFolderAtPath_IsRefused_DLV021()
    {
        var path = _fx.Layout.TaskPath("S1", "T1");
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, "x.txt"), "not a worktree\n");

        var r = TaskWorktrees.CreateOrAttach(_fx.Main, _fx.Layout, "S1", "T1", _fx.BaseSha, WorktreeFixture.Identity);

        Assert.Equal(WorktreeCodes.PathOccupied, r.Error.Code);
        Assert.False(_fx.RefExists("refs/heads/kodemancer-task/S1/T1"));
    }

    [Fact]
    public void Create_SpecFolderIsALinkOutsideTheRoot_IsRefused_DLV026()
    {
        var outside = Directory.CreateDirectory(Path.Combine(_fx.Root, "outside")).FullName;
        Directory.CreateDirectory(_fx.Layout.RepoRoot);
        try
        {
            Directory.CreateSymbolicLink(_fx.Layout.SpecDir("S1"), outside);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return; // Windows without the symlink privilege
        }

        var r = TaskWorktrees.CreateOrAttach(_fx.Main, _fx.Layout, "S1", "T1", _fx.BaseSha, WorktreeFixture.Identity);

        Assert.Equal(WorktreeCodes.PathOccupied, r.Error.Code);
        Assert.Empty(Directory.EnumerateFileSystemEntries(outside));
    }

    [Fact]
    public void Create_BranchCheckedOutInMain_IsRefused_DLV021()
    {
        using (var repo = new Repository(_fx.RepoPath))
        {
            repo.Branches.Add("kodemancer-task/S1/T1", repo.Head.Tip);
            repo.Refs.UpdateTarget("HEAD", "refs/heads/kodemancer-task/S1/T1");
        }

        var r = TaskWorktrees.CreateOrAttach(_fx.Main, _fx.Layout, "S1", "T1", _fx.BaseSha, WorktreeFixture.Identity);

        Assert.Equal(WorktreeCodes.BranchCheckedOut, r.Error.Code);
        Assert.False(Directory.Exists(_fx.Layout.TaskPath("S1", "T1")));
    }

    [Fact]
    public void Create_UnbornBase_IsRefused()
    {
        using var unborn = new WorktreeFixture(seed: false);

        var r = TaskWorktrees.CreateOrAttach(unborn.Main, unborn.Layout, "S1", "T1", unborn.BaseSha, WorktreeFixture.Identity);

        Assert.Equal(WorktreeCodes.UnbornBase, r.Error.Code);
    }

    [Fact]
    public void Create_BranchNamedLikeAdminExists_IsRefusedAndKept()
    {
        var name = WorktreeLayout.AdminName("S1", "T1");
        using (var repo = new Repository(_fx.RepoPath))
            repo.Branches.Add(name, repo.Head.Tip);

        var r = TaskWorktrees.CreateOrAttach(_fx.Main, _fx.Layout, "S1", "T1", _fx.BaseSha, WorktreeFixture.Identity);

        Assert.Equal(WorktreeCodes.NameTaken, r.Error.Code);
        Assert.True(_fx.RefExists("refs/heads/" + name));
    }

    [Fact]
    public void Create_FolderDeletedButRegistered_PrunesAndRecreates()
    {
        var wt = _fx.Create();
        WorktreeAdmin.DeleteFolder(wt.Path);

        var again = _fx.Create();

        Assert.False(again.Attached);
        Assert.True(File.Exists(Path.Combine(again.Path, "a.txt")));
    }

    [Fact]
    public void Remove_Clean_RemovesWorktreeThenBranchAndEmptySpecFolder_DLV028()
    {
        var wt = _fx.Create();

        var r = TaskWorktrees.Remove(_fx.Main, _fx.Layout, "S1", "T1");

        Assert.True(r.IsSuccess, r.IsSuccess ? "" : r.Error.ToString());
        Assert.False(Directory.Exists(wt.Path));
        Assert.False(Directory.Exists(_fx.AdminDir("S1", "T1")));
        Assert.False(_fx.RefExists("refs/heads/kodemancer-task/S1/T1"));
        Assert.False(Directory.Exists(_fx.Layout.SpecDir("S1")));
    }

    [Theory]
    [InlineData("a.txt")]
    [InlineData("untracked.txt")]
    public void Remove_Dirty_KeepsWorktreeAndBranch_DLV025(string file)
    {
        var wt = _fx.Create();
        File.WriteAllText(Path.Combine(wt.Path, file), "changed\n");

        var r = TaskWorktrees.Remove(_fx.Main, _fx.Layout, "S1", "T1");

        Assert.Equal(WorktreeCodes.Dirty, r.Error.Code);
        Assert.Equal([file], r.Error.Paths);
        Assert.Equal("changed\n", File.ReadAllText(Path.Combine(wt.Path, file)));
        Assert.True(Directory.Exists(_fx.AdminDir("S1", "T1")));
        Assert.True(_fx.RefExists("refs/heads/kodemancer-task/S1/T1"));
    }

    [Fact]
    public void Remove_StateFolderChangesOnly_IsClean_DLV025()
    {
        var wt = _fx.Create();
        Directory.CreateDirectory(Path.Combine(wt.Path, ".kodemancer", "state"));
        File.WriteAllText(Path.Combine(wt.Path, ".kodemancer", "state", "S1.json"), "{}");

        Assert.True(TaskWorktrees.Remove(_fx.Main, _fx.Layout, "S1", "T1").IsSuccess);
    }

    [Fact]
    public void Remove_FolderDeleteFails_CleanupIncompleteThenSweepRemovesIt_DLV027()
    {
        var wt = _fx.Create();
        var calls = 0;

        var r = TaskWorktrees.Remove(_fx.Main, _fx.Layout, "S1", "T1", deleteFolder: p =>
        {
            calls++;
            File.Delete(Path.Combine(p, "a.txt")); // partial delete, as a held file on Windows leaves it
            throw new IOException("held");
        });

        Assert.Equal(WorktreeCodes.CleanupIncomplete, r.Error.Code);
        Assert.Equal(4, calls);
        Assert.True(Directory.Exists(wt.Path));
        Assert.False(Directory.Exists(_fx.AdminDir("S1", "T1")));
        Assert.False(_fx.RefExists("refs/heads/kodemancer-task/S1/T1"));

        var sweep = WorktreeSweep.Run(_fx.Main, _fx.Layout).Value;

        Assert.Equal([wt.Path], sweep.Removed);
        Assert.False(Directory.Exists(_fx.Layout.SpecDir("S1")));
    }

    [Fact]
    public void Remove_UnregisteredFolder_IsKeptAsUnverified_DLV026()
    {
        var path = _fx.Layout.TaskPath("S1", "T1");
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, "mine.txt"), "x\n");

        var r = TaskWorktrees.Remove(_fx.Main, _fx.Layout, "S1", "T1");

        Assert.Equal(WorktreeCodes.Unverified, r.Error.Code);
        Assert.True(File.Exists(Path.Combine(path, "mine.txt")));
    }

    /// <summary>Optional: the git CLI reads config.worktree in the worktree and the user's own value in the main checkout.</summary>
    [Fact]
    public void Create_GitCliReadsWorktreePin_WhenGitIsInstalled()
    {
        File.AppendAllText(Path.Combine(_fx.Main.GitDir, "config"), "[core]\n\tautocrlf = true\n");
        var wt = _fx.Create();
        if (Git(wt.Path, "--version") is null)
            return; // git CLI absent: nothing to check
        Assert.Equal("false", Git(wt.Path, "config", "core.autocrlf"));
        Assert.Equal("true", Git(wt.Path, "config", "core.longpaths"));
        Assert.Equal("true", Git(_fx.RepoPath, "config", "core.autocrlf"));
        Assert.Equal("", Git(wt.Path, "status", "--porcelain"));
    }

    private string? Git(string cwd, params string[] args)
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
            var output = p.StandardOutput.ReadToEnd().Trim();
            p.WaitForExit();
            return output;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }
}
