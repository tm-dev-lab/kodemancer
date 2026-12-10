using Kodemancer.Core.Tools.Files;

namespace Kodemancer.Core.Tests.Tools.Files;

public sealed class ListSearchToolTests
{
    [Fact]
    public async Task ListDir_SortsAndMarksDirectories_LTP049()
    {
        using var ws = new TempWorkspace();
        ws.Write("b.txt", "");
        ws.Write("a/x.txt", "");
        Directory.CreateDirectory(ws.PathOf("c"));
        Assert.Equal("a/\nb.txt\nc/", (await ws.Run("list_dir", new { })).Content);
        Assert.Equal("(empty)", (await ws.Run("list_dir", new { path = "c" })).Content);
        Assert.True((await ws.Run("list_dir", new { path = "b.txt" })).IsError);
        Assert.True((await ws.Run("list_dir", new { path = ".." })).IsError);
    }

    [Fact]
    public async Task Search_LiteralFindsHitsAndSkipsGitignoredDirs_LTP049_M1_17()
    {
        using var ws = new TempWorkspace();
        ws.Write(".gitignore", "node_modules/\nbin/\nobj/\n");
        ws.Write("src/users.py", "def get_usr(x):\n    pass\n");
        ws.Write("src/report.py", "from users import get_usr\n");
        ws.Write("node_modules/m.js", "get_usr");
        ws.Write(".git/HEAD", "get_usr");
        ws.Write("bin/Debug/x.txt", "get_usr");
        ws.Write("obj/y.txt", "get_usr");
        var r = await ws.Run("search", new { pattern = "get_usr" });
        Assert.Equal("src/report.py:1: from users import get_usr\nsrc/users.py:1: def get_usr(x):", r.Content);
    }

    [Fact]
    public async Task Search_LiteralDoesNotInterpretRegex_RegexFlagDoes_LTP049()
    {
        using var ws = new TempWorkspace();
        ws.Write("a.txt", "a.c\nabc\n");
        Assert.Equal("a.txt:1: a.c", (await ws.Run("search", new { pattern = "a.c" })).Content);
        Assert.Equal("a.txt:1: a.c\na.txt:2: abc", (await ws.Run("search", new { pattern = "a.c", regex = true })).Content);
        Assert.True((await ws.Run("search", new { pattern = "(", regex = true })).IsError);
    }

    [Fact]
    public async Task Search_GlobFilterAndPath_Narrow_LTP042_LTP049()
    {
        using var ws = new TempWorkspace();
        ws.Write("src/a.py", "hit\n");
        ws.Write("src/a.txt", "hit\n");
        ws.Write("docs/b.py", "hit\n");
        Assert.Equal("docs/b.py:1: hit\nsrc/a.py:1: hit", (await ws.Run("search", new { pattern = "hit", glob = "*.py" })).Content);
        Assert.Equal("src/a.py:1: hit", (await ws.Run("search", new { pattern = "hit", glob = "src/**/*.py" })).Content);
        Assert.Equal("src/a.txt:1: hit", (await ws.Run("search", new { pattern = "hit", path = "src/a.txt" })).Content);
    }

    [Fact]
    public async Task Search_EmptyPatternNoHitsAndBigFiles_LTP049_LTP043()
    {
        using var ws = new TempWorkspace();
        ws.Write("big.txt", "needle\n" + new string('x', 1024 * 1024));
        Assert.True((await ws.Run("search", new { pattern = "" })).IsError);
        Assert.Equal("no results", (await ws.Run("search", new { pattern = "needle" })).Content);
    }

    [Fact]
    public async Task Search_AtLimit_AddsLimitAndPerFileSummary_LTP049()
    {
        using var ws = new TempWorkspace();
        for (var i = 0; i < 25; i++)
        {
            ws.Write($"f{i:D2}.txt", "hit\nhit\n");
        }
        var r = await ws.Run("search", new { pattern = "hit", max_results = 30 });
        var lines = r.Content.Split('\n');
        Assert.Equal(32, lines.Length);
        Assert.Equal("[limit of 30 results reached]", lines[30]);
        Assert.StartsWith("[per file: f00.txt: 2, f01.txt: 2", lines[31], StringComparison.Ordinal);
        Assert.EndsWith("(+5 files)]", lines[31], StringComparison.Ordinal);
        var clamped = await ws.Run("search", new { pattern = "hit", max_results = 5000 });
        Assert.DoesNotContain("[limit", clamped.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Search_DoesNotFollowSymlinks_LTP049()
    {
        using var ws = new TempWorkspace();
        if (!TempWorkspace.TryLink(ws.PathOf("out"), ws.Outside, directory: true))
        {
            return;
        }
        Assert.Equal("no results", (await ws.Run("search", new { pattern = "secret" })).Content);
    }

    [Theory]
    [InlineData("**/*.cs", "a/b/c.cs", true)]
    [InlineData("**/*.cs", "c.cs", true)]
    [InlineData("src/*.cs", "src/a/b.cs", false)]
    [InlineData("src/**", "src/a/b.cs", true)]
    [InlineData("a?.txt", "ab.txt", false)]
    [InlineData("a?.txt", "a?.txt", true)]
    public void Glob_MatchesSegmentSemantics_LTP042(string glob, string path, bool expected)
    {
        Assert.Equal(expected, Glob.IsMatch(glob, path, ignoreCase: false));
    }
}
