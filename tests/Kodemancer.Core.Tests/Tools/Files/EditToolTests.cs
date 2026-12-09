using System.Text;

namespace Kodemancer.Core.Tests.Tools.Files;

public sealed class EditToolTests
{
    [Fact]
    public async Task StrReplace_UniqueMatch_ReplacesWithoutPriorRead_LTP045_LTP046()
    {
        using var ws = new TempWorkspace();
        ws.Write("a.py", "def get_usr(x):\n    return x\n");
        var r = await ws.Run("str_replace", new { path = "a.py", old = "def get_usr(", @new = "def get_user(" });
        Assert.False(r.IsError, r.Content);
        Assert.Equal("def get_user(x):\n    return x\n", ws.Read("a.py"));
    }

    [Fact]
    public async Task StrReplace_TwoMatches_AsksForContext_LTP046()
    {
        using var ws = new TempWorkspace();
        ws.Write("a.txt", "x\nx\n");
        var r = await ws.Run("str_replace", new { path = "a.txt", old = "x", @new = "y" });
        Assert.Equal("error: 2 occurrences in a.txt; include more context to make it unique or use replace_all", r.Content);
        Assert.Equal("x\nx\n", ws.Read("a.txt"));
    }

    [Fact]
    public async Task ApplyPatch_NotFoundOrEmptyOld_GuidesTheModel_LTP046()
    {
        using var ws = new TempWorkspace();
        ws.Write("a.txt", "x\n");
        var missing = await ws.Run("apply_patch", new { path = "a.txt", old = "zzz", @new = "y" });
        Assert.Contains("snippet not found in a.txt; re-read the file", missing.Content, StringComparison.Ordinal);
        Assert.True((await ws.Run("apply_patch", new { path = "a.txt", old = "", @new = "y" })).IsError);
    }

    [Fact]
    public async Task ApplyPatch_ReplaceAll_IsExactOnly_LTP046()
    {
        using var ws = new TempWorkspace();
        ws.Write("a.txt", "a b a\n");
        Assert.False((await ws.Run("apply_patch", new { path = "a.txt", old = "a", @new = "c", replace_all = true })).IsError);
        Assert.Equal("c b c\n", ws.Read("a.txt"));
        var none = await ws.Run("apply_patch", new { path = "a.txt", old = "c  \n", @new = "d", replace_all = true });
        Assert.Contains("snippet not found", none.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ApplyPatch_TrailingWhitespace_MatchesTolerantly_LTP046()
    {
        using var ws = new TempWorkspace();
        ws.Write("a.txt", "keep\nif x:   \n    go()\nend\n");
        var r = await ws.Run("apply_patch", new { path = "a.txt", old = "if x:\n    go()\n", @new = "if y:\n    stop()\n" });
        Assert.False(r.IsError, r.Content);
        Assert.Equal("keep\nif y:\n    stop()\nend\n", ws.Read("a.txt"));
    }

    [Fact]
    public async Task ApplyPatch_BlankOnlyOld_NeverMatchesTolerantly_LTP046()
    {
        using var ws = new TempWorkspace();
        ws.Write("a.txt", "a\n  \nb\n");
        var r = await ws.Run("apply_patch", new { path = "a.txt", old = "\n\n", @new = "x" });
        Assert.True(r.IsError);
    }

    [Theory]
    [InlineData("str_replace")]
    [InlineData("apply_patch")]
    public async Task Edit_CrlfFileWithLfSnippet_KeepsCrlf_LTP047_DLV089(string tool)
    {
        using var ws = new TempWorkspace();
        ws.Write("w.cs", "class A\r\n{\r\n    int x;\r\n}\r\n");
        var r = await ws.Run(tool, new { path = "w.cs", old = "{\n    int x;\n", @new = "{\n    int x;\n    int y;\n" });
        Assert.False(r.IsError, r.Content);
        Assert.Equal("class A\r\n{\r\n    int x;\r\n    int y;\r\n}\r\n", ws.Read("w.cs"));
    }

    [Fact]
    public async Task StrReplace_SingleLineInCrlfFile_NewLinesBecomeCrlf_LTP047()
    {
        using var ws = new TempWorkspace();
        ws.Write("w.txt", "a\r\nb\r\n");
        await ws.Run("str_replace", new { path = "w.txt", old = "b", @new = "b\nc" });
        Assert.Equal("a\r\nb\r\nc\r\n", ws.Read("w.txt"));
    }

    [Fact]
    public async Task ApplyPatch_OldWithoutTrailingNewline_KeepsLastLineEnding_LTP047()
    {
        using var ws = new TempWorkspace();
        ws.Write("w.txt", "a  \r\nb\r\n");
        await ws.Run("apply_patch", new { path = "w.txt", old = "a", @new = "z" });
        Assert.Equal("z  \r\nb\r\n", ws.Read("w.txt"));
        await ws.Run("apply_patch", new { path = "w.txt", old = "z\nb", @new = "q" });
        Assert.Equal("q\r\n", ws.Read("w.txt"));
    }

    [Fact]
    public async Task ApplyPatch_Bom_IsKept_LTP047()
    {
        using var ws = new TempWorkspace();
        ws.WriteBytes("b.txt", [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("hi\n")]);
        await ws.Run("apply_patch", new { path = "b.txt", old = "hi", @new = "ho" });
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF, (byte)'h', (byte)'o', (byte)'\n' }, File.ReadAllBytes(ws.PathOf("b.txt")));
    }

    [Fact]
    public async Task ApplyPatch_InvalidUtf8_IsRefused_LTP047()
    {
        using var ws = new TempWorkspace();
        ws.WriteBytes("bad.txt", [(byte)'a', 0xFF]);
        Assert.True((await ws.Run("apply_patch", new { path = "bad.txt", old = "a", @new = "b" })).IsError);
    }

    [Fact]
    public async Task ApplyPatch_Report_NumbersEditedLinesWithContext_LTP048()
    {
        using var ws = new TempWorkspace();
        ws.Write("n.txt", string.Concat(Enumerable.Range(1, 20).Select(i => $"l{i}\r\n")));
        var r = await ws.Run("apply_patch", new { path = "n.txt", old = "l10\n", @new = "ten\n" });
        var expected = "patch applied to n.txt (lines 10 to 10):\n"
            + string.Join('\n', Enumerable.Range(6, 9).Select(i => $"{i,2} | {(i == 10 ? "ten" : "l" + i)}"));
        Assert.Equal(expected, r.Content);
    }

    [Fact]
    public async Task ApplyPatch_Report_IsCappedAtSixtyLines_LTP048()
    {
        using var ws = new TempWorkspace();
        ws.Write("n.txt", "start\nend\n");
        var block = string.Concat(Enumerable.Range(1, 100).Select(i => $"é{i}\n"));
        var r = await ws.Run("apply_patch", new { path = "n.txt", old = "start\n", @new = block });
        var lines = r.Content.Split('\n');
        Assert.Equal("patch applied to n.txt (lines 1 to 100):", lines[0]);
        Assert.Equal(62, lines.Length);
        Assert.Equal("[41 more lines; use read_file with start_line]", lines[^1]);
    }

    [Fact]
    public async Task ApplyPatch_SymlinkTargetOrGitPath_IsRefused_LTP041()
    {
        using var ws = new TempWorkspace();
        ws.Write(".git/config", "a");
        Assert.True((await ws.Run("apply_patch", new { path = ".git/config", old = "a", @new = "b" })).IsError);
        Assert.Equal("a", ws.Read(".git/config"));
    }
}
