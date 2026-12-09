using Kodemancer.Core.Tests.Tools.Files;
using Kodemancer.Core.Tools.Commands;
using Xunit.Abstractions;

namespace Kodemancer.Core.Tests.Tools.Commands;

public sealed class ProgramResolverTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData("./x")]
    [InlineData("bin/x")]
    [InlineData("../x")]
    [InlineData("/usr/../bin/sh")]
    [InlineData("~/bin/x")]
    public void CheckToken_RelativePathOrDotDot_IsRefused_LTP054(string token)
    {
        Assert.NotNull(ProgramResolver.CheckToken(token, windows: false));
    }

    [Theory]
    [InlineData(@"bin\x.exe")]
    [InlineData(@".\x.exe")]
    [InlineData(@"\tools\x.exe")]
    [InlineData("C:x.exe")]
    [InlineData("%USERPROFILE%\\x.exe")]
    public void CheckToken_WindowsRelativeOrVariableForms_AreRefused_LTP054(string token)
    {
        Assert.NotNull(ProgramResolver.CheckToken(token, windows: true));
    }

    [Theory]
    [InlineData("git", false)]
    [InlineData("/usr/bin/git", false)]
    [InlineData("git", true)]
    [InlineData(@"C:\Program Files\Git\cmd\git.exe", true)]
    public void CheckToken_BareOrAbsolute_IsAccepted_LTP054(string token, bool windows)
    {
        Assert.Null(ProgramResolver.CheckToken(token, windows));
    }

    [Fact]
    public void Resolve_BareName_FirstMatchInPath_SkipsRelativeAndEmptyEntries_LTP054()
    {
        var files = new HashSet<string>(StringComparer.Ordinal) { "/opt/a/tool", "/opt/b/tool", "rel/tool" };
        var r = ProgramResolver.Resolve("tool", ":rel:/opt/missing:/opt/a:/opt/b", null, windows: false, files.Contains);
        Assert.True(r.IsSuccess);
        Assert.Equal("/opt/a/tool", r.Value.Path);
        Assert.False(r.Value.IsShellWrapper);
        Assert.False(ProgramResolver.Resolve("nope", "/opt/a", null, windows: false, files.Contains).IsSuccess);
    }

    [Fact]
    public void Resolve_WindowsPathExt_CaseInsensitiveAndMarksBatchFiles_LTP053_LTP054()
    {
        // A fake NTFS: names compare case-insensitively.
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\tools\build.CMD", @"C:\Windows\System32\cmd.exe", @"C:\bin\git.exe" };
        const string path = @"C:\tools;""C:\bin"";C:\Windows\System32";
        var git = ProgramResolver.Resolve("GIT", path, ".com;.exe;.bat;.cmd", windows: true, files.Contains);
        Assert.Equal(@"C:\bin\GIT.exe", git.Value.Path);
        var build = ProgramResolver.Resolve("build", path, null, windows: true, files.Contains);
        Assert.True(build.Value.IsShellWrapper);
        var direct = ProgramResolver.Resolve("cmd.exe", path, null, windows: true, files.Contains);
        Assert.Equal(@"C:\Windows\System32\cmd.exe", direct.Value.Path);
        Assert.False(ProgramResolver.Resolve("cmd.txt", path, null, windows: true, files.Contains).IsSuccess);
    }

    [Fact]
    public void Resolve_RealPathOnPosix_FindsShAndRefusesNonExecutable_LTP054()
    {
        if (OperatingSystem.IsWindows())
        {
            output.WriteLine("skipped: POSIX PATH lookup");
            return;
        }
        var sh = ProgramResolver.Resolve("sh", "/usr/bin:/bin", null, windows: false, ProgramResolver.IsExecutableFile);
        Assert.True(sh.IsSuccess);
        Assert.EndsWith("/sh", sh.Value.Path, StringComparison.Ordinal);
        using var ws = new TempWorkspace();
        ws.Write("plain", "not executable");
        Assert.False(ProgramResolver.Resolve("plain", ws.Root, null, windows: false, ProgramResolver.IsExecutableFile).IsSuccess);
        Assert.False(ProgramResolver.Resolve(ws.Root, "/usr/bin", null, windows: false, ProgramResolver.IsExecutableFile).IsSuccess);
    }

    /// <summary>Windows only (runs in CI on windows-latest).</summary>
    [Fact]
    public void Resolve_RealPathExtOnWindows_FindsCmdAndBatchFile_LTP054()
    {
        if (!OperatingSystem.IsWindows())
        {
            output.WriteLine("skipped: PATHEXT resolution is Windows-only");
            return;
        }
        using var ws = new TempWorkspace();
        ws.Write("tools/Hello.CMD", "@echo hello\r\n");
        var path = ws.PathOf("tools") + ";" + Environment.SystemDirectory;
        var cmd = ProgramResolver.Resolve("CMD", path, ".COM;.EXE;.BAT;.CMD", windows: true, ProgramResolver.IsExecutableFile);
        Assert.True(cmd.IsSuccess, cmd.IsSuccess ? null : cmd.Error);
        Assert.True(File.Exists(cmd.Value.Path));
        var hello = ProgramResolver.Resolve("hello", path, ".COM;.EXE;.BAT;.CMD", windows: true, ProgramResolver.IsExecutableFile);
        Assert.True(hello.IsSuccess, hello.IsSuccess ? null : hello.Error);
        Assert.True(hello.Value.IsShellWrapper);
    }
}
