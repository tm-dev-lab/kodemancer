using Kodemancer.Core.Permissions.Shell;

namespace Kodemancer.Core.Tests.Permissions.Shell;

public sealed class CmdletBinderTests
{
    private static ShellArgument V(string value) => new(value, value);

    private static ShellArgument P(string name, string? attached = null) =>
        new("-" + name + (attached is null ? string.Empty : ":" + attached), "-" + name) { Parameter = name, Attached = attached };

    private static CmdletBinding Bind(string cmdlet, params ShellArgument[] args) => CmdletBinder.Bind(CmdletTable.Find(cmdlet)!, args);

    [Fact]
    public void Bind_PositionalAndNamed_FollowTheTable()
    {
        var b = Bind("Select-String", V("foo"), V("src/a.cs"), P("SimpleMatch"));
        Assert.Null(b.Error);
        Assert.Equal("foo", b.ValueOf("Pattern"));
        Assert.Equal("src/a.cs", Assert.Single(b.Paths).Value);
        Assert.Contains("SimpleMatch", b.Switches);
    }

    [Fact]
    public void Bind_PrefixesAliasesAndAttachedValues_LikePowerShell()
    {
        var b = Bind("Get-Content", P("Pa", "a.txt"), P("LP"), V("b.txt"), P("Tai"), V("5"));
        Assert.Null(b.Error);
        Assert.Equal(["a.txt", "b.txt"], b.Paths.Select(p => p.Value));
        Assert.True(b.Paths.Last().Parameter.Literal);
        Assert.Equal("5", b.ValueOf("Tail"));
        Assert.Null(Bind("Get-ChildItem", P("s"), P("ErrorAction"), V("Stop")).Error);
    }

    [Theory]
    [InlineData("la", "unknown name")]
    [InlineData("F", "ambiguous")] // -Filter, -Force, -File, -FollowSymlink-less table still has several
    [InlineData("OutVariable", "unknown name")] // variables are never bound
    public void Bind_UnknownOrAmbiguousParameter_IsAnError(string name, string why)
    {
        var b = Bind("Get-ChildItem", P(name));
        Assert.Contains(why, b.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Bind_MissingValueExtraPositionalAndSwitchValue_AreErrors()
    {
        Assert.NotNull(Bind("Get-Content", P("Tail")).Error);
        Assert.NotNull(Bind("Get-Content", V("a"), V("b")).Error);
        Assert.NotNull(Bind("Remove-Item", P("Recurse", "x")).Error);
    }

    [Fact]
    public void Bind_DoubleDash_EndsParameters()
    {
        var b = Bind("Remove-Item", P("-"), V("-Recurse"));
        Assert.Null(b.Error);
        Assert.Equal("-Recurse", Assert.Single(b.Paths).Value);
    }

    [Fact]
    public void Bind_RemainingArguments_TakeEveryExtraValue()
    {
        var b = Bind("Write-Output", V("a"), V("b"), V("c"));
        Assert.Null(b.Error);
        Assert.Equal(3, b.Values.Count);
    }

    [Theory]
    [InlineData("Get-Content", CmdletClass.ReadOnly)]
    [InlineData("get-childitem", CmdletClass.ReadOnly)]
    [InlineData("Remove-Item", CmdletClass.Writer)]
    [InlineData("mkdir", CmdletClass.Writer)]
    [InlineData("Invoke-Expression", CmdletClass.NeverAuto)]
    [InlineData("Get-CimInstance", CmdletClass.NeverAuto)]
    [InlineData("Invoke-WmiMethod", CmdletClass.NeverAuto)]
    [InlineData("Set-Location", CmdletClass.Location)]
    [InlineData("Get-FileHash", CmdletClass.Other)]
    [InlineData("A:", CmdletClass.Location)]
    [InlineData("z:", CmdletClass.Location)]
    [InlineData("Export-Csv", CmdletClass.Writer)]
    [InlineData("Expand-Archive", CmdletClass.Writer)]
    [InlineData("Compress-Archive", CmdletClass.Writer)]
    [InlineData("Export-Clixml", CmdletClass.Writer)]
    [InlineData("Start-Transcript", CmdletClass.Writer)]
    [InlineData("Export-Alias", CmdletClass.Writer)]
    [InlineData("Export-FormatData", CmdletClass.Writer)]
    [InlineData("Export-ModuleMember", CmdletClass.Other)]
    public void ClassOf_FixedTables_M1_18b(string name, CmdletClass expected)
    {
        Assert.Equal(expected, CmdletTable.ClassOf(name));
    }
}
