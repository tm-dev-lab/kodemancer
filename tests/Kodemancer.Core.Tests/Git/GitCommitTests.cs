using Kodemancer.Core.Git;
using Kodemancer.Core.Tests.Git.Worktrees;
using LibGit2Sharp;

namespace Kodemancer.Core.Tests.Git;

/// <summary>DLV-022: leftovers are committed only in the task worktree, on its branch, from its tip.</summary>
public sealed class GitCommitTests : IDisposable
{
    private static readonly DateTimeOffset When = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
    private readonly WorktreeFixture _fx = new();

    public void Dispose() => _fx.Dispose();

    private static Kodemancer.Core.Models.Result<string?, GitError> Commit(string path, string branch = "refs/heads/kodemancer-task/S1/T1") =>
        GitCommit.CommitLeftovers(path, branch, "chore(S1): T1 - executor leftovers", WorktreeFixture.Identity, When);

    [Fact]
    public void CommitLeftovers_ChangedWorktree_CommitsOnTheTaskBranch_DLV022()
    {
        var wt = _fx.Create();
        File.WriteAllText(Path.Combine(wt.Path, "new.txt"), "n\n");
        File.WriteAllText(Path.Combine(wt.Path, "a.txt"), "changed\n");
        File.Delete(Path.Combine(wt.Path, "src", "deep", "b.txt"));

        var sha = Commit(wt.Path).Value;

        Assert.NotNull(sha);
        using var repo = new Repository(_fx.RepoPath);
        var tip = repo.Branches["kodemancer-task/S1/T1"].Tip;
        Assert.Equal(sha, tip.Sha);
        Assert.Equal("chore(S1): T1 - executor leftovers", tip.Message);
        Assert.Equal(_fx.BaseSha, Assert.Single(tip.Parents).Sha);
        Assert.Equal("Fixture", tip.Author.Name);
        Assert.NotNull(tip["new.txt"]);
        Assert.Null(tip["src/deep/b.txt"]);
        Assert.Equal(_fx.BaseSha, repo.Head.Tip.Sha); // the user's checkout never moves
        using var w = GitRepository.Open(wt.Path).Value;
        Assert.Empty(GitStatus.Read(w).Value);
    }

    [Fact]
    public void CommitLeftovers_SharedAutocrlfTrue_KeepsBytesExact_DLV089()
    {
        File.AppendAllText(Path.Combine(_fx.Main.GitDir, "config"), "[core]\n\tautocrlf = true\n");
        var wt = _fx.Create();
        File.WriteAllBytes(Path.Combine(wt.Path, "crlf.txt"), "x\r\ny\r\n"u8.ToArray());
        File.WriteAllBytes(Path.Combine(wt.Path, "lf.txt"), "x\ny\n"u8.ToArray());

        var sha = Commit(wt.Path).Value;

        using (var repo = new Repository(_fx.RepoPath))
        {
            var tip = repo.Lookup<LibGit2Sharp.Commit>(sha);
            Assert.Equal("x\r\ny\r\n"u8.ToArray(), Bytes((Blob)tip["crlf.txt"].Target));
            Assert.Equal("x\ny\n"u8.ToArray(), Bytes((Blob)tip["lf.txt"].Target));
        }
        using var w = GitRepository.Open(wt.Path).Value;
        Assert.Empty(GitStatus.Read(w).Value);
    }

    private static byte[] Bytes(Blob blob)
    {
        using var s = blob.GetContentStream();
        using var m = new MemoryStream();
        s.CopyTo(m);
        return m.ToArray();
    }

    [Fact]
    public void CommitLeftovers_CleanWorktree_CommitsNothing()
    {
        var wt = _fx.Create();

        Assert.Null(Commit(wt.Path).Value);
        using var repo = new Repository(_fx.RepoPath);
        Assert.Equal(_fx.BaseSha, repo.Branches["kodemancer-task/S1/T1"].Tip.Sha);
    }

    [Fact]
    public void CommitLeftovers_MainCheckout_IsRefused_DLV022()
    {
        File.WriteAllText(Path.Combine(_fx.RepoPath, "new.txt"), "n\n");

        var r = Commit(_fx.RepoPath, "refs/heads/main");

        Assert.Equal(GitCodes.InvalidArgument, r.Error.Code);
        using var repo = new Repository(_fx.RepoPath);
        Assert.Equal(_fx.BaseSha, repo.Head.Tip.Sha);
        Assert.Contains(repo.RetrieveStatus(), e => e.FilePath == "new.txt" && e.State == FileStatus.NewInWorkdir); // nothing staged
    }

    [Fact]
    public void CommitLeftovers_OtherBranch_IsRefused_DLV022()
    {
        var wt = _fx.Create();
        File.WriteAllText(Path.Combine(wt.Path, "new.txt"), "n\n");

        var r = Commit(wt.Path, "refs/heads/kodemancer-task/S1/T2");

        Assert.Equal(GitCodes.InvalidArgument, r.Error.Code);
        Assert.False(_fx.RefExists("refs/heads/kodemancer-task/S1/T2"));
    }
}
