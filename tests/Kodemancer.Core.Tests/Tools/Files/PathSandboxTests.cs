using Kodemancer.Core.Tools.Files;

namespace Kodemancer.Core.Tests.Tools.Files;

public sealed class PathSandboxTests
{
    [Theory]
    [InlineData("../secret.txt")]
    [InlineData("a/../../secret.txt")]
    [InlineData("a/..")]
    [InlineData("..\\outside\\secret.txt")]
    [InlineData("/etc/passwd")]
    [InlineData("\\rooted")]
    [InlineData("C:\\Windows\\x")]
    [InlineData("C:foo")]
    [InlineData("c:")]
    [InlineData("\\\\server\\share\\x")]
    [InlineData("//server/share/x")]
    [InlineData("\\\\?\\C:\\x")]
    [InlineData("\\\\.\\pipe\\x")]
    [InlineData("//?/C:/x")]
    [InlineData("file.txt:stream")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a\0b")]
    public void Resolve_EscapeOrForbiddenForm_IsRejected_LTP040(string raw)
    {
        using var ws = new TempWorkspace();
        Assert.False(ws.Context.Sandbox.Resolve(raw).IsSuccess);
        Assert.False(PathRules.Normalize(raw, windows: true).IsSuccess);
    }

    [Theory]
    [InlineData("CON")]
    [InlineData("nul.txt")]
    [InlineData("src/com1")]
    [InlineData("LPT9.log")]
    [InlineData("aux ")]
    [InlineData("Prn.")]
    [InlineData("a?b")]
    public void Normalize_WindowsReservedNameOrChar_IsRejected_LTP040(string raw)
    {
        Assert.False(PathRules.Normalize(raw, windows: true).IsSuccess);
    }

    [Fact]
    public void Normalize_ReservedNameOffWindows_IsAccepted_LTP040()
    {
        Assert.True(PathRules.Normalize("con", windows: false).IsSuccess);
    }

    [Fact]
    public void Normalize_WindowsTrailingDotsAndSpaces_AreStripped_LTP040()
    {
        Assert.Equal("dir/a.txt", PathRules.Normalize("dir. /a.txt. .", windows: true).Value);
    }

    [Fact]
    public void Normalize_BothSeparatorsAndDots_AreNormalized_LTP040()
    {
        Assert.Equal("a/b/c.txt", PathRules.Normalize(".\\a/./b\\c.txt", windows: false).Value);
        Assert.Equal(".", PathRules.Normalize(".", windows: false).Value);
    }

    [Fact]
    public void IsUnder_ComparesCaseInsensitivelyOnlyWhenAsked_LTP040_DLV089()
    {
        var root = Path.Combine(Path.GetTempPath(), "Root", "WS");
        var other = Path.Combine(Path.GetTempPath(), "root", "ws", "x.txt");
        Assert.True(PathRules.IsUnder(root, other, ignoreCase: true));
        Assert.False(PathRules.IsUnder(root, other, ignoreCase: false));
        Assert.False(PathRules.IsUnder(root, root + "2", ignoreCase: true));
    }

    [Fact]
    public void Resolve_BackslashSeparator_ResolvesInsideRoot_LTP040()
    {
        using var ws = new TempWorkspace();
        ws.Write("sub/a.txt", "x");
        var resolved = ws.Context.Sandbox.Resolve("sub\\a.txt");
        Assert.True(resolved.IsSuccess);
        Assert.Equal("sub/a.txt", resolved.Value.Relative);
    }

    [Fact]
    public void Resolve_AbsolutePathInsideRoot_IsStillRejected_LTP040()
    {
        using var ws = new TempWorkspace();
        ws.Write("a.txt", "x");
        Assert.False(ws.Context.Sandbox.Resolve(ws.PathOf("a.txt")).IsSuccess);
    }

    [Fact]
    public async Task ReadAndWrite_SymlinkedDirectoryOutside_AreRejected_LTP040()
    {
        using var ws = new TempWorkspace();
        if (!TempWorkspace.TryLink(ws.PathOf("out"), ws.Outside, directory: true))
        {
            return;
        }
        var read = await ws.Run("read_file", new { path = "out/secret.txt" });
        var write = await ws.Run("write_file", new { path = "out/new.txt", content = "x" });
        Assert.True(read.IsError);
        Assert.True(write.IsError);
        Assert.False(File.Exists(Path.Combine(ws.Outside, "new.txt")));
    }

    [Fact]
    public async Task Read_SymlinkedFileOutside_IsRejected_LTP040()
    {
        using var ws = new TempWorkspace();
        if (!TempWorkspace.TryLink(ws.PathOf("s.txt"), Path.Combine(ws.Outside, "secret.txt"), directory: false))
        {
            return;
        }
        var read = await ws.Run("read_file", new { path = "s.txt" });
        Assert.True(read.IsError);
        Assert.DoesNotContain("top secret", read.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Write_DanglingSymlinkPointingOutside_IsRejected_LTP040()
    {
        using var ws = new TempWorkspace();
        var target = Path.Combine(ws.Outside, "planted.txt");
        if (!TempWorkspace.TryLink(ws.PathOf("d.txt"), target, directory: false))
        {
            return;
        }
        var write = await ws.Run("write_file", new { path = "d.txt", content = "x" });
        Assert.True(write.IsError);
        Assert.False(File.Exists(target));
    }

    [Fact]
    public async Task Write_TargetThatIsSymlinkInsideRoot_IsRejected_LTP041()
    {
        using var ws = new TempWorkspace();
        ws.Write("real.txt", "x");
        if (!TempWorkspace.TryLink(ws.PathOf("alias.txt"), ws.PathOf("real.txt"), directory: false))
        {
            return;
        }
        Assert.False((await ws.Run("read_file", new { path = "alias.txt" })).IsError);
        var write = await ws.Run("write_file", new { path = "alias.txt", content = "y" });
        Assert.True(write.IsError);
        Assert.Equal("x", ws.Read("real.txt"));
    }

    [Theory]
    [InlineData(".git/hooks/pre-commit")]
    [InlineData("sub/.GIT/config")]
    public async Task Write_IntoGitDirectory_IsRejected_LTP041(string rel)
    {
        using var ws = new TempWorkspace();
        var write = await ws.Run("write_file", new { path = rel, content = "x" });
        Assert.True(write.IsError);
        Assert.False(File.Exists(ws.PathOf(rel)));
    }

    [Fact]
    public async Task Write_DirectoryTarget_IsRejected_LTP043()
    {
        using var ws = new TempWorkspace();
        Directory.CreateDirectory(ws.PathOf("dir"));
        var write = await ws.Run("write_file", new { path = "dir", content = "x" });
        Assert.True(write.IsError);
        Assert.Contains("directory", write.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WriteAndRead_LongPath_Work_DLV089()
    {
        using var ws = new TempWorkspace();
        var rel = string.Join('/', Enumerable.Range(0, 8).Select(i => new string((char)('a' + i), 40))) + "/f.txt";
        Assert.True(rel.Length > 300);
        var write = await ws.Run("write_file", new { path = rel, content = "deep" });
        Assert.False(write.IsError, write.Content);
        var read = await ws.Run("read_file", new { path = rel });
        Assert.Equal("deep", read.Content);
    }

    [Fact]
    public void Resolve_CaseVariantOnWindows_StaysInsideRoot_DLV089()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        using var ws = new TempWorkspace();
        ws.Write("Sub/A.txt", "x");
        Assert.True(ws.Context.Sandbox.Resolve("sub/a.TXT").IsSuccess);
    }
}
