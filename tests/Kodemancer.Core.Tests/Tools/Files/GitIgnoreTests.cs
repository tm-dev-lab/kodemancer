using Kodemancer.Core.Tools;
using Kodemancer.Core.Tools.Files;

namespace Kodemancer.Core.Tests.Tools.Files;

/// <summary>M1-17 (market audit Q8): gitignore(5) semantics of <see cref="GitIgnoreRule"/> and <see cref="WorkspaceIgnore"/>.</summary>
public sealed class GitIgnoreTests
{
    [Theory]
    [InlineData("*.log", "a.log", false, true)]
    [InlineData("*.log", "deep/dir/a.log", false, true)]
    [InlineData("*.log", "a.logx", false, false)]
    [InlineData("build/", "build", true, true)]
    [InlineData("build/", "build", false, false)]
    [InlineData("build/", "src/build", true, true)]
    [InlineData("/build", "build", true, true)]
    [InlineData("/build", "src/build", true, false)]
    [InlineData("doc/*.txt", "doc/a.txt", false, true)]
    [InlineData("doc/*.txt", "doc/x/a.txt", false, false)]
    [InlineData("doc/*.txt", "sub/doc/a.txt", false, false)]
    [InlineData("**/foo", "foo", true, true)]
    [InlineData("**/foo", "a/b/foo", false, true)]
    [InlineData("a/**/b", "a/b", true, true)]
    [InlineData("a/**/b", "a/x/y/b", true, true)]
    [InlineData("abc/**", "abc/x/y", false, true)]
    [InlineData("abc/**", "abc", true, false)]
    [InlineData("?.txt", "a.txt", false, true)]
    [InlineData("?.txt", "ab.txt", false, false)]
    [InlineData("[ab].txt", "b.txt", false, true)]
    [InlineData("[!ab].txt", "b.txt", false, false)]
    [InlineData("\\#x", "#x", false, true)]
    [InlineData("trail   ", "trail", false, true)]
    public void Rule_Semantics_FollowGitignore(string pattern, string path, bool isDir, bool expected)
    {
        var rule = GitIgnoreRule.Parse(pattern, ignoreCase: false);
        Assert.NotNull(rule);
        Assert.Equal(expected, rule.IsMatch(path, isDir));
    }

    [Theory]
    [InlineData("")]
    [InlineData("# comment")]
    [InlineData("   ")]
    [InlineData("/")]
    public void Rule_BlankCommentOrRoot_IsNull(string line) => Assert.Null(GitIgnoreRule.Parse(line, ignoreCase: false));

    [Fact]
    public void Workspace_NegationReincludesFile()
    {
        using var ws = new TempWorkspace();
        ws.Write(".gitignore", "*.log\n!keep.log\n");
        var ig = new WorkspaceIgnore(ws.Root, ignoreCase: false);
        Assert.True(ig.IsIgnored("a.log", false));
        Assert.False(ig.IsIgnored("keep.log", false));
        Assert.False(ig.IsIgnored("src/keep.log", false));
    }

    [Fact]
    public void Workspace_FileInsideIgnoredDirectory_CannotBeReincluded()
    {
        using var ws = new TempWorkspace();
        ws.Write(".gitignore", "out/\n!out/keep.txt\n");
        var ig = new WorkspaceIgnore(ws.Root, ignoreCase: false);
        Assert.True(ig.IsIgnored("out/keep.txt", false));
    }

    [Fact]
    public void Workspace_DirContentsIgnoredButOneReincluded()
    {
        using var ws = new TempWorkspace();
        ws.Write(".gitignore", "out/*\n!out/keep.txt\n");
        var ig = new WorkspaceIgnore(ws.Root, ignoreCase: false);
        Assert.False(ig.IsIgnored("out", true));
        Assert.True(ig.IsIgnored("out/x.txt", false));
        Assert.False(ig.IsIgnored("out/keep.txt", false));
    }

    [Fact]
    public void Workspace_NestedGitignore_OverridesParentAndIsRelativeToItsDir()
    {
        using var ws = new TempWorkspace();
        ws.Write(".gitignore", "*.gen\n");
        ws.Write("pkg/.gitignore", "!*.gen\n/local.txt\n");
        var ig = new WorkspaceIgnore(ws.Root, ignoreCase: false);
        Assert.True(ig.IsIgnored("a.gen", false));
        Assert.False(ig.IsIgnored("pkg/a.gen", false));
        Assert.True(ig.IsIgnored("pkg/local.txt", false));
        Assert.False(ig.IsIgnored("local.txt", false));
        Assert.False(ig.IsIgnored("pkg/sub/local.txt", false));
    }

    [Fact]
    public void Workspace_InfoExcludeApplies_AndGitignoreOverridesIt()
    {
        using var ws = new TempWorkspace();
        ws.Write(".git/info/exclude", "secret.txt\nboth.txt\n");
        ws.Write(".gitignore", "!both.txt\n");
        var ig = new WorkspaceIgnore(ws.Root, ignoreCase: false);
        Assert.True(ig.IsIgnored("secret.txt", false));
        Assert.False(ig.IsIgnored("both.txt", false));
    }

    [Fact]
    public void Workspace_GitAndSpillAlwaysSkipped_NoFixedToolchainList_LTP034()
    {
        using var ws = new TempWorkspace();
        var ig = new WorkspaceIgnore(ws.Root, ignoreCase: false);
        Assert.True(ig.IsIgnored(".git", true));
        Assert.True(ig.IsIgnored("sub/.git/HEAD", false));
        Assert.True(ig.IsIgnored(OutputCap.SpillDirectoryName, true));
        Assert.False(ig.IsIgnored("node_modules", true));
        Assert.False(ig.IsIgnored("bin", true));
        Assert.False(ig.IsIgnored("target", true));
    }

    [Fact]
    public void Rule_PathologicalPattern_LinearTime_CorrectResult()
    {
        var rule = GitIgnoreRule.Parse("*a*a*a*a*a*a*a*a*a*a*b", ignoreCase: false);
        Assert.NotNull(rule);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.False(rule.IsMatch(new string('a', 4000), false));
        Assert.False(rule.IsMatch("dir/" + new string('a', 4000), false));
        Assert.True(rule.IsMatch("aaaaaaaaaab", false));
        Assert.True(rule.IsMatch("x/aaaaaaaaaab", false));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"took {watch.Elapsed}");
    }

    [Fact]
    public void Rule_IgnoreCase_CompilesWithLinearEngineAndMatches()
    {
        var log = GitIgnoreRule.Parse("*.LOG", ignoreCase: true);
        Assert.NotNull(log);
        Assert.True(log.IsMatch("dir/a.log", false));
        var bad = GitIgnoreRule.Parse("*A*a*a*a*a*a*a*a*a*a*B", ignoreCase: true);
        Assert.NotNull(bad);
        Assert.False(bad.IsMatch(new string('a', 4000), false));
        Assert.True(bad.IsMatch("AAAAAAAAAAb", false));
        Assert.NotNull(GitIgnoreRule.Parse("[a-z]?.txt", ignoreCase: true));
    }

    [Fact]
    public void Workspace_GitInfoLinkedOutside_ExcludeIsNotRead()
    {
        using var ws = new TempWorkspace();
        Directory.CreateDirectory(Path.Combine(ws.Outside, "info"));
        File.WriteAllText(Path.Combine(ws.Outside, "info", "exclude"), "a.txt\n");
        Directory.CreateDirectory(ws.PathOf(".git"));
        if (!TempWorkspace.TryLink(ws.PathOf(".git/info"), Path.Combine(ws.Outside, "info"), directory: true))
        {
            return;
        }
        Assert.False(new WorkspaceIgnore(ws.Root, ignoreCase: false).IsIgnored("a.txt", false));
    }

    [Fact]
    public void Workspace_GitDirLinkedOutside_ExcludeIsNotRead()
    {
        using var ws = new TempWorkspace();
        Directory.CreateDirectory(Path.Combine(ws.Outside, "info"));
        File.WriteAllText(Path.Combine(ws.Outside, "info", "exclude"), "a.txt\n");
        if (!TempWorkspace.TryLink(ws.PathOf(".git"), ws.Outside, directory: true))
        {
            return;
        }
        Assert.False(new WorkspaceIgnore(ws.Root, ignoreCase: false).IsIgnored("a.txt", false));
    }

    [Fact]
    public void Workspace_NestedGitignoreThroughLinkOrAsLink_IsNotRead()
    {
        using var ws = new TempWorkspace();
        Directory.CreateDirectory(Path.Combine(ws.Outside, "pkg"));
        File.WriteAllText(Path.Combine(ws.Outside, "pkg", ".gitignore"), "x.txt\n");
        File.WriteAllText(Path.Combine(ws.Outside, "ignore"), "y.txt\n");
        Directory.CreateDirectory(ws.PathOf("real"));
        if (!TempWorkspace.TryLink(ws.PathOf("pkg"), Path.Combine(ws.Outside, "pkg"), directory: true)
            || !TempWorkspace.TryLink(ws.PathOf("real/.gitignore"), Path.Combine(ws.Outside, "ignore"), directory: false))
        {
            return;
        }
        var ig = new WorkspaceIgnore(ws.Root, ignoreCase: false);
        Assert.False(ig.IsIgnored("pkg/x.txt", false));
        Assert.False(ig.IsIgnored("real/y.txt", false));
    }

    [Fact]
    public void Workspace_UnderRequestedPath_AncestorsAtOrAboveDoNotIgnore()
    {
        using var ws = new TempWorkspace();
        ws.Write(".gitignore", "node_modules/\n*.log\n");
        var ig = new WorkspaceIgnore(ws.Root, ignoreCase: false);
        Assert.True(ig.IsIgnored("node_modules/lodash/a.js", false));
        Assert.False(ig.IsIgnored("node_modules/lodash/a.js", false, under: "node_modules/lodash"));
        Assert.False(ig.IsIgnored("node_modules/lodash/a.js", false, under: "node_modules"));
        Assert.True(ig.IsIgnored("node_modules/lodash/a.log", false, under: "node_modules/lodash"));
        Assert.True(ig.IsIgnored("node_modules/lodash/a.js", false, under: "."));
    }
}
