using System.Xml.Linq;

namespace Kodemancer.Shell.Tests;

/// <summary>
/// M3-31: release builds build every project Release, once. A solution build removes Configuration and Platform from a
/// reference to a project the solution does not list (ShouldUnsetParentConfigurationAndPlatform), so that project built
/// Debug (the app's libraries in Kodemancer.Windows.slnx). A global property given on the command line flows to a
/// project's references but not through the helper's reference, which removes it, so `-p:PublishReadyToRun=true` made
/// Kodemancer.PowerShell and Kodemancer.Core two instances building one obj/ in parallel. Static checks of the files; the
/// binlog evidence is in the M3 plan's Decision Log. Runs on every OS.
/// </summary>
public sealed class SolutionClosureTests
{
    private static readonly string Root = RepoRoot();

    [Theory]
    [InlineData("Kodemancer.slnx")]
    [InlineData("Kodemancer.Windows.slnx")]
    public void Solution_ListsEveryProjectItsProjectsReference_M3_31(string solution)
    {
        var listed = SolutionProjects(solution).ToHashSet(StringComparer.Ordinal);
        Assert.NotEmpty(listed);

        var missing = new SortedSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>(listed);
        while (queue.Count > 0)
        {
            var project = queue.Dequeue();
            if (!seen.Add(project))
                continue;
            foreach (var reference in References(project))
            {
                if (!listed.Contains(reference))
                    missing.Add(reference);
                queue.Enqueue(reference);
            }
        }

        Assert.True(missing.Count == 0, $"{solution} does not list: {string.Join(", ", missing)}");
    }

    /// <summary>The libraries stay AnyCPU in the Windows solution (no mapping); only the app maps to x64/ARM64.</summary>
    [Fact]
    public void WindowsSolution_MapsOnlyTheAppToAPlatform_M3_31()
    {
        var projects = XDocument.Load(Path.Combine(Root, "Kodemancer.Windows.slnx")).Descendants("Project").ToList();
        var mapped = projects.Where(p => p.Elements("Platform").Any()).Select(p => p.Attribute("Path")?.Value).ToList();
        Assert.Equal(["src/Kodemancer.App/Kodemancer.App.csproj"], mapped);
    }

    /// <summary>ReadyToRun comes from the Cli project at publish time, never as a global property on a command line.</summary>
    [Fact]
    public void CliPublish_ReadyToRunIsAProjectProperty_M3_31()
    {
        var cli = XDocument.Load(Path.Combine(Root, "src", "Kodemancer.Cli", "Kodemancer.Cli.csproj"));
        var r2r = Assert.Single(cli.Descendants("PublishReadyToRun"));
        Assert.Equal("true", r2r.Value);
        Assert.Equal("'$(_IsPublishing)' == 'true' and '$(RuntimeIdentifier)' != ''", r2r.Attribute("Condition")?.Value);

        var workflows = Directory.GetFiles(Path.Combine(Root, ".github", "workflows"), "*.yml");
        Assert.NotEmpty(workflows);
        foreach (var workflow in workflows)
        {
            var text = File.ReadAllText(workflow);
            foreach (var flag in new[] { "-p:PublishReadyToRun", "/p:PublishReadyToRun", "-property:PublishReadyToRun" })
                Assert.False(text.Contains(flag, StringComparison.OrdinalIgnoreCase), $"{Path.GetFileName(workflow)} passes {flag}");
        }
    }

    private static IEnumerable<string> SolutionProjects(string solution) =>
        XDocument.Load(Path.Combine(Root, solution)).Descendants("Project")
            .Select(p => Normalize(Path.Combine(Root, p.Attribute("Path")!.Value)));

    /// <summary>A project's ProjectReferences, plus the shell helper when it imports ShellHelper.targets.</summary>
    private static IEnumerable<string> References(string project)
    {
        var doc = XDocument.Load(project);
        var dir = Path.GetDirectoryName(project)!;
        foreach (var include in doc.Descendants("ProjectReference").Select(r => r.Attribute("Include")?.Value).OfType<string>())
            yield return Normalize(Path.Combine(dir, include));
        if (doc.Descendants("Import").Any(i => (i.Attribute("Project")?.Value ?? string.Empty).EndsWith("ShellHelper.targets", StringComparison.Ordinal)))
            yield return Normalize(Path.Combine(Root, "src", "Kodemancer.Shell", "Kodemancer.Shell.csproj"));
    }

    private static string Normalize(string path) => Path.GetFullPath(path.Replace('\\', Path.DirectorySeparatorChar));

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Kodemancer.slnx")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir.FullName;
    }
}
