using System.Management.Automation.Runspaces;
using Kodemancer.Core.Permissions.Shell;

namespace Kodemancer.PowerShell.Tests;

public sealed class BuiltInCommandsTests
{
    private static readonly HashSet<string> ModuleAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        "gcb", "gin", "gtz", "scb", "stz", "fhx", "gcim", "scim", "ncim", "rcim", "icim", "gcai", "rcie", "ncms", "rcms", "gcms", "ncso", "gcls",
    };

    [Fact]
    public void Aliases_MatchTheSdkDefaultSession()
    {
        // InitialSessionState only builds the entry list; no runspace is opened.
        var sdk = InitialSessionState.CreateDefault2().Commands.OfType<SessionStateAliasEntry>()
            .ToDictionary(a => a.Name, a => a.Definition, StringComparer.OrdinalIgnoreCase);
        foreach (var (name, target) in sdk)
        {
            Assert.True(BuiltInCommands.Aliases.TryGetValue(name, out var ours), $"alias {name} missing");
            Assert.Equal(target, ours, ignoreCase: true);
        }
        if (OperatingSystem.IsWindows())
        {
            // On Windows the table is exactly the session's aliases plus the built-in modules' exports.
            var extra = BuiltInCommands.Aliases.Keys.Where(k => !sdk.ContainsKey(k) && !ModuleAliases.Contains(k)).ToList();
            Assert.Empty(extra);
        }
    }

    [Fact]
    public void Functions_MatchTheSdkDefaultSession()
    {
        var sdk = InitialSessionState.CreateDefault2().Commands.OfType<SessionStateFunctionEntry>().Select(f => f.Name).ToList();
        var unixOnly = new[] { "exec" };
        var missing = sdk.Where(f => !BuiltInCommands.Functions.Contains(f) && !unixOnly.Contains(f, StringComparer.OrdinalIgnoreCase)).ToList();
        Assert.Empty(missing);
    }

    [Fact]
    public void Functions_IncludeEveryDriveLetter_AsALocationChange()
    {
        // Windows sessions define A: .. Z: (Set-Location to the drive); all 26 are listed whatever the runner has.
        for (var c = 'A'; c <= 'Z'; c++)
        {
            Assert.Contains($"{c}:", BuiltInCommands.Functions);
            var lower = $"{char.ToLowerInvariant(c)}:";
            Assert.Equal((ShellPartKind.Cmdlet, $"{c}:"), BuiltInCommands.Resolve(lower));
            Assert.Equal(CmdletClass.Location, CmdletTable.ClassOf(lower));
        }
    }

    [Theory]
    [InlineData("rm", ShellPartKind.Cmdlet, "Remove-Item")]
    [InlineData("RM", ShellPartKind.Cmdlet, "Remove-Item")]
    [InlineData("ls", ShellPartKind.Cmdlet, "Get-ChildItem")]
    [InlineData("cat", ShellPartKind.Cmdlet, "Get-Content")]
    [InlineData("echo", ShellPartKind.Cmdlet, "Write-Output")]
    [InlineData("start", ShellPartKind.Cmdlet, "Start-Process")]
    [InlineData("md", ShellPartKind.Cmdlet, "mkdir")]
    [InlineData("mkdir", ShellPartKind.Cmdlet, "mkdir")]
    [InlineData("cd..", ShellPartKind.Cmdlet, "cd..")]
    [InlineData("remove-item", ShellPartKind.Cmdlet, "Remove-Item")]
    [InlineData("convertto-json", ShellPartKind.Cmdlet, "ConvertTo-Json")]
    [InlineData("Get-FileHash", ShellPartKind.Cmdlet, "Get-FileHash")]
    [InlineData("sort-object", ShellPartKind.Cmdlet, "Sort-Object")] // `Sort` is not an approved verb
    [InlineData("Tee-Object", ShellPartKind.Cmdlet, "Tee-Object")]
    [InlineData("Where-Object", ShellPartKind.Cmdlet, "Where-Object")]
    [InlineData("Microsoft.PowerShell.Management\\Remove-Item", ShellPartKind.Cmdlet, "Remove-Item")]
    [InlineData("git", ShellPartKind.Native, "git")]
    [InlineData("head", ShellPartKind.Native, "head")]
    [InlineData("C:\\tools\\x.exe", ShellPartKind.Native, "C:\\tools\\x.exe")]
    [InlineData("x.ps1", ShellPartKind.Native, "x.ps1")]
    [InlineData("foo-bar", ShellPartKind.Native, "foo-bar")]
    [InlineData("Get-Thing.exe", ShellPartKind.Native, "Get-Thing.exe")]
    public void Resolve_LockedSessionOrder_AliasFunctionCmdletNative(string name, ShellPartKind kind, string canonical)
    {
        Assert.Equal((kind, canonical), BuiltInCommands.Resolve(name));
    }

    [Fact]
    public void SdkCmdlets_IncludeTheCoreCommands()
    {
        Assert.Contains("Sort-Object", BuiltInCommands.SdkCmdlets);
        Assert.Contains("Get-ChildItem", BuiltInCommands.SdkCmdlets);
        Assert.Contains("ForEach-Object", BuiltInCommands.SdkCmdlets);
    }

    [Fact]
    public void Verbs_ComeFromTheSdk()
    {
        Assert.Contains("Get", BuiltInCommands.Verbs);
        Assert.Contains("ConvertTo", BuiltInCommands.Verbs);
        Assert.DoesNotContain("Foo", BuiltInCommands.Verbs);
    }
}
