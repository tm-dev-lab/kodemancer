using Kodemancer.Core.Git;
using LibGit2Sharp;

namespace Kodemancer.Core.Tests.Git;

public sealed class GitRefsTests : IDisposable
{
    private const string Branch = "refs/heads/kodemancer/M2";
    private static readonly GitIdentity Who = new("Ana Dev", "ana@example.invalid");
    private readonly GitFixture _fx = new();
    private readonly Repository _repo;
    private readonly Commit _c0;
    private readonly Commit _c1;
    private readonly Commit _c2;

    public GitRefsTests()
    {
        _repo = _fx.Init();
        _c0 = GitFixture.Seed(_repo);
        _c1 = GitFixture.Commit(_repo, new Dictionary<string, string> { ["a.txt"] = "1\n" }, "one", [_c0], null);
        _c2 = GitFixture.Commit(_repo, new Dictionary<string, string> { ["a.txt"] = "2\n" }, "two", [_c0], null);
        _repo.Refs.Add(Branch, _c0.Id);
    }

    public void Dispose()
    {
        _repo.Dispose();
        _fx.Dispose();
    }

    private GitRepository Open() => GitRepository.Open(Path.Combine(_fx.Root, "repo")).Value;

    private string Tip()
    {
        using var fresh = new Repository(Path.Combine(_fx.Root, "repo"));
        return fresh.Refs[Branch].TargetIdentifier;
    }

    [Fact]
    public void NativeGit_LibraryLoadsAndEveryImportResolves()
    {
        Assert.True(NativeGit.TryResolve(out var detail), detail);
        Assert.Contains("git_reference_create_matching", NativeGit.Functions);
        Assert.Contains("git_worktree_prune", NativeGit.Functions);
    }

    [Fact]
    public void AdvanceFromExpected_TipAsExpected_MovesRefAndWritesReflog()
    {
        using var repo = Open();

        var r = GitRefs.AdvanceFromExpected(repo, Branch, _c0.Sha, _c1.Sha, "kodemancer: integrate T01", Who);

        Assert.True(r.IsSuccess, r.ToString());
        Assert.Equal(_c1.Sha, Tip());
        using var fresh = new Repository(Path.Combine(_fx.Root, "repo"));
        var entry = fresh.Refs.Log(Branch).First();
        Assert.Equal("kodemancer: integrate T01", entry.Message);
        Assert.Equal("Ana Dev", entry.Committer.Name); // DLV-084: not libgit2's "unknown"
        Assert.Equal("ana@example.invalid", entry.Committer.Email);
    }

    [Fact]
    public void AdvanceFromExpected_RefMoved_IsBaseMovedAndRefUnchanged()
    {
        using var repo = Open();
        Assert.True(GitRefs.AdvanceFromExpected(repo, Branch, _c0.Sha, _c1.Sha, "first", Who).IsSuccess);

        var r = GitRefs.AdvanceFromExpected(repo, Branch, _c0.Sha, _c2.Sha, "second", Who);

        Assert.Equal(GitCodes.BaseMoved, r.Error.Code);
        Assert.Equal(_c1.Sha, Tip());
    }

    [Fact]
    public void AdvanceFromExpected_PackedRef_StillComparesAndSwaps()
    {
        File.WriteAllText(Path.Combine(_fx.Root, "repo", ".git", "packed-refs"), $"# pack-refs with: peeled fully-peeled sorted \n{_c0.Sha} {Branch}\n");
        File.Delete(Path.Combine(_fx.Root, "repo", ".git", "refs", "heads", "kodemancer", "M2"));
        using var repo = Open();

        Assert.Equal(GitCodes.BaseMoved, GitRefs.AdvanceFromExpected(repo, Branch, _c1.Sha, _c2.Sha, "m", Who).Error.Code);
        Assert.True(GitRefs.AdvanceFromExpected(repo, Branch, _c0.Sha, _c2.Sha, "m", Who).IsSuccess);
        Assert.Equal(_c2.Sha, Tip());
    }

    [Fact]
    public void AdvanceFromExpected_AbsentExpected_CreatesOnlyIfMissing()
    {
        using var repo = Open();
        const string created = "refs/heads/kodemancer/M3";

        Assert.True(GitRefs.AdvanceFromExpected(repo, created, GitRefs.Absent, _c1.Sha, "create", Who).IsSuccess);
        Assert.Equal(GitCodes.BaseMoved, GitRefs.AdvanceFromExpected(repo, created, GitRefs.Absent, _c2.Sha, "again", Who).Error.Code);
        Assert.Equal(GitCodes.BaseMoved, GitRefs.AdvanceFromExpected(repo, Branch, GitRefs.Absent, _c2.Sha, "exists", Who).Error.Code);
        Assert.Equal(GitCodes.NotFound,
            GitRefs.AdvanceFromExpected(repo, "refs/heads/kodemancer/M4", _c0.Sha, _c2.Sha, "missing", Who).Error.Code);
        Assert.Equal(_c0.Sha, Tip());
    }

    [Fact]
    public void AdvanceFromExpected_StaleRefLock_IsGitLockedNotAnException()
    {
        var lockFile = Path.Combine(_fx.Root, "repo", ".git", "refs", "heads", "kodemancer", "M2.lock");
        File.WriteAllText(lockFile, "");
        using var repo = Open();

        var r = GitRefs.AdvanceFromExpected(repo, Branch, _c0.Sha, _c1.Sha, "m", Who);

        Assert.Equal(GitCodes.Locked, r.Error.Code);
        Assert.Equal(_c0.Sha, Tip());
        Assert.True(File.Exists(lockFile)); // clearing stale locks is M2-03's job
    }

    [Theory]
    [InlineData("kodemancer/M2")]
    [InlineData("refs/heads/a..b")]
    [InlineData("refs/heads/-x")]
    [InlineData("refs/heads/x.lock")]
    public void AdvanceFromExpected_InvalidRef_RefusedBeforeGit_DLV007(string refName)
    {
        using var repo = Open();
        Assert.Equal(GitCodes.InvalidArgument, GitRefs.AdvanceFromExpected(repo, refName, _c0.Sha, _c1.Sha, "m", Who).Error.Code);
    }

    [Fact]
    public void PruneWorktree_FolderGone_RemovesAdminData()
    {
        _repo.Branches.Add("task", _c0);
        var wtPath = Path.Combine(_fx.Root, "wt");
        _repo.Worktrees.Add("task", "wt", wtPath, false);
        Directory.Delete(wtPath, recursive: true);
        using var repo = Open();

        var r = GitRefs.PruneWorktree(repo, "wt");

        Assert.True(r.IsSuccess, r.ToString());
        Assert.False(Directory.Exists(Path.Combine(_fx.Root, "repo", ".git", "worktrees", "wt")));
    }

    [Fact]
    public void PruneWorktree_StillValid_IsRefusedAndKept_DLV025()
    {
        _repo.Branches.Add("task", _c0);
        var wtPath = Path.Combine(_fx.Root, "wt");
        _repo.Worktrees.Add("task", "wt", wtPath, false);
        using var repo = Open();

        var r = GitRefs.PruneWorktree(repo, "wt");

        Assert.Equal(GitCodes.WorktreeStillValid, r.Error.Code);
        Assert.True(Directory.Exists(Path.Combine(_fx.Root, "repo", ".git", "worktrees", "wt")));
        Assert.True(File.Exists(Path.Combine(wtPath, "a.txt")));
    }

    [Fact]
    public void PruneWorktree_LockedWithoutGitdir_IsNotDeleted_M214()
    {
        _repo.Branches.Add("task", _c0);
        var wtPath = Path.Combine(_fx.Root, "wt");
        _repo.Worktrees.Add("task", "wt", wtPath, false);
        Directory.Delete(wtPath, recursive: true);
        var admin = Path.Combine(_fx.Root, "repo", ".git", "worktrees", "wt");
        File.Delete(Path.Combine(admin, "gitdir"));
        File.WriteAllText(Path.Combine(admin, "locked"), "someone else's\n");
        using var repo = Open();

        var r = GitRefs.PruneWorktree(repo, "wt");

        Assert.False(r.IsSuccess);
        Assert.True(File.Exists(Path.Combine(admin, "locked")));
    }

    [Fact]
    public void PruneWorktree_Unknown_IsNotFound()
    {
        using var repo = Open();
        Assert.Equal(GitCodes.NotFound, GitRefs.PruneWorktree(repo, "nope").Error.Code);
    }

    [Fact]
    public void Validation_RefsAndShas_DLV007()
    {
        Assert.True(GitNames.IsValidRefName("refs/heads/kodemancer-task/M2/T01"));
        Assert.False(GitNames.IsValidRefName("refs/heads/.hidden"));
        Assert.False(GitNames.IsValidRefName("refs/heads/a b"));
        Assert.False(GitNames.IsValidRefName(null));
        Assert.True(GitNames.IsValidSha(_c0.Sha));
        Assert.False(GitNames.IsValidSha(_c0.Sha.ToUpperInvariant()));
        Assert.False(GitNames.IsValidSha(_c0.Sha[..39]));
    }
}
