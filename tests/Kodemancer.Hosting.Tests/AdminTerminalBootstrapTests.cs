using System.Text;

namespace Kodemancer.Hosting.Tests;

/// <summary>M3-11: the administrator terminal's line (owner option c, M3-01b): guidance only, ASCII, never a command.</summary>
public sealed class AdminTerminalBootstrapTests
{
    private static string Decoded(string arguments) =>
        Encoding.Unicode.GetString(Convert.FromBase64String(arguments[AdminTerminalBootstrap.Switches.Length..]));

    [Fact]
    public void Arguments_StartWithTheFixedSwitches_ThenOnlyTheEncodedBootstrap()
    {
        var args = AdminTerminalBootstrap.Arguments();
        Assert.StartsWith("-NoLogo -NoProfile -NoExit -EncodedCommand ", args, StringComparison.Ordinal);
        Assert.DoesNotContain(' ', args[AdminTerminalBootstrap.Switches.Length..]);
        Assert.Equal(AdminTerminalBootstrap.Script(), Decoded(args));
    }

    [Fact]
    public void Script_OnlyPrintsTheGuidance()
    {
        Assert.Equal("& { Write-Host '" + AdminTerminalBootstrap.Guidance + "' }", AdminTerminalBootstrap.Script());
    }

    [Fact]
    public void Script_AndArguments_AreAscii()
    {
        Assert.All(AdminTerminalBootstrap.Script(), c => Assert.InRange(c, ' ', '~'));
        Assert.All(AdminTerminalBootstrap.Arguments(), c => Assert.InRange(c, ' ', '~'));
    }

    /// <summary>The guidance is plain words: no quote that would end the PowerShell string, and nothing that runs.</summary>
    [Theory]
    [InlineData("'")]
    [InlineData("$")]
    [InlineData("`")]
    [InlineData(";")]
    [InlineData("\n")]
    public void Guidance_HoldsNothingPowerShellWouldRead(string token)
    {
        Assert.DoesNotContain(token, AdminTerminalBootstrap.Guidance, StringComparison.Ordinal);
    }

    [Fact]
    public void Guidance_SaysNothingRan_AndHowToPaste()
    {
        Assert.Contains("Nothing has run", AdminTerminalBootstrap.Guidance, StringComparison.Ordinal);
        Assert.Contains("Ctrl+V", AdminTerminalBootstrap.Guidance, StringComparison.Ordinal);
        Assert.Contains("not a right-click", AdminTerminalBootstrap.Guidance, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(@"C:\Windows")]
    [InlineData(@"C:\Windows\")]
    [InlineData(@"D:\WINNT")]
    public void PowerShellPath_IsWindowsPowerShell51UnderTheSystemRoot(string root)
    {
        var path = AdminTerminalBootstrap.PowerShellPath(root);
        Assert.Equal(root.TrimEnd('\\') + @"\System32\WindowsPowerShell\v1.0\powershell.exe", path);
        Assert.DoesNotContain("pwsh", path, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Encode_IsUtf16LeBase64()
    {
        Assert.Equal(Convert.ToBase64String([0x61, 0, 0xE7, 0]), AdminTerminalBootstrap.Encode("aç"));
    }
}
