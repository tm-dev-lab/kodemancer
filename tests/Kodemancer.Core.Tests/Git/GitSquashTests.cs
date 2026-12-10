using Kodemancer.Core.Git;
using LibGit2Sharp;

namespace Kodemancer.Core.Tests.Git;

public sealed class GitSquashTests : IDisposable
{
    private static readonly DateTimeOffset When = new(2026, 12, 10, 15, 0, 0, TimeSpan.Zero);
    private static readonly GitIdentity Who = GitIdentity.From(null, null);
    private readonly GitFixture _fx = new();
    private readonly Repository _repo;
    private readonly Commit _c0;

    public GitSquashTests()
    {
        _repo = _fx.Init();
        _c0 = GitFixture.Commit(_repo, Files(("a.txt", "a\n"), ("b.txt", "b\n")), "init", []);
    }

    public void Dispose()
    {
        _repo.Dispose();
        _fx.Dispose();
    }

    private static Dictionary<string, string> Files(params (string Path, string Text)[] files) =>
        files.ToDictionary(f => f.Path, f => f.Text, StringComparer.Ordinal);

    private GitRepository Open() => GitRepository.Open(Path.Combine(_fx.Root, "repo")).Value;

    [Fact]
    public void Squash_DisjointChanges_IsUnreferencedSingleParentCommitWithExactMessage()
    {
        var task = GitFixture.Commit(_repo, Files(("a.txt", "task\n"), ("b.txt", "b\n"), ("new.txt", "n\n")), "wip", [_c0], "refs/heads/task");
        var baseTip = GitFixture.Commit(_repo, Files(("a.txt", "a\n"), ("b.txt", "base\n")), "base moved", [_c0]);
        var refsBefore = _repo.Refs.Select(r => $"{r.CanonicalName}={r.TargetIdentifier}").ToList();
        using var repo = Open();

        var r = GitSquash.Squash(repo, baseTip.Sha, task.Sha, "feat(M2): T01 - Title\n", Who, When);

        Assert.True(r.IsSuccess, r.ToString());
        var candidate = _repo.Lookup<Commit>(r.Value);
        Assert.Equal([baseTip.Sha], candidate.Parents.Select(p => p.Sha));
        Assert.Equal("feat(M2): T01 - Title\n", candidate.Message);
        Assert.Equal("Kodemancer", candidate.Author.Name);
        Assert.Equal(When, candidate.Committer.When);
        Assert.Equal("task\n", ((Blob)candidate["a.txt"].Target).GetContentText());
        Assert.Equal("base\n", ((Blob)candidate["b.txt"].Target).GetContentText());
        Assert.NotNull(candidate["new.txt"]);
        Assert.Equal(refsBefore, _repo.Refs.Select(r2 => $"{r2.CanonicalName}={r2.TargetIdentifier}").ToList());
    }

    [Fact]
    public void Squash_Conflict_ReturnsCodedResultWithPaths()
    {
        var task = GitFixture.Commit(_repo, Files(("a.txt", "task\n"), ("b.txt", "b\n")), "wip", [_c0], "refs/heads/task");
        var baseTip = GitFixture.Commit(_repo, Files(("a.txt", "base\n")), "base", [_c0]);
        using var repo = Open();

        var r = GitSquash.Squash(repo, baseTip.Sha, task.Sha, "feat(M2): T01 - Title\n", Who, When);

        Assert.Equal(GitCodes.Conflict, r.Error.Code);
        Assert.Equal(["a.txt"], r.Error.Paths);
    }

    [Fact]
    public void Squash_TaskAlreadyInBase_StillCreatesACommit_DLV063()
    {
        using var repo = Open();

        var r = GitSquash.Squash(repo, _c0.Sha, _c0.Sha, "feat(M2): T01 - Title\n", Who, When);

        var candidate = _repo.Lookup<Commit>(r.Value);
        Assert.NotEqual(_c0.Sha, candidate.Sha);
        Assert.Equal(_c0.Tree.Id, candidate.Tree.Id);
    }

    [Theory]
    [InlineData("HEAD")]
    [InlineData("--all")]
    [InlineData("abc123")]
    public void Squash_NonShaArgument_RefusedBeforeGit_DLV007(string tip)
    {
        using var repo = Open();
        Assert.Equal(GitCodes.InvalidArgument, GitSquash.Squash(repo, _c0.Sha, tip, "m", Who, When).Error.Code);
    }

    [Fact]
    public void Squash_UnknownSha_IsNotFound()
    {
        using var repo = Open();
        Assert.Equal(GitCodes.NotFound, GitSquash.Squash(repo, _c0.Sha, new string('1', 40), "m", Who, When).Error.Code);
    }

    [Fact]
    public void TreesEqualExceptState_DifferOnlyUnderKodemancer_IsEqual_DLV062()
    {
        var a = GitFixture.Commit(_repo, Files(("a.txt", "a\n"), (".kodemancer/receipts/T01.json", "{}")), "a", [_c0], null);
        var b = GitFixture.Commit(_repo, Files(("a.txt", "a\n"), (".kodemancer/specs/M2/spec.md", "#")), "b", [_c0], null);
        var c = GitFixture.Commit(_repo, Files(("a.txt", "a\n")), "c", [_c0], null);
        using var repo = Open();

        Assert.True(GitSquash.TreesEqualExceptState(repo, a.Sha, b.Sha).Value);
        Assert.True(GitSquash.TreesEqualExceptState(repo, a.Sha, c.Sha).Value);
    }

    [Fact]
    public void TreesEqualExceptState_AnyOtherByteOrModeDiffers_IsNotEqual_DLV062()
    {
        var a = GitFixture.Commit(_repo, Files(("src/a.txt", "a\n")), "a", [_c0], null);
        var b = GitFixture.Commit(_repo, Files(("src/a.txt", "a\r\n")), "b", [_c0], null);
        var td = TreeDefinition.From(a.Tree);
        td.Add("src/a.txt", ((Blob)a["src/a.txt"].Target).Id, Mode.ExecutableFile);
        var exec = _repo.ObjectDatabase.CreateCommit(GitFixture.Sig, GitFixture.Sig, "x", _repo.ObjectDatabase.CreateTree(td), [], false);
        var extra = GitFixture.Commit(_repo, Files(("src/a.txt", "a\n"), (".kodemancerx", "")), "e", [_c0], null);
        using var repo = Open();

        Assert.False(GitSquash.TreesEqualExceptState(repo, a.Sha, b.Sha).Value);
        Assert.False(GitSquash.TreesEqualExceptState(repo, a.Sha, exec.Sha).Value);
        Assert.False(GitSquash.TreesEqualExceptState(repo, a.Sha, extra.Sha).Value);
    }

    [Fact]
    public void TreesEqualExceptState_UnknownCommit_IsAnErrorNeverEqual_DLV062()
    {
        using var repo = Open();
        Assert.Equal(GitCodes.NotFound, GitSquash.TreesEqualExceptState(repo, _c0.Sha, new string('2', 40)).Error.Code);
    }

    [Fact]
    public void WithFile_AddsTheFileKeepingParentsMessageAndOtherEntries_DLV063()
    {
        var c1 = GitFixture.Commit(_repo, Files(("a.txt", "a\n"), ("b.txt", "b2\n")), "feat(M2): T01 - Title", [_c0], refName: null);
        using var repo = Open();

        var r = GitSquash.WithFile(repo, c1.Sha, ".kodemancer/receipts/T01.json", "{}"u8.ToArray(), Who, When);

        Assert.True(r.IsSuccess, r.ToString());
        var withFile = _repo.Lookup<Commit>(r.Value);
        Assert.Equal([_c0.Sha], withFile.Parents.Select(p => p.Sha));
        Assert.Equal("feat(M2): T01 - Title", withFile.Message);
        Assert.Equal("{}", ((Blob)withFile[".kodemancer/receipts/T01.json"].Target).GetContentText());
        Assert.Equal(c1["b.txt"].Target.Id, withFile["b.txt"].Target.Id);
        Assert.True(GitSquash.TreesEqualExceptState(repo, c1.Sha, withFile.Sha).Value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("/abs.json")]
    [InlineData(".kodemancer/../x.json")]
    [InlineData(".kodemancer//x.json")]
    [InlineData(".git/config")]
    [InlineData("a\\b.json")]
    public void WithFile_BadPath_IsInvalidArgument(string path)
    {
        using var repo = Open();
        Assert.Equal(GitCodes.InvalidArgument, GitSquash.WithFile(repo, _c0.Sha, path, [], Who, When).Error.Code);
    }

    [Fact]
    public void Tip_ExistingAndMissingRef_ShaOrNull()
    {
        using var repo = Open();
        Assert.Equal(_c0.Sha, GitRefs.Tip(repo, "refs/heads/main").Value);
        Assert.Null(GitRefs.Tip(repo, "refs/heads/nope").Value);
        Assert.Equal(GitCodes.InvalidArgument, GitRefs.Tip(repo, "main").Error.Code);
    }
}
