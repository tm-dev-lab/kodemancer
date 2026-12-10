using Kodemancer.Core.Git;
using Kodemancer.Core.Git.Worktrees;
using LibGit2Sharp;

namespace Kodemancer.Core.Tests.Git.Worktrees;

/// <summary>A seeded main repository plus an injected local data root, both under one <see cref="GitFixture"/> temp folder.</summary>
public sealed class WorktreeFixture : IDisposable
{
    public static readonly GitIdentity Identity = new("Fixture", "fixture@example.invalid");

    private readonly GitFixture _fx = new();

    /// <param name="longPaths">Sets <c>core.longpaths=true</c> in the main repo before seeding, as a user with deep paths must have.</param>
    public WorktreeFixture(IReadOnlyDictionary<string, string>? files = null, bool seed = true, bool longPaths = false)
    {
        using (var repo = _fx.Init())
        {
            if (longPaths)
                repo.Config.Set("core.longpaths", true, ConfigurationLevel.Local);
            if (seed)
                BaseSha = GitFixture.Seed(repo, files ?? new Dictionary<string, string> { ["a.txt"] = "a\n", ["src/deep/b.txt"] = "b1\nb2\n" }).Sha;
        }

        Main = GitRepository.Open(RepoPath).Value;
        DataRoot = Path.Combine(_fx.Root, "localdata");
        Layout = WorktreeLayout.For(Main, DataRoot).Value;
    }

    public string Root => _fx.Root;

    public string RepoPath => Path.Combine(_fx.Root, "repo");

    public string DataRoot { get; }

    public string BaseSha { get; } = new('0', 40);

    public GitRepository Main { get; }

    public WorktreeLayout Layout { get; }

    public string AdminDir(string spec, string task) => Path.Combine(Main.GitDir, "worktrees", WorktreeLayout.AdminName(spec, task));

    public TaskWorktree Create(string spec = "S1", string task = "T1")
    {
        var r = TaskWorktrees.CreateOrAttach(Main, Layout, spec, task, BaseSha, Identity);
        Assert.True(r.IsSuccess, r.IsSuccess ? "" : r.Error.ToString());
        return r.Value;
    }

    /// <summary>Reads refs through a fresh main Repository (no cached state).</summary>
    public bool RefExists(string name)
    {
        using var repo = new Repository(RepoPath);
        return repo.Refs[name] is not null;
    }

    public void Dispose()
    {
        Main.Dispose();
        _fx.Dispose();
    }
}
