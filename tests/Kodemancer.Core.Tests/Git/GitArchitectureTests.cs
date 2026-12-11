using System.Text.RegularExpressions;

namespace Kodemancer.Core.Tests.Git;

/// <summary>Source scans that hold Git invariants for code not written yet.</summary>
public sealed partial class GitArchitectureTests
{
    /// <summary>DLV-086: broad staging (any index write by path) lives in GitStaging.cs only.</summary>
    [Fact]
    public void Sources_StageOnlyThroughGitStaging_DLV086()
    {
        var offenders = Sources("src")
            .Where(f => !f.EndsWith(Path.Combine("Git", "GitStaging.cs"), StringComparison.Ordinal))
            .Where(f => Staging().IsMatch(File.ReadAllText(f)))
            .ToList();
        Assert.Empty(offenders);
    }

    /// <summary>M2-01 trap: <c>.Config</c> is read in GitIdentity.cs only, which refuses a worktree repository.</summary>
    [Fact]
    public void Sources_ReadConfigOnlyInGitIdentity()
    {
        var offenders = Sources("src")
            .Where(f => !f.EndsWith(Path.Combine("Git", "GitIdentity.cs"), StringComparison.Ordinal))
            .Where(f => File.ReadAllText(f).Contains("LibGit2Sharp", StringComparison.Ordinal))
            .Where(f => ConfigAccess().IsMatch(File.ReadAllText(f)))
            .ToList();
        Assert.Empty(offenders);
    }

    /// <summary>DLV-066: the integration service is the only path to integration; nothing else squashes or adds the receipt.</summary>
    [Fact]
    public void Sources_SquashOnlyInTheIntegrationService_DLV066()
    {
        var offenders = Sources("src")
            .Where(f => !f.EndsWith(Path.Combine("Integration", "IntegrationService.cs"), StringComparison.Ordinal))
            .Where(f => Squashing().IsMatch(File.ReadAllText(f)))
            .ToList();
        Assert.Empty(offenders);
        Assert.Matches(Squashing(), "GitSquash.Squash(_main, a, b)");
        Assert.Matches(Squashing(), "GitSquash.WithFile(_main, c)");
    }

    /// <summary>
    /// M2-05 N-02: only plan approval builds commits through <c>GitFileCommit.Create</c>. M3-33: approving a held feature's fix
    /// is the same act (its task files committed on the feature's branch), so <c>DeliveryRunner.Fix.cs</c> may too.
    /// </summary>
    [Fact]
    public void Sources_CreateFileCommitsOnlyInPlanApproval()
    {
        var offenders = Sources("src")
            .Where(f => !f.EndsWith(Path.Combine("Plan", "PlanApproval.cs"), StringComparison.Ordinal))
            .Where(f => !f.EndsWith(Path.Combine("Runner", "DeliveryRunner.Fix.cs"), StringComparison.Ordinal))
            .Where(f => FileCommit().IsMatch(File.ReadAllText(f)))
            .ToList();
        Assert.Empty(offenders);
        Assert.Matches(FileCommit(), "GitFileCommit.Create(main, p)");
    }

    [Fact]
    public void Scan_FindsTheStagingCallsItGuards()
    {
        Assert.Matches(Staging(), "Commands.Stage(repo, \"*\");");
        Assert.Matches(Staging(), "repo.Index.Add(path);");
        Assert.Matches(Staging(), "repo.Index.Remove(path);");
        Assert.Matches(ConfigAccess(), "var c = repo.Config;");
        Assert.Single(Sources("src"), f => f.EndsWith(Path.Combine("Git", "GitStaging.cs"), StringComparison.Ordinal));
    }

    private static IEnumerable<string> Sources(string folder)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Kodemancer.slnx")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        var sep = Path.DirectorySeparatorChar;
        return Directory.EnumerateFiles(Path.Combine(dir.FullName, folder), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{sep}obj{sep}", StringComparison.Ordinal) && !f.Contains($"{sep}bin{sep}", StringComparison.Ordinal));
    }

    [GeneratedRegex(@"Commands\s*\.\s*(Stage|Unstage|Remove)\s*\(|\.Index\s*\.\s*(Add|Remove|Replace)\s*\(")]
    private static partial Regex Staging();

    [GeneratedRegex(@"GitSquash\s*\.\s*(Squash|WithFile)\s*\(")]
    private static partial Regex Squashing();

    [GeneratedRegex(@"GitFileCommit\s*\.\s*Create\s*\(")]
    private static partial Regex FileCommit();

    [GeneratedRegex(@"\.Config\b(?!\s*=)")]
    private static partial Regex ConfigAccess();
}
