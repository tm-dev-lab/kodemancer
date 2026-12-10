using Kodemancer.Core.Permissions.Shell;
using Kodemancer.Core.Tests.Tools.Files;

namespace Kodemancer.Core.Tests.Permissions.Shell;

public sealed class ShellPathsTests : IDisposable
{
    private readonly TempWorkspace _ws = new();

    public ShellPathsTests()
    {
        _ws.Write("src/a.txt", "a");
        Directory.CreateDirectory(_ws.PathOf(".git"));
        Directory.CreateDirectory(_ws.PathOf(".github/workflows"));
    }

    public void Dispose() => _ws.Dispose();

    private string Root => _ws.Context.Sandbox.Root;

    [Theory]
    [InlineData("src/a.txt", ".", Placement.Inside)]
    [InlineData("a.txt", "src", Placement.Inside)]
    [InlineData("../outside/secret.txt", ".", Placement.Unplaced)]
    [InlineData("../../x", "src", Placement.Unplaced)]
    [InlineData("src/*.txt", ".", Placement.Inside)]
    [InlineData("../*", ".", Placement.Unplaced)]
    [InlineData(".git/config", ".", Placement.Inside)] // reads of .git are like read_file
    [InlineData("~/x", ".", Placement.Unplaced)]
    [InlineData("env:PATH", ".", Placement.Unplaced)]
    [InlineData("HKLM:\\Software", ".", Placement.Unplaced)]
    [InlineData("Registry::HKEY_CURRENT_USER", ".", Placement.Unplaced)]
    [InlineData("\\\\server\\share", ".", Placement.Unplaced)]
    [InlineData("\\\\?\\C:\\x", ".", Placement.Unplaced)]
    [InlineData("C:x", ".", Placement.Unplaced)]
    [InlineData("%USERPROFILE%\\x", ".", Placement.Unplaced)]
    [InlineData("s*/../../secret.txt", ".", Placement.Unplaced)] // review F-01: `..` after a wildcard
    [InlineData("src/*/../../../x", ".", Placement.Unplaced)]
    [InlineData("*/../../*", ".", Placement.Unplaced)]
    [InlineData("src\\*\\..\\..\\x", ".", Placement.Unplaced)]
    [InlineData("../src/*.txt", "src", Placement.Inside)] // `..` before the wildcard is collapsed and placed
    public void Read_PlacesThePathLikeReadFile_LTP040(string value, string cwd, Placement expected)
    {
        Assert.Equal(expected, ShellPaths.Read(value, literal: false, Root, cwd).Placement);
    }

    [Fact]
    public void Read_LinkLeavingTheRoot_IsUnplaced_LTP040()
    {
        File.CreateSymbolicLink(_ws.PathOf("out"), _ws.Outside);
        Assert.Equal(Placement.Unplaced, ShellPaths.Read("out/secret.txt", literal: true, Root, ".").Placement);
    }

    [Theory]
    [InlineData("out.txt", Placement.Inside)]
    [InlineData("src/new/b.txt", Placement.Inside)]
    [InlineData(".git", Placement.Git)]
    [InlineData(".GIT/hooks/pre-commit", Placement.Git)]
    [InlineData("src/../.git/config", Placement.Git)]
    [InlineData("GIT~1/config", Placement.Git)] // 8.3 alias (LTP-041 Windows note)
    [InlineData(".github/workflows/a.yml", Placement.Protected)]
    [InlineData(".github", Placement.Protected)]
    [InlineData(".vscode/tasks.json", Placement.Protected)]
    [InlineData(".", Placement.Unplaced)]
    [InlineData("src/..", Placement.Unplaced)]
    [InlineData("src/*.txt", Placement.Unplaced)]
    [InlineData("../x", Placement.Unplaced)]
    [InlineData("src/*/../.git/hooks", Placement.Git)] // review F-01: every segment of a wildcard write
    [InlineData("src/*/.git", Placement.Git)]
    [InlineData("*/.GIT/x", Placement.Git)]
    [InlineData("src/*/../x", Placement.Unplaced)]
    [InlineData("src/*/.github/workflows/x.yml", Placement.Protected)]
    public void Write_UsesTheWriteSandbox_LTP041_M1_20(string value, Placement expected)
    {
        Assert.Equal(expected, ShellPaths.Write(value, literal: false, Root, ".").Placement);
    }

    [Fact]
    public void Write_LiteralBrackets_AreAPlainName()
    {
        Assert.Equal(Placement.Inside, ShellPaths.Write("src/[a].txt", literal: true, Root, ".").Placement);
        Assert.Equal(Placement.Unplaced, ShellPaths.Write("src/[a].txt", literal: false, Root, ".").Placement);
    }

    [Theory]
    [InlineData("src/*.cs", "src")]
    [InlineData("*", ".")]
    [InlineData("a/b?/c", "a")]
    [InlineData("/x*", "/")]
    [InlineData("plain", "plain")]
    public void StaticPrefix_IsTheDirectoryBeforeTheFirstWildcard(string value, string prefix)
    {
        Assert.Equal(prefix, ShellPaths.StaticPrefix(value));
    }
}
