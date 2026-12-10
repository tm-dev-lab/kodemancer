using System.Runtime.InteropServices;
using Kodemancer.Core.Git;
using LibGit2Sharp;

namespace Kodemancer.Core.Tests.Git;

public sealed class GitRepositoryTests : IDisposable
{
    private readonly GitFixture _fx = new();

    public void Dispose() => _fx.Dispose();

    [Fact]
    public void Open_WorkingDirectory_OpensItAsMain()
    {
        using (var repo = _fx.Init())
            GitFixture.Seed(repo);
        using var opened = GitRepository.Open(Path.Combine(_fx.Root, "repo")).Value;
        Assert.False(opened.IsWorktree);
        Assert.Equal(Path.Combine(_fx.Root, "repo") + Path.DirectorySeparatorChar, opened.WorkingDirectory);
    }

    [Fact]
    public void Open_Subfolder_IsNotARepository_NoUpwardSearch_DLV087()
    {
        using (var repo = _fx.Init())
        {
            GitFixture.Seed(repo);
            GitFixture.Write(repo, "sub/x.txt", "x\n");
        }

        var r = GitRepository.Open(Path.Combine(_fx.Root, "repo", "sub"));
        Assert.Equal(GitCodes.NotARepository, r.Error.Code);
    }

    [Fact]
    public void Open_EmptyPath_IsInvalidArgument()
    {
        Assert.Equal(GitCodes.InvalidArgument, GitRepository.Open(" ").Error.Code);
    }

    [Fact]
    public void Open_LinkedWorktree_IsWorktree()
    {
        using var main = _fx.Init();
        var head = GitFixture.Seed(main);
        main.Branches.Add("task", head);
        main.Worktrees.Add("task", "wt", Path.Combine(_fx.Root, "wt"), false);
        using var wt = GitRepository.Open(Path.Combine(_fx.Root, "wt")).Value;
        Assert.True(wt.IsWorktree);
    }
}

/// <summary>
/// DLV-087: the redirecting variables are set in the NATIVE environment (libc <c>setenv</c> on Unix; the managed
/// setter is the real one on Windows), since <c>Environment.SetEnvironmentVariable</c> alone never reaches
/// libgit2 on Linux and the test would pass vacuously. Not parallel: the variables are process-wide.
/// </summary>
[Collection(nameof(NativeEnvironmentSerial))]
public sealed partial class GitRepositoryEnvironmentTests : IDisposable
{
    private static readonly string[] Variables =
        ["GIT_DIR", "GIT_WORK_TREE", "GIT_INDEX_FILE", "GIT_COMMON_DIR", "GIT_OBJECT_DIRECTORY", "GIT_NAMESPACE"];

    private readonly GitFixture _fx = new();

    public void Dispose() => _fx.Dispose();

    [Fact]
    public void Open_WithGitRedirectVariables_IgnoresThem_DLV087()
    {
        string targetHead, decoyHead;
        using (var target = _fx.Init("target"))
            targetHead = GitFixture.Seed(target).Sha;
        using (var decoy = _fx.Init("decoy"))
            decoyHead = GitFixture.Seed(decoy, new Dictionary<string, string> { ["d.txt"] = "decoy\n" }).Sha;
        var decoyGit = Path.Combine(_fx.Root, "decoy", ".git");
        var values = new Dictionary<string, string>
        {
            ["GIT_DIR"] = decoyGit,
            ["GIT_WORK_TREE"] = Path.Combine(_fx.Root, "decoy"),
            ["GIT_INDEX_FILE"] = Path.Combine(decoyGit, "index"),
            ["GIT_COMMON_DIR"] = decoyGit,
            ["GIT_OBJECT_DIRECTORY"] = Path.Combine(decoyGit, "objects"),
            ["GIT_NAMESPACE"] = "bogus",
        };
        try
        {
            foreach (var (k, v) in values)
                SetNative(k, v);
            using var repo = GitRepository.Open(Path.Combine(_fx.Root, "target")).Value;
            File.WriteAllText(Path.Combine(_fx.Root, "target", "new.txt"), "n\n");
            var staged = GitStaging.StageAll(Path.Combine(_fx.Root, "target"));
            var status = GitStatus.Read(repo);

            Assert.Equal(Path.Combine(_fx.Root, "target", ".git") + Path.DirectorySeparatorChar, repo.GitDir);
            Assert.True(staged.IsSuccess, staged.ToString());
            Assert.Equal([new GitChange(GitChangeKind.Added, "new.txt", null, Staged: true)], status.Value);
            Assert.Equal(["new.txt"], staged.Value.StagedPaths);
        }
        finally
        {
            foreach (var k in Variables)
                SetNative(k, null);
        }

        using var targetRepo = new Repository(Path.Combine(_fx.Root, "target"));
        Assert.Equal(targetHead, targetRepo.Head.Tip.Sha);
        Assert.NotNull(targetRepo.Index["new.txt"]);
        using var decoyRepo = new Repository(Path.Combine(_fx.Root, "decoy"));
        Assert.Equal(decoyHead, decoyRepo.Head.Tip.Sha);
        Assert.Null(decoyRepo.Index["new.txt"]);
    }

    private static void SetNative(string name, string? value)
    {
        Environment.SetEnvironmentVariable(name, value);
        if (OperatingSystem.IsWindows())
            return;
        var rc = value is null ? unsetenv(name) : setenv(name, value, 1);
        Assert.Equal(0, rc);
    }

    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int setenv(string name, string value, int overwrite);

    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int unsetenv(string name);
}

[CollectionDefinition(nameof(NativeEnvironmentSerial), DisableParallelization = true)]
public sealed class NativeEnvironmentSerial;
