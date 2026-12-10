using Kodemancer.Core.Tools.Commands;

namespace Kodemancer.Core.Tests.Tools.Commands;

/// <summary>
/// Review F-01 (LTP-070): which <c>&lt;name&gt;.ps1</c> PowerShell would run instead of the PATH x PATHEXT program.
/// Real directories under TMPDIR (set per run by scripts/test.sh) and the real file test, with the host OS's rules: its
/// PATH separator and its native file name (<c>tool.exe</c> on Windows, <c>tool</c> elsewhere), so the same tests prove
/// the rule on Linux and on windows-latest. The Windows-only forms (case, UNC, rooted entries) use fake files below.
/// </summary>
public sealed class ScriptShadowTests : IDisposable
{
    private static readonly bool Windows = OperatingSystem.IsWindows();

    private static readonly char Sep = Windows ? ';' : ':';

    /// <summary>The native program's file name on this OS.</summary>
    private static readonly string Native = Windows ? "tool.exe" : "tool";

    private readonly string _parent = Path.Combine(Path.GetTempPath(), "km-shadow-" + Guid.NewGuid().ToString("N"));

    public ScriptShadowTests()
    {
        foreach (var d in new[] { "a", "b", "c" })
        {
            Directory.CreateDirectory(Path.Combine(_parent, d));
        }
    }

    private string Dir(string d) => Path.Combine(_parent, d);

    private string Touch(string d, string name)
    {
        var p = Path.Combine(Dir(d), name);
        File.WriteAllText(p, "x");
        return p;
    }

    private string PathVar(params string[] dirs) => string.Join(Sep, dirs.Select(Dir));

    private static ScriptShadowHit? Find(string name, string pathVar, string? resolved) =>
        ScriptShadow.Find(name, pathVar, resolved, Windows, File.Exists);

    [Fact]
    public void Find_ScriptInAnEarlierDirectory_ShadowsTheProgram_LTP070()
    {
        var script = Touch("a", "tool.ps1");
        var program = Touch("b", Native);
        Assert.Equal(new ScriptShadowHit(script, BeforeProgram: true), Find("tool", PathVar("a", "b"), program));
    }

    [Fact]
    public void Find_ScriptInTheSameDirectory_ShadowsTheProgram_LTP070()
    {
        var program = Touch("b", Native);
        var script = Touch("b", "tool.ps1");
        // Review F-03: next to the program, not before it.
        Assert.Equal(new ScriptShadowHit(script, BeforeProgram: false), Find("tool", PathVar("a", "b", "c"), program));
    }

    [Fact]
    public void Find_ScriptOnlyInALaterDirectory_IsNotAShadow()
    {
        var program = Touch("a", Native);
        Touch("c", "tool.ps1");
        Assert.Null(Find("tool", PathVar("a", "b", "c"), program));
    }

    [Fact]
    public void Find_NoNativeProgram_AnyScriptOnPathCounts_LTP070()
    {
        var script = Touch("c", "tool.ps1");
        Assert.Equal(new ScriptShadowHit(script, BeforeProgram: true), Find("tool", PathVar("a", "b", "c"), resolved: null));
    }

    [Fact]
    public void Find_NoScriptAnywhere_IsNull()
    {
        var program = Touch("b", Native);
        Assert.Null(Find("tool", PathVar("a", "b", "c"), program));
        Assert.Null(Find("tool", PathVar("a", "b", "c"), resolved: null));
    }

    [Fact]
    public void Find_RelativeOrEmptyPathEntries_AreSkipped_ReviewF02()
    {
        var program = Touch("b", Native);
        Assert.Null(Find("tool", $"rel{Sep}{Sep}{Dir("b")}", program));
        // A relative entry is never searched, even when a file "exists" there: the first entry looked at is b.
        var hit = ScriptShadow.Find("tool", $".{Sep}rel{Sep}{Dir("b")}", program, Windows, _ => true);
        Assert.Equal(new ScriptShadowHit(Path.Combine(Dir("b"), "tool.ps1"), BeforeProgram: false), hit);
    }

    [Theory]
    [InlineData("./tool")]
    [InlineData("sub/tool")]
    [InlineData("tool.ps1")]
    [InlineData("")]
    public void Find_PathShapedOrScriptNames_AreNotLookedUp(string name)
    {
        Touch("a", "tool.ps1");
        Assert.Null(Find(name, PathVar("a"), resolved: null));
    }

    [Fact]
    public void Find_AbsoluteName_IsNotLookedUp()
    {
        Touch("a", "tool.ps1");
        Assert.Null(Find(Path.Combine(Dir("a"), "tool"), PathVar("a"), resolved: null));
    }

    [Fact]
    public void Find_WindowsRules_CompareDirectoriesWithoutCaseAndTrailingSeparator()
    {
        string[] files = [@"C:\Tools\npm.cmd", @"C:\Tools\npm.ps1", @"C:\Late\git.ps1", @"C:\Bin\git.exe"];
        bool Exists(string p) => files.Contains(p, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(new ScriptShadowHit(@"C:\tools\npm.ps1", false), ScriptShadow.Find("npm", @"C:\tools\;C:\Bin", @"C:\Tools\npm.cmd", windows: true, Exists));
        Assert.Null(ScriptShadow.Find("git", @"C:\BIN;C:\Late", @"C:\Bin\git.exe", windows: true, Exists));
        Assert.Equal(new ScriptShadowHit(@"C:\Late\git.ps1", true), ScriptShadow.Find("git", @"""C:\Late"";C:\Bin", @"C:\Bin\git.exe", windows: true, Exists));
        Assert.Null(ScriptShadow.Find(@"bin\git", @"C:\Late", null, windows: true, Exists));
    }

    [Fact]
    public void Find_WindowsRules_SearchUncButNotRelativeOrRootedEntries_ReviewF02()
    {
        string[] files = [@"\\srv\tools\git.ps1", @".\git.ps1", @"node_modules\.bin\git.ps1", @"\bin\git.ps1", @"C:\Bin\git.exe"];
        bool Exists(string p) => files.Contains(p, StringComparer.OrdinalIgnoreCase);
        Assert.Null(ScriptShadow.Find("git", @".;node_modules\.bin;\bin;C:\Bin", @"C:\Bin\git.exe", windows: true, Exists));
        Assert.Equal(
            new ScriptShadowHit(@"\\srv\tools\git.ps1", true),
            ScriptShadow.Find("git", @".;\\srv\tools;C:\Bin", @"C:\Bin\git.exe", windows: true, Exists));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_parent, recursive: true);
        }
        catch (IOException)
        {
            // scripts/test.sh removes the whole run folder anyway.
        }
    }
}
