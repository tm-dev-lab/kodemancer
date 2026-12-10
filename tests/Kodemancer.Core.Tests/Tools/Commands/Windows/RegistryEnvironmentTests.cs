using Kodemancer.Core.Tools.Commands.Windows;

namespace Kodemancer.Core.Tests.Tools.Commands.Windows;

/// <summary>M2-15 review F-02/F-04: the registry environment is expanded against itself, off Windows too.</summary>
public sealed class RegistryEnvironmentTests
{
    private static readonly Func<string, string?> Process = name => name switch
    {
        "X" => @"C:\stale",
        "ProgramFiles" => @"C:\Program Files",
        "USERNAME" => "alice",
        _ => null,
    };

    private static Dictionary<string, RegistryValue> Values(params (string Name, string Text, bool Expand)[] values) =>
        values.ToDictionary(v => v.Name, v => new RegistryValue(v.Text, v.Expand), StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void Compose_UserPathExpandsAgainstMachineValue_NotTheProcess_F02()
    {
        var env = RegistryEnvironment.Compose(Values(("X", @"C:\x", false)), Values(("Path", @"%X%\bin", true)), Process);

        Assert.Equal(@"C:\x\bin", env["PATH"]);
    }

    [Fact]
    public void Compose_NestedReference_ResolvedThroughTheMap_ProcessAsFallback_F02()
    {
        var env = RegistryEnvironment.Compose(
            Values(("JAVA_HOME", @"%ProgramFiles%\Java", true), ("Path", @"C:\m", false)),
            Values(("Path", @"%JAVA_HOME%\bin;%PATH%", true)), Process);

        Assert.Equal(@"C:\Program Files\Java", env["JAVA_HOME"]);
        Assert.Equal(@"C:\m;C:\Program Files\Java\bin;C:\m", env["Path"]);
    }

    [Fact]
    public void Compose_UnknownNameAndPlainString_StayLiteral_F02()
    {
        var env = RegistryEnvironment.Compose(Values(("A", "%NOPE%\\a", true), ("B", "%X%", false)), Values(), Process);

        Assert.Equal("%NOPE%\\a", env["A"]);
        Assert.Equal("%X%", env["B"]);
    }

    [Fact]
    public void Compose_CycleAndSelfReference_EndOnce_F02()
    {
        var env = RegistryEnvironment.Compose(
            Values(("A", "x%B%", true), ("B", "y%A%", true), ("Path", @"%PATH%;C:\m", true), ("FOO", "a", false)),
            Values(("FOO", "%FOO%;b", true)), Process);

        Assert.Equal("xy%A%", env["A"]);
        Assert.Equal("yx%B%", env["B"]);
        Assert.Equal(@"%PATH%;C:\m", env["Path"]);
        Assert.Equal("a;b", env["FOO"]); // the user's own name is the machine's value, as a new logon builds it
    }

    [Fact]
    public void Compose_PathIsMachineThenUser_UserWinsOtherwise()
    {
        var env = RegistryEnvironment.Compose(
            Values(("Path", @"C:\m;", false), ("A", "m", false)), Values(("PATH", @"C:\u", false), ("A", "u", false)), Process);

        Assert.Equal(@"C:\m;C:\u", env["PATH"]);
        Assert.Equal("u", env["a"]);
    }

    [Fact]
    public void Compose_SessionVariableReference_UsesTheProcessValue_F04()
    {
        var env = RegistryEnvironment.Compose(
            Values(("USERNAME", "SYSTEM", false)), Values(("HOME_DIR", @"C:\Users\%USERNAME%", true)), Process);

        Assert.Equal(@"C:\Users\alice", env["HOME_DIR"]);
    }

    [Theory]
    [InlineData("50%", "50%")]
    [InlineData("50%%X%", @"50%C:\stale")]
    [InlineData("%%", "%%")]
    [InlineData("a%X%b%X%", @"aC:\staleb" + @"C:\stale")]
    public void Expand_LeavesUnknownLiteral(string text, string expected)
    {
        Assert.Equal(expected, RegistryEnvironment.Expand(text, Process));
    }
}
