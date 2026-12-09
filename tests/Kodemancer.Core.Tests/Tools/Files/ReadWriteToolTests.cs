using System.Diagnostics;
using System.Text;

namespace Kodemancer.Core.Tests.Tools.Files;

public sealed class ReadWriteToolTests
{
    [Fact]
    public async Task ReadFile_SmallFileWithoutRange_ReturnsVerbatimWithCrlf_LTP044_DLV089()
    {
        using var ws = new TempWorkspace();
        ws.Write("a.txt", "one\r\ntwo\r\n");
        var r = await ws.Run("read_file", new { path = "a.txt" });
        Assert.False(r.IsError);
        Assert.Equal("one\r\ntwo\r\n", r.Content);
    }

    [Fact]
    public async Task ReadFile_Range_HasHeaderAndAcceptsNumericStrings_LTP044()
    {
        using var ws = new TempWorkspace();
        ws.Write("a.txt", "1\n2\n3\n4\n5\n");
        var r = await ws.RunJson("read_file", "{\"path\":\"a.txt\",\"start_line\":\"2\",\"max_lines\":2}");
        Assert.Equal("lines 2 to 3 of 5\n2\n3\n", r.Content);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("\"abc\"")]
    [InlineData("1.5")]
    public async Task ReadFile_InvalidRange_IsError_LTP044(string value)
    {
        using var ws = new TempWorkspace();
        ws.Write("a.txt", "x\n");
        var r = await ws.RunJson("read_file", "{\"path\":\"a.txt\",\"start_line\":" + value + "}");
        Assert.True(r.IsError);
        Assert.Contains("must be an integer >= 1", r.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReadFile_StartPastEnd_SaysNone_LTP044()
    {
        using var ws = new TempWorkspace();
        ws.Write("a.txt", "1\n2\n");
        var r = await ws.Run("read_file", new { path = "a.txt", start_line = 9 });
        Assert.Equal("lines: none (start_line 9 is past the end; file has 2 lines)", r.Content);
    }

    [Fact]
    public async Task ReadFile_DirectoryOrMissing_IsError_LTP044()
    {
        using var ws = new TempWorkspace();
        Directory.CreateDirectory(ws.PathOf("d"));
        Assert.True((await ws.Run("read_file", new { path = "d" })).IsError);
        Assert.True((await ws.Run("read_file", new { path = "nope.txt" })).IsError);
    }

    [Fact]
    public async Task ReadFile_LargeFile_IsCutAtLineWithFooterWithinBudget_LTP044()
    {
        using var ws = new TempWorkspace();
        var text = string.Concat(Enumerable.Range(1, 2000).Select(i => $"line {i:D5}\n"));
        ws.Write("big.txt", text);
        var r = await ws.Run("read_file", new { path = "big.txt" });
        Assert.False(r.IsError);
        Assert.True(Encoding.UTF8.GetByteCount(r.Content) <= 16 * 1024);
        Assert.StartsWith("line 00001\n", r.Content, StringComparison.Ordinal);
        Assert.EndsWith("[file has 2000 lines; use start_line/max_lines to read the rest]", r.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReadFile_SingleHugeLine_IsCutItself_LTP044()
    {
        using var ws = new TempWorkspace();
        ws.Write("one.txt", new string('x', 40_000));
        var r = await ws.Run("read_file", new { path = "one.txt" });
        Assert.True(Encoding.UTF8.GetByteCount(r.Content) <= 16 * 1024);
        Assert.Contains("[file has 1 lines", r.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReadFile_OverOneMiB_StreamsRequestedRange_LTP043()
    {
        using var ws = new TempWorkspace();
        var sb = new StringBuilder();
        for (var i = 1; i <= 120_000; i++)
        {
            sb.Append("row ").Append(i).Append('\n');
        }
        ws.Write("huge.txt", sb.ToString());
        Assert.True(new FileInfo(ws.PathOf("huge.txt")).Length > 1024 * 1024);
        var r = await ws.Run("read_file", new { path = "huge.txt", start_line = 100_000, max_lines = 2 });
        Assert.Equal("lines 100000 to 100001 of 120000\nrow 100000\nrow 100001\n", r.Content);
    }

    [Fact]
    public async Task ReadFile_OverSixtyFourMiB_IsRefused_LTP043()
    {
        using var ws = new TempWorkspace();
        using (var fs = File.Create(ws.PathOf("sparse.bin")))
        {
            fs.SetLength((64L * 1024 * 1024) + 1);
        }
        var r = await ws.Run("read_file", new { path = "sparse.bin", start_line = 1, max_lines = 1 });
        Assert.True(r.IsError);
    }

    [Fact]
    public async Task ReadFile_InvalidUtf8_BecomesReplacementChar_LTP043()
    {
        using var ws = new TempWorkspace();
        ws.WriteBytes("bad.txt", [(byte)'a', 0xFF, (byte)'b']);
        var r = await ws.Run("read_file", new { path = "bad.txt" });
        Assert.Equal("a�b", r.Content);
    }

    [Fact]
    public async Task ReadFile_Fifo_IsRejectedWithoutBlocking_LTP043()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        using var ws = new TempWorkspace();
        using (var p = Process.Start("mkfifo", ws.PathOf("pipe")))
        {
            await p.WaitForExitAsync();
        }
        var run = ws.Run("read_file", new { path = "pipe" });
        var done = await Task.WhenAny(run, Task.Delay(5000));
        Assert.Same(run, done);
        Assert.True((await run).IsError);
    }

    [Fact]
    public async Task WriteFile_NewFile_CreatesParentsAndKeepsBytes_DLV089()
    {
        using var ws = new TempWorkspace();
        var r = await ws.Run("write_file", new { path = "a/b/c.txt", content = "x\r\ny\n" });
        Assert.False(r.IsError, r.Content);
        Assert.Equal("x\r\ny\n", ws.Read("a/b/c.txt"));
    }

    [Fact]
    public async Task WriteFile_ExistingUnread_IsRefusedAndUnchanged_LTP045()
    {
        using var ws = new TempWorkspace();
        ws.Write("a.txt", "old");
        var r = await ws.Run("write_file", new { path = "a.txt", content = "new" });
        Assert.True(r.IsError);
        Assert.Contains("was not read in this session", r.Content, StringComparison.Ordinal);
        Assert.Equal("old", ws.Read("a.txt"));
    }

    [Fact]
    public async Task WriteFile_AfterRead_OverwritesAndAllowsSecondWrite_LTP045()
    {
        using var ws = new TempWorkspace();
        ws.Write("a.txt", "old");
        await ws.Run("read_file", new { path = "a.txt", start_line = 1, max_lines = 1 });
        Assert.False((await ws.Run("write_file", new { path = "a.txt", content = "new" })).IsError);
        Assert.False((await ws.Run("write_file", new { path = "a.txt", content = "newer" })).IsError);
        Assert.Equal("newer", ws.Read("a.txt"));
    }

    [Fact]
    public async Task WriteAndPatch_FileChangedAfterRead_AreStale_LTP045()
    {
        using var ws = new TempWorkspace();
        ws.Write("a.txt", "alpha\n");
        await ws.Run("read_file", new { path = "a.txt" });
        ws.Write("a.txt", "alpha edited elsewhere\n");
        var write = await ws.Run("write_file", new { path = "a.txt", content = "x" });
        var patch = await ws.Run("apply_patch", new { path = "a.txt", old = "alpha", @new = "beta" });
        var replace = await ws.Run("str_replace", new { path = "a.txt", old = "alpha", @new = "beta" });
        Assert.All(new[] { write, patch, replace }, r => Assert.Contains("changed since it was read", r.Content, StringComparison.Ordinal));
        Assert.Equal("alpha edited elsewhere\n", ws.Read("a.txt"));
    }

    [Fact]
    public async Task WriteFile_OverOneMiB_IsRefused_LTP043()
    {
        using var ws = new TempWorkspace();
        var r = await ws.Run("write_file", new { path = "big.txt", content = new string('x', (1024 * 1024) + 1) });
        Assert.True(r.IsError);
        Assert.False(File.Exists(ws.PathOf("big.txt")));
    }

    [Fact]
    public async Task WriteFile_MissingContent_IsErrorData_LTP008()
    {
        using var ws = new TempWorkspace();
        var r = await ws.Run("write_file", new { path = "a.txt" });
        Assert.True(r.IsError);
        Assert.Equal("error: field `content` (string) is required", r.Content);
    }
}
