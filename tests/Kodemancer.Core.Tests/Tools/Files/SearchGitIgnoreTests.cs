namespace Kodemancer.Core.Tests.Tools.Files;

/// <summary>M1-17 (market audit Q8, LTP-049): search and list_dir respect .gitignore; regex errors and timeouts are clear.</summary>
public sealed class SearchGitIgnoreTests
{
    [Fact]
    public async Task Search_WithoutGitignore_SearchesToolchainFolders()
    {
        using var ws = new TempWorkspace();
        ws.Write("node_modules/m.js", "hit");
        ws.Write("bin/x.txt", "hit");
        ws.Write(".git/HEAD", "hit");
        Assert.Equal("bin/x.txt:1: hit\nnode_modules/m.js:1: hit", (await ws.Run("search", new { pattern = "hit" })).Content);
    }

    [Fact]
    public async Task Search_RespectsNestedGitignoreAndNegation()
    {
        using var ws = new TempWorkspace();
        ws.Write(".gitignore", "*.gen\nout/\n");
        ws.Write("a.gen", "hit");
        ws.Write("out/x.txt", "hit");
        ws.Write("pkg/.gitignore", "!keep.gen\n");
        ws.Write("pkg/keep.gen", "hit");
        ws.Write("pkg/drop.gen", "hit");
        ws.Write("src/a.txt", "hit");
        Assert.Equal("pkg/keep.gen:1: hit\nsrc/a.txt:1: hit", (await ws.Run("search", new { pattern = "hit" })).Content);
    }

    [Fact]
    public async Task ListDir_HidesGitAndGitignoredEntries()
    {
        using var ws = new TempWorkspace();
        ws.Write(".gitignore", "bin/\n*.log\n");
        ws.Write(".git/HEAD", "");
        ws.Write("bin/x", "");
        ws.Write("a.log", "");
        ws.Write("src/a.cs", "");
        Assert.Equal(".gitignore\nsrc/", (await ws.Run("list_dir", new { })).Content);
    }

    [Fact]
    public async Task Search_InvalidRegex_ClearError()
    {
        using var ws = new TempWorkspace();
        ws.Write("a.txt", "x");
        var r = await ws.Run("search", new { pattern = "a[", regex = true });
        Assert.True(r.IsError);
        Assert.Contains("invalid regex", r.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Search_CatastrophicRegex_TimesOutWithClearError()
    {
        using var ws = new TempWorkspace();
        ws.Write("a.txt", new string('a', 40) + "!");
        var r = await ws.Run("search", new { pattern = "^(a+)+$", regex = true });
        Assert.True(r.IsError);
        Assert.Contains("regex timed out", r.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Search_IgnoreCaseFlag_AppliesToRegexAndLiteral()
    {
        using var ws = new TempWorkspace();
        ws.Write("a.txt", "Hello\n");
        Assert.Equal("no results", (await ws.Run("search", new { pattern = "hello" })).Content);
        Assert.Equal("a.txt:1: Hello", (await ws.Run("search", new { pattern = "hello", ignore_case = true })).Content);
        Assert.Equal("a.txt:1: Hello", (await ws.Run("search", new { pattern = "h.llo", regex = true, ignore_case = true })).Content);
    }

    [Fact]
    public async Task Search_GlobFilterCombinesWithGitignore()
    {
        using var ws = new TempWorkspace();
        ws.Write(".gitignore", "gen/\n");
        ws.Write("gen/a.cs", "hit");
        ws.Write("src/a.cs", "hit");
        ws.Write("src/a.txt", "hit");
        Assert.Equal("src/a.cs:1: hit", (await ws.Run("search", new { pattern = "hit", glob = "**/*.cs" })).Content);
    }

    [Fact]
    public async Task SearchAndListDir_ExplicitPathInsideIgnoredDir_AreSearchedAndListed_RulesBelowStillApply()
    {
        using var ws = new TempWorkspace();
        ws.Write(".gitignore", "node_modules/\n*.log\n");
        ws.Write("node_modules/lodash/a.js", "hit");
        ws.Write("node_modules/lodash/sub/b.js", "hit");
        ws.Write("node_modules/lodash/x.log", "hit");
        ws.Write("node_modules/lodash/.gitignore", "dist/\n");
        ws.Write("node_modules/lodash/dist/c.js", "hit");
        // Like ripgrep: a named path is searched; ignore rules filter only what is found below it.
        Assert.Equal(
            "node_modules/lodash/a.js:1: hit\nnode_modules/lodash/sub/b.js:1: hit",
            (await ws.Run("search", new { pattern = "hit", path = "node_modules/lodash" })).Content);
        Assert.Equal(
            "node_modules/lodash/a.js:1: hit\nnode_modules/lodash/sub/b.js:1: hit",
            (await ws.Run("search", new { pattern = "hit", path = "node_modules" })).Content);
        Assert.Equal(".gitignore\na.js\nsub/", (await ws.Run("list_dir", new { path = "node_modules/lodash" })).Content);
        Assert.Equal("lodash/", (await ws.Run("list_dir", new { path = "node_modules" })).Content);
        // From the root the ignored directory stays skipped.
        Assert.Equal("no results", (await ws.Run("search", new { pattern = "hit" })).Content);
        Assert.Equal(".gitignore", (await ws.Run("list_dir", new { })).Content);
    }

    [Fact]
    public async Task Search_PathologicalGitignoreRuleAndLongName_CompletesWithCorrectResult()
    {
        using var ws = new TempWorkspace();
        ws.Write(".gitignore", "*a*a*a*a*a*a*a*a*a*a*b\n");
        var longName = new string('a', 200);
        ws.Write(longName, "hit");
        ws.Write("aaaaaaaaaab", "hit");
        ws.Write("ok.txt", "hit");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var r = await ws.Run("search", new { pattern = "hit" });
        Assert.False(r.IsError, r.Content);
        Assert.Equal($"{longName}:1: hit\nok.txt:1: hit", r.Content);
        Assert.Equal($"{longName}\nok.txt", string.Join('\n', (await ws.Run("list_dir", new { })).Content.Split('\n').Where(l => l != ".gitignore")));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"took {watch.Elapsed}");
    }

    [Fact]
    public async Task Search_GitDirLinkedOutside_OutsideExcludeIsNotRead()
    {
        using var ws = new TempWorkspace();
        Directory.CreateDirectory(Path.Combine(ws.Outside, "info"));
        File.WriteAllText(Path.Combine(ws.Outside, "info", "exclude"), "a.txt\n");
        if (!TempWorkspace.TryLink(ws.PathOf(".git"), ws.Outside, directory: true))
        {
            return;
        }
        ws.Write("a.txt", "hit");
        Assert.Equal("a.txt:1: hit", (await ws.Run("search", new { pattern = "hit" })).Content);
        Assert.Equal("a.txt", (await ws.Run("list_dir", new { })).Content);
    }
}
