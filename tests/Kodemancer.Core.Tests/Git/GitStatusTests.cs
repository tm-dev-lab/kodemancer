using Kodemancer.Core.Git;
using LibGit2Sharp;

namespace Kodemancer.Core.Tests.Git;

public sealed class GitStatusTests : IDisposable
{
    private readonly GitFixture _fx = new();

    public void Dispose() => _fx.Dispose();

    private string RepoPath => Path.Combine(_fx.Root, "repo");

    private IReadOnlyList<GitChange> Read()
    {
        using var repo = GitRepository.Open(RepoPath).Value;
        return GitStatus.Read(repo).Value;
    }

    [Fact]
    public void Read_UntrackedFiles_ListedOneByOneNotFolded_DLV088()
    {
        using (var repo = _fx.Init())
        {
            GitFixture.Seed(repo);
            GitFixture.Write(repo, "new/one.txt", "1\n");
            GitFixture.Write(repo, "new/deep/two.txt", "2\n");
        }

        Assert.Equal(
            [new GitChange(GitChangeKind.Untracked, "new/deep/two.txt", null, false), new GitChange(GitChangeKind.Untracked, "new/one.txt", null, false)],
            Read().OrderBy(c => c.Path, StringComparer.Ordinal));
    }

    [Fact]
    public void Read_PathWithLeadingSpaceAndUnicode_IsByteExact_DLV088()
    {
        using (var repo = _fx.Init())
        {
            GitFixture.Seed(repo);
            GitFixture.Write(repo, " lead ação.txt", "x\n");
        }

        var change = Assert.Single(Read());
        Assert.Equal(" lead ação.txt", change.Path);
    }

    [Fact]
    public void Read_StagedRenameIntoStateFolder_KeepsBothPathsAndIsDirt_DLV088()
    {
        using (var repo = _fx.Init())
        {
            GitFixture.Seed(repo, new Dictionary<string, string> { ["src/a.txt"] = "some content long enough to rename\n" });
            Directory.CreateDirectory(Path.Combine(RepoPath, ".kodemancer"));
            File.Move(Path.Combine(RepoPath, "src", "a.txt"), Path.Combine(RepoPath, ".kodemancer", "x.txt"));
            repo.Index.Remove("src/a.txt");
            repo.Index.Add(".kodemancer/x.txt");
            repo.Index.Write();
        }

        var changes = Read();

        Assert.Equal([new GitChange(GitChangeKind.Renamed, ".kodemancer/x.txt", "src/a.txt", Staged: true)], changes);
        Assert.False(GitStatus.IsCleanExcept(changes, ".kodemancer"));
    }

    [Fact]
    public void IsCleanExcept_ChangesOnlyInsideFolder_IsClean_DLV088()
    {
        GitChange[] changes =
        [
            new(GitChangeKind.Untracked, ".kodemancer/state/M2.json", null, false),
            new(GitChangeKind.Renamed, ".kodemancer/b.md", ".kodemancer/a.md", true),
        ];
        Assert.True(GitStatus.IsCleanExcept(changes, ".kodemancer/"));
        Assert.False(GitStatus.IsCleanExcept([.. changes, new(GitChangeKind.Renamed, "src/b.txt", ".kodemancer/a.md", true)], ".kodemancer"));
        Assert.False(GitStatus.IsCleanExcept([new(GitChangeKind.Untracked, ".kodemancerx", null, false)], ".kodemancer"));
    }

    [Fact]
    public void Read_ModifiedAndDeleted_AreWorkingTreeChanges()
    {
        using (var repo = _fx.Init())
        {
            GitFixture.Seed(repo, new Dictionary<string, string> { ["a.txt"] = "a\n", ["b.txt"] = "b\n" });
            GitFixture.Write(repo, "a.txt", "changed\n");
            File.Delete(Path.Combine(RepoPath, "b.txt"));
        }

        Assert.Equal(
            [new GitChange(GitChangeKind.Modified, "a.txt", null, false), new GitChange(GitChangeKind.Deleted, "b.txt", null, false)],
            Read().OrderBy(c => c.Path, StringComparer.Ordinal));
    }

    [Fact]
    public void Read_NestedRepository_IsOneFolderEntry_DLV085()
    {
        using (var repo = _fx.Init())
            GitFixture.Seed(repo);
        Repository.Init(Path.Combine(RepoPath, "gen"));
        File.WriteAllText(Path.Combine(RepoPath, "gen", "f.txt"), "f\n");

        Assert.Equal([new GitChange(GitChangeKind.Untracked, "gen/", null, false)], Read());
    }
}
