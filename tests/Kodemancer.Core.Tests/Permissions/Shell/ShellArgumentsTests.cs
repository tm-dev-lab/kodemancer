using Kodemancer.Core.Permissions.Shell;

namespace Kodemancer.Core.Tests.Permissions.Shell;

public sealed class ShellArgumentsTests
{
    [Theory]
    [InlineData("src/a.txt", true)]
    [InlineData("src\\a.txt", true)]
    [InlineData(".git", true)]
    [InlineData("~", true)]
    [InlineData("env:PATH", true)]
    [InlineData("a.zip", true)]
    [InlineData("SHA256", false)]
    [InlineData("1.2", false)]
    [InlineData("x", false)]
    [InlineData("https://example.test/a", false)]
    public void LooksLikePath_SeparatorsDotsDrivesAndExtensions_M1_18b(string value, bool expected) =>
        Assert.Equal(expected, ShellArguments.LooksLikePath(value));

    [Theory]
    [InlineData("Start-Process|git|push --force", "Start-Process git push --force")]
    [InlineData("Start-Process|-ArgumentList|push --force|-FilePath|git", "Start-Process git push --force")]
    [InlineData("Start-Process|-FilePath|git|-WindowStyle|Hidden|-Args|push --force", "Start-Process git push --force")]
    [InlineData("Start-Process|-FilePath:pwsh|-Wait|-ArgumentList:-enc AAAA", "Start-Process pwsh -enc AAAA")]
    [InlineData("saps.exe|x", null)]
    [InlineData("Get-Item|x", null)]
    [InlineData("Start-Process|-Bogus|git", null)]
    [InlineData("Start-Process|-P|git", null)] // ambiguous: PassThru or Path
    [InlineData("Start-Process|a|b|c", null)]
    public void BoundStartedCommand_BindsFilePathAndArgumentListInAnyOrder_F03(string tokens, string? expected)
    {
        var bound = ShellArguments.BoundStartedCommand(tokens.Split('|'));
        Assert.Equal(expected, bound is null ? null : string.Join(' ', bound));
    }

    [Fact]
    public void StartedCommand_DropsParameterNamesAndSplitsValues_F03()
    {
        var started = ShellArguments.StartedCommand(["Start-Process", "-FilePath", "git", "-ArgumentList", "push --force"]);
        Assert.Equal(["Start-Process", "git", "push", "--force"], started);
        Assert.Null(ShellArguments.StartedCommand(["git", "push"]));
    }

    [Fact]
    public void ChildTargets_JoinsTheNameOntoEachPathOrTheWorkingDirectory_F02()
    {
        var name = new BoundValue(new CmdletParameter("Name", Path: PathUse.Child), "../x");
        var path = new BoundValue(new CmdletParameter("Path", Path: PathUse.Write), "src/");
        Assert.Equal(["src/../x"], ShellArguments.ChildTargets([path, name]).Select(v => v.Value));
        Assert.Equal(["./../x"], ShellArguments.ChildTargets([name]).Select(v => v.Value));
        var rooted = new BoundValue(new CmdletParameter("Name", Path: PathUse.Child), "C:\\x");
        Assert.Contains("C:\\x", ShellArguments.ChildTargets([rooted]).Select(v => v.Value));
        Assert.All(ShellArguments.ChildTargets([path, name]), v => Assert.Equal(PathUse.Write, v.Parameter.Path));
    }
}
