using Kodemancer.Core.Git;
using LibGit2Sharp;

namespace Kodemancer.Core.Tests.Git;

public sealed class GitIdentityTests : IDisposable
{
    private readonly GitFixture _fx = new();

    public void Dispose() => _fx.Dispose();

    [Theory]
    [InlineData(null, null, "Kodemancer", "kodemancer@localhost")]
    [InlineData("Ana", null, "Ana", "kodemancer@localhost")]
    [InlineData(null, "ana@example.invalid", "Kodemancer", "ana@example.invalid")]
    [InlineData(" ", "", "Kodemancer", "kodemancer@localhost")]
    [InlineData("Ana", "ana@example.invalid", "Ana", "ana@example.invalid")]
    public void From_MissingKeys_FallBackPerKey_DLV084(string? name, string? email, string wantName, string wantEmail)
    {
        Assert.Equal(new GitIdentity(wantName, wantEmail), GitIdentity.From(name, email));
    }

    [Fact]
    public void Resolve_MainWithLocalIdentity_UsesIt_DLV084()
    {
        using (var repo = _fx.Init())
        {
            GitFixture.Seed(repo);
            repo.Config.Set("user.name", "Local Name");
            repo.Config.Set("user.email", "local@example.invalid");
        }

        using var main = GitRepository.Open(Path.Combine(_fx.Root, "repo")).Value;
        Assert.Equal(new GitIdentity("Local Name", "local@example.invalid"), GitIdentity.Resolve(main).Value);
        Assert.DoesNotContain("Kodemancer", File.ReadAllText(Path.Combine(_fx.Root, "repo", ".git", "config")), StringComparison.Ordinal);
    }

    /// <summary>
    /// The M2-01 trap: on a worktree-opened Repository, touching <c>.Config</c> replaces the shared config.
    /// The shared config here sets <c>core.excludesfile</c> to a file ignoring <c>*.secret</c>, an effect
    /// visible in status on every OS (an autocrlf pin would be hidden by Windows' system autocrlf).
    /// </summary>
    [Fact]
    public void Resolve_OnWorktree_IsRefusedAndSharedConfigStillApplies()
    {
        var wtPath = MakeWorktreeWithSharedExcludes();
        using var wt = GitRepository.Open(wtPath).Value;

        var r = GitIdentity.Resolve(wt);

        Assert.Equal(GitCodes.WorktreeConfigRefused, r.Error.Code);
        Assert.DoesNotContain(GitStatus.Read(wt).Value, c => c.Path == "x.secret");
    }

    /// <summary>Characterization of the trap the guard above prevents: if LibGit2Sharp fixes it, this fails and the guard can go.</summary>
    [Fact]
    public void Config_TouchedOnWorktreeRepository_DropsSharedConfig_Trap()
    {
        var wtPath = MakeWorktreeWithSharedExcludes();
        using var wt = GitRepository.Open(wtPath).Value;
        Assert.DoesNotContain(GitStatus.Read(wt).Value, c => c.Path == "x.secret");

        using var raw = new Repository(wtPath);
        _ = raw.Config.Get<string>("user.name");
        var after = raw.RetrieveStatus(new StatusOptions { IncludeUntracked = true });

        Assert.Contains(after, e => e.FilePath == "x.secret");
    }

    private string MakeWorktreeWithSharedExcludes()
    {
        var excludes = Path.Combine(_fx.Root, "excludes");
        File.WriteAllText(excludes, "*.secret\n");
        using var main = _fx.Init();
        var head = GitFixture.Seed(main);
        main.Config.Set("core.excludesfile", excludes.Replace('\\', '/'));
        main.Branches.Add("task", head);
        var wtPath = Path.Combine(_fx.Root, "wt");
        main.Worktrees.Add("task", "wt", wtPath, false);
        File.WriteAllText(Path.Combine(wtPath, "x.secret"), "s\n");
        return wtPath;
    }
}
