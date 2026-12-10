using Kodemancer.Testing.Repos;
using LibGit2Sharp;

namespace Kodemancer.Testing.Tests.Repos;

public sealed class FixtureRepoTests : IDisposable
{
    private readonly string _data = Directory.CreateTempSubdirectory("km-layers-").FullName;

    private string Layer(string name, string? gitJson, params (string Path, string Text)[] files)
    {
        var dir = Path.Combine(_data, name);
        Directory.CreateDirectory(dir);
        if (gitJson is not null)
            File.WriteAllText(Path.Combine(dir, "git.json"), gitJson);
        foreach (var (path, text) in files)
        {
            var full = Path.Combine(dir, "files", path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text);
        }
        return dir;
    }

    [Fact]
    public void Build_Layers_CommitsInOrderAndCopiesFilesLaterWinning()
    {
        var a = Layer("a", """
            { "head": "main", "commits": [
              { "branch": "main", "message": "init", "files": { "a.txt": "a" } },
              { "branch": "side", "from": "main", "message": "side one", "files": { "b.txt": "b" } } ] }
            """, ("data/x.txt", "first"), ("data/y.txt", "kept"));
        var b = Layer("b", """{ "commits": [ { "branch": "side", "message": "side two", "files": { "c.txt": "c" } } ] }""", ("data/x.txt", "second"));

        using var repo = FixtureRepo.Build(a, b);

        using var git = new Repository(repo.Root);
        Assert.Equal("refs/heads/main", git.Head.CanonicalName);
        var side = git.Branches["side"].Tip;
        Assert.Equal(["side two", "side one", "init"], git.Commits.QueryBy(new CommitFilter { IncludeReachableFrom = side, SortBy = CommitSortStrategies.Topological }).Select(c => c.Message));
        Assert.Equal(["a.txt", "b.txt", "c.txt"], side.Tree.Select(e => e.Path).Order(StringComparer.Ordinal));
        Assert.Equal("second", File.ReadAllText(repo.PathOf("data/x.txt")));
        Assert.Equal("kept", File.ReadAllText(repo.PathOf("data/y.txt")));
    }

    [Fact]
    public void Build_Default_LeavesHeadsTreeUncheckedOut()
    {
        using var repo = FixtureRepo.Build(Layer("a", """{ "commits": [ { "branch": "main", "message": "init", "files": { "a.txt": "a" } } ] }"""));

        Assert.False(File.Exists(repo.PathOf("a.txt")));
    }

    [Fact]
    public void BuildCheckedOut_Layers_ChecksOutHeadThenCopiesFilesOver_M3_07()
    {
        var a = Layer("a", """
            { "head": "main", "commits": [ { "branch": "main", "message": "init", "files": { "a.txt": "a", "b.txt": "b" } } ] }
            """, ("b.txt", "edited"), ("extra/c.txt", "c"));

        using var repo = FixtureRepo.BuildCheckedOut(a);

        using var git = new Repository(repo.Root);
        Assert.Equal("a", File.ReadAllText(repo.PathOf("a.txt")));
        Assert.Equal("edited", File.ReadAllText(repo.PathOf("b.txt")));
        Assert.Equal(FileStatus.ModifiedInWorkdir, git.RetrieveStatus("b.txt"));
        Assert.Equal(FileStatus.Unaltered, git.RetrieveStatus("a.txt"));
        Assert.Equal(FileStatus.NewInWorkdir, git.RetrieveStatus("extra/c.txt"));
    }

    [Fact]
    public void Build_SameData_SameCommitIds()
    {
        var a = Layer("a", """{ "commits": [ { "branch": "main", "message": "init", "files": { "a.txt": "a" } } ] }""");

        using var one = FixtureRepo.Build(a);
        using var two = FixtureRepo.Build(a);

        using var g1 = new Repository(one.Root);
        using var g2 = new Repository(two.Root);
        Assert.Equal(g1.Head.Tip.Sha, g2.Head.Tip.Sha);
    }

    [Fact]
    public void Build_Name_NamesTheFolderLastLayerWinning()
    {
        using var repo = FixtureRepo.Build(Layer("a", """{ "name": "first" }"""), Layer("b", """{ "name": "second" }"""), Layer("c", null));

        using var unnamed = FixtureRepo.Build(Layer("d", null));

        Assert.Equal("second", Path.GetFileName(repo.Root));
        Assert.Equal("repo", Path.GetFileName(unnamed.Root));
    }

    [Theory]
    [InlineData("../out")]
    [InlineData("..")]
    [InlineData("")]
    public void Build_NameThatIsNotAFolder_Throws(string name) =>
        Assert.Throws<ArgumentException>(() => FixtureRepo.Build(Layer("n" + name.Length, $$"""{ "name": "{{name}}" }""")));

    [Fact]
    public void Dispose_RemovesTheRepository()
    {
        var repo = FixtureRepo.Build(Layer("a", null, ("f.txt", "x")));

        repo.Dispose();

        Assert.False(Directory.Exists(repo.Root));
    }

    [Fact]
    public void Build_MissingLayer_Throws() =>
        Assert.Throws<DirectoryNotFoundException>(() => FixtureRepo.Build(Path.Combine(_data, "missing")));

    [Fact]
    public void SourcePath_FindsTheAppFixtures() =>
        Assert.True(File.Exists(FixtureRepo.SourcePath("tests/fixtures/app/invoicer/git.json")));

    public void Dispose() => Directory.Delete(_data, recursive: true);
}
