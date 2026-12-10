using Kodemancer.Core.Git;
using LibGit2Sharp;

namespace Kodemancer.Core.Tests.Git;

/// <summary>The detach fallback when <c>Directory.Move</c> cannot cross volumes (M2-02 note, M2-03), forced through an injected mover.</summary>
public sealed class CrossVolumeMoveTests : IDisposable
{
    private static readonly Action<string, string> CrossVolume = (_, _) => throw new IOException("Source and destination path must have identical roots.");

    private readonly GitFixture _fx = new();

    public void Dispose() => _fx.Dispose();

    private string RepoPath => Path.Combine(_fx.Root, "repo");

    private string Gen => Path.Combine(RepoPath, "gen");

    private void NestedRepository()
    {
        using (var repo = _fx.Init())
            GitFixture.Seed(repo);
        Repository.Init(Gen);
        File.WriteAllText(Path.Combine(Gen, "app.txt"), "generated\n");
        using var sub = new Repository(Gen);
        sub.Index.Add("app.txt");
        sub.Index.Write();
        sub.Commit("sub init", GitFixture.Sig, GitFixture.Sig);
    }

    [Fact]
    public void StageAll_MoveFailsAcrossVolumes_CopiesVerifiesThenDeletes_DLV085()
    {
        NestedRepository();
        var before = Directory.EnumerateFiles(Path.Combine(Gen, ".git"), "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(Path.Combine(Gen, ".git"), f), File.ReadAllBytes);

        var r = GitStaging.StageAll(RepoPath, CrossVolume);

        Assert.True(r.IsSuccess, r.ToString());
        Assert.Equal(["gen/"], r.Value.DetachedRepositories);
        Assert.False(Directory.Exists(Path.Combine(Gen, ".git")));
        var copy = Path.Combine(RepoPath, ".git", "kodemancer-nested", "gen");
        Assert.Equal(before.Keys.Order(), Directory.EnumerateFiles(copy, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(copy, f)).Order());
        Assert.All(before, kv => Assert.Equal(kv.Value, File.ReadAllBytes(Path.Combine(copy, kv.Key))));
        using var moved = new Repository(copy);
        Assert.Equal("sub init", moved.Head.Tip.MessageShort);
    }

    [Fact]
    public void StageAll_LinkInsideNestedGitAcrossVolumes_RefusesAndKeepsSource_DLV085()
    {
        NestedRepository();
        var link = Path.Combine(Gen, ".git", "hooks-link");
        try
        {
            Directory.CreateSymbolicLink(link, Path.Combine(_fx.Root, "elsewhere"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return; // Windows without the symlink privilege
        }

        var r = GitStaging.StageAll(RepoPath, CrossVolume);

        Assert.Equal(GitCodes.NestedRepoDetachFailed, r.Error.Code);
        Assert.True(File.Exists(Path.Combine(Gen, ".git", "HEAD")));
        Assert.False(Directory.Exists(Path.Combine(RepoPath, ".git", "kodemancer-nested", "gen")));
    }

    [Fact]
    public void StageAll_OtherMoveFailureWithTargetPresent_IsNotCopied()
    {
        NestedRepository();
        var target = Path.Combine(RepoPath, ".git", "kodemancer-nested", "gen");

        var r = GitStaging.StageAll(RepoPath, (_, t) =>
        {
            Directory.CreateDirectory(t); // the move half-happened: never copy over it
            throw new IOException("boom");
        });

        Assert.Equal(GitCodes.NestedRepoDetachFailed, r.Error.Code);
        Assert.True(File.Exists(Path.Combine(Gen, ".git", "HEAD")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(target));
    }
}
