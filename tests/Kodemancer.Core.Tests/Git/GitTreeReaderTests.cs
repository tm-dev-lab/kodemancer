using Kodemancer.Core.Git;

namespace Kodemancer.Core.Tests.Git;

public sealed class GitTreeReaderTests : IDisposable
{
    private readonly GitFixture _fx = new();

    public void Dispose() => _fx.Dispose();

    [Fact]
    public void ThreeDotDiff_FromMergeBase_IgnoresChangesOnlyOnTheBase()
    {
        using var raw = _fx.Init();
        var root = GitFixture.Commit(raw, new Dictionary<string, string> { ["a.txt"] = "a\n", ["b.txt"] = "b\n" }, "root", []);
        var task = GitFixture.Commit(raw, new Dictionary<string, string> { ["a.txt"] = "a\nmore\n", ["b.txt"] = "b\n", ["c.txt"] = "c\n" }, "task", [root], "refs/heads/task");
        var moved = GitFixture.Commit(raw, new Dictionary<string, string> { ["a.txt"] = "a\n", ["b.txt"] = "base only\n" }, "base", [root]);
        using var repo = GitRepository.Open(raw.Info.WorkingDirectory).Value;

        var diff = GitTreeReader.ThreeDotDiff(repo, moved.Sha, task.Sha).Value;

        Assert.Equal(["a.txt", "c.txt"], diff.Select(d => d.Path));
        Assert.Equal("added", diff[1].Status);
        Assert.Contains("+more", diff[0].Patch, StringComparison.Ordinal);
        Assert.Equal(1, diff[0].Added);
    }

    [Fact]
    public void FilesAndLineCount_ReadTheCommitNotTheWorkingTree()
    {
        using var raw = _fx.Init();
        var c = GitFixture.Seed(raw, new Dictionary<string, string> { ["src/x.cs"] = "1\n2\n3", ["y.txt"] = "y\n" });
        GitFixture.Write(raw, "src/x.cs", "changed on disk\n");
        using var repo = GitRepository.Open(raw.Info.WorkingDirectory).Value;

        Assert.Equal(["src/x.cs", "y.txt"], GitTreeReader.Files(repo, c.Sha).Value.Order(StringComparer.Ordinal));
        Assert.Equal(3, GitTreeReader.LineCount(repo, c.Sha, "src/x.cs"));
        Assert.Null(GitTreeReader.LineCount(repo, c.Sha, "missing.cs"));
        Assert.Equal(c.Sha, GitTreeReader.Head(repo).Value);
    }

    [Fact]
    public void ThreeDotDiff_InvalidSha_IsInvalidArgument()
    {
        using var raw = _fx.Init();
        GitFixture.Seed(raw);
        using var repo = GitRepository.Open(raw.Info.WorkingDirectory).Value;
        Assert.Equal(GitCodes.InvalidArgument, GitTreeReader.ThreeDotDiff(repo, "nope", "nope").Error.Code);
    }
}
