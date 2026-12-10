using System.Management.Automation;
using System.Reflection;
using Kodemancer.Core.Permissions.Shell;

namespace Kodemancer.PowerShell;

/// <summary>
/// Command-name resolution of the locked session (M1-18b): the built-in aliases and functions of PowerShell 7.6 on
/// Windows (no profile, no user modules), so <c>rm</c> is <c>Remove-Item</c> and <c>ls</c> is <c>Get-ChildItem</c> even
/// though they look like native programs. Resolution order follows PowerShell: alias, function, cmdlet, native.
/// A known cmdlet, or a name shaped like one (approved verb, dash, noun), is a cmdlet, never a native lookup in PATH.
/// </summary>
public static class BuiltInCommands
{
    /// <summary>
    /// <c>InitialSessionState.CreateDefault2()</c> aliases of PowerShell 7.6.11 on Windows, plus the aliases the
    /// built-in modules export (<c>AliasesToExport</c> of their manifests). The Windows-only entries (from <c>ac</c> to
    /// <c>shcm</c>) do not exist on Linux; a test pins the Linux subset to the SDK and CI on Windows pins the whole list.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> Aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["?"] = "Where-Object", ["%"] = "ForEach-Object", ["cd"] = "Set-Location", ["chdir"] = "Set-Location", ["clc"] = "Clear-Content",
        ["clhy"] = "Clear-History", ["cli"] = "Clear-Item", ["clp"] = "Clear-ItemProperty", ["cls"] = "Clear-Host", ["clv"] = "Clear-Variable",
        ["copy"] = "Copy-Item", ["cpi"] = "Copy-Item", ["cvpa"] = "Convert-Path", ["dbp"] = "Disable-PSBreakpoint", ["del"] = "Remove-Item",
        ["dir"] = "Get-ChildItem", ["ebp"] = "Enable-PSBreakpoint", ["echo"] = "Write-Output", ["epal"] = "Export-Alias", ["epcsv"] = "Export-Csv",
        ["erase"] = "Remove-Item", ["etsn"] = "Enter-PSSession", ["exsn"] = "Exit-PSSession", ["fc"] = "Format-Custom", ["fl"] = "Format-List",
        ["foreach"] = "ForEach-Object", ["ft"] = "Format-Table", ["fw"] = "Format-Wide", ["gal"] = "Get-Alias", ["gbp"] = "Get-PSBreakpoint",
        ["gc"] = "Get-Content", ["gci"] = "Get-ChildItem", ["gcm"] = "Get-Command", ["gcs"] = "Get-PSCallStack", ["gdr"] = "Get-PSDrive",
        ["gerr"] = "Get-Error", ["ghy"] = "Get-History", ["gi"] = "Get-Item", ["gjb"] = "Get-Job", ["gl"] = "Get-Location", ["gm"] = "Get-Member",
        ["gmo"] = "Get-Module", ["gp"] = "Get-ItemProperty", ["gps"] = "Get-Process", ["gpv"] = "Get-ItemPropertyValue", ["group"] = "Group-Object",
        ["gsn"] = "Get-PSSession", ["gu"] = "Get-Unique", ["gv"] = "Get-Variable", ["h"] = "Get-History", ["history"] = "Get-History",
        ["icm"] = "Invoke-Command", ["iex"] = "Invoke-Expression", ["ihy"] = "Invoke-History", ["ii"] = "Invoke-Item", ["ipal"] = "Import-Alias",
        ["ipcsv"] = "Import-Csv", ["ipmo"] = "Import-Module", ["irm"] = "Invoke-RestMethod", ["iwr"] = "Invoke-WebRequest", ["md"] = "mkdir",
        ["measure"] = "Measure-Object", ["mi"] = "Move-Item", ["move"] = "Move-Item", ["mp"] = "Move-ItemProperty", ["nal"] = "New-Alias",
        ["ndr"] = "New-PSDrive", ["ni"] = "New-Item", ["nmo"] = "New-Module", ["nsn"] = "New-PSSession", ["nv"] = "New-Variable", ["oh"] = "Out-Host",
        ["popd"] = "Pop-Location", ["pushd"] = "Push-Location", ["pwd"] = "Get-Location", ["r"] = "Invoke-History", ["rbp"] = "Remove-PSBreakpoint",
        ["rcjb"] = "Receive-Job", ["rcsn"] = "Receive-PSSession", ["rd"] = "Remove-Item", ["rdr"] = "Remove-PSDrive", ["ren"] = "Rename-Item",
        ["ri"] = "Remove-Item", ["rjb"] = "Remove-Job", ["rmo"] = "Remove-Module", ["rni"] = "Rename-Item", ["rnp"] = "Rename-ItemProperty",
        ["rp"] = "Remove-ItemProperty", ["rsn"] = "Remove-PSSession", ["rv"] = "Remove-Variable", ["rvpa"] = "Resolve-Path", ["sajb"] = "Start-Job",
        ["sal"] = "Set-Alias", ["saps"] = "Start-Process", ["sbp"] = "Set-PSBreakpoint", ["select"] = "Select-Object", ["set"] = "Set-Variable",
        ["si"] = "Set-Item", ["sl"] = "Set-Location", ["sls"] = "Select-String", ["sp"] = "Set-ItemProperty", ["spjb"] = "Stop-Job",
        ["spps"] = "Stop-Process", ["sv"] = "Set-Variable", ["type"] = "Get-Content", ["where"] = "Where-Object", ["wjb"] = "Wait-Job",

        // Windows only (InitialSessionState `#if !UNIX` block).
        ["ac"] = "Add-Content", ["clear"] = "Clear-Host", ["compare"] = "Compare-Object", ["cpp"] = "Copy-ItemProperty", ["diff"] = "Compare-Object",
        ["gsv"] = "Get-Service", ["sleep"] = "Start-Sleep", ["sort"] = "Sort-Object", ["start"] = "Start-Process", ["sasv"] = "Start-Service",
        ["spsv"] = "Stop-Service", ["tee"] = "Tee-Object", ["write"] = "Write-Output", ["cat"] = "Get-Content", ["cp"] = "Copy-Item",
        ["ls"] = "Get-ChildItem", ["man"] = "help", ["mount"] = "New-PSDrive", ["mv"] = "Move-Item", ["ps"] = "Get-Process", ["rm"] = "Remove-Item",
        ["rmdir"] = "Remove-Item", ["cnsn"] = "Connect-PSSession", ["dnsn"] = "Disconnect-PSSession", ["ogv"] = "Out-GridView",
        ["shcm"] = "Show-Command", ["kill"] = "Stop-Process",

        // Exported by the built-in modules' manifests.
        ["gcb"] = "Get-Clipboard", ["gin"] = "Get-ComputerInfo", ["gtz"] = "Get-TimeZone", ["scb"] = "Set-Clipboard", ["stz"] = "Set-TimeZone",
        ["fhx"] = "Format-Hex", ["gcim"] = "Get-CimInstance", ["scim"] = "Set-CimInstance", ["ncim"] = "New-CimInstance",
        ["rcim"] = "Remove-CimInstance", ["icim"] = "Invoke-CimMethod", ["gcai"] = "Get-CimAssociatedInstance",
        ["rcie"] = "Register-CimIndicationEvent", ["ncms"] = "New-CimSession", ["rcms"] = "Remove-CimSession", ["gcms"] = "Get-CimSession",
        ["ncso"] = "New-CimSessionOption", ["gcls"] = "Get-CimClass",
    };

    /// <summary>Built-in functions of the session (Windows adds <c>mkdir</c>; <c>exec</c> is Unix only and left out).</summary>
    public static readonly IReadOnlySet<string> Functions = new HashSet<string>(
        ["cd..", "cd\\", "cd~", "Clear-Host", "help", "mkdir", "oss", "Pause", "prompt", "TabExpansion2", .. CmdletTable.DriveFunctions],
        StringComparer.OrdinalIgnoreCase);

    /// <summary>Modules whose qualified names (<c>Microsoft.PowerShell.Management\Remove-Item</c>) are resolved.</summary>
    public static readonly IReadOnlySet<string> Modules = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft.PowerShell.Core", "Microsoft.PowerShell.Management", "Microsoft.PowerShell.Utility", "Microsoft.PowerShell.Security",
        "Microsoft.PowerShell.Host", "Microsoft.PowerShell.Diagnostics", "CimCmdlets", "Microsoft.WSMan.Management", "PSDiagnostics",
    };

    /// <summary>The approved verbs (<c>Get-Verb</c>), read from the SDK's verb classes.</summary>
    public static readonly IReadOnlySet<string> Verbs = typeof(VerbsCommon).Assembly.GetTypes()
        .Where(t => t.IsPublic && t.IsAbstract && t.IsSealed && t.Namespace == "System.Management.Automation" && t.Name.StartsWith("Verbs", StringComparison.Ordinal))
        .SelectMany(t => t.GetFields(BindingFlags.Public | BindingFlags.Static))
        .Where(f => f.IsLiteral && f.FieldType == typeof(string))
        .Select(f => (string)f.GetRawConstantValue()!)
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Cmdlets compiled into the engine and the core command assemblies (their <c>[Cmdlet]</c> attributes), so a
    /// built-in cmdlet with an unapproved verb (<c>Sort-Object</c>, <c>Tee-Object</c>) is never taken for a program.
    /// </summary>
    public static readonly IReadOnlySet<string> SdkCmdlets = new[]
        {
            typeof(PSObject).Assembly, typeof(Microsoft.PowerShell.Commands.SortObjectCommand).Assembly,
            typeof(Microsoft.PowerShell.Commands.GetChildItemCommand).Assembly,
        }
        .SelectMany(a => a.GetTypes())
        .Select(t => t.GetCustomAttribute<CmdletAttribute>(inherit: false))
        .OfType<CmdletAttribute>()
        .Select(c => c.VerbName + "-" + c.NounName)
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, string> Spelling = CanonicalSpellings();

    /// <summary>The kind and canonical name of a command name as written.</summary>
    public static (ShellPartKind Kind, string Canonical) Resolve(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var slash = name.IndexOf('\\', StringComparison.Ordinal);
        if (slash > 0 && Modules.Contains(name[..slash]) && slash + 1 < name.Length)
        {
            // Module-qualified: never an alias, always the module's command.
            return (ShellPartKind.Cmdlet, Spell(name[(slash + 1)..]));
        }
        if (Aliases.TryGetValue(name, out var target))
        {
            return (ShellPartKind.Cmdlet, Spell(target));
        }
        if (Functions.Contains(name))
        {
            return (ShellPartKind.Cmdlet, Spell(name));
        }
        return Spelling.ContainsKey(name) || IsCmdletName(name) ? (ShellPartKind.Cmdlet, Spell(name)) : (ShellPartKind.Native, name);
    }

    /// <summary><c>Verb-Noun</c> with an approved verb and no path or extension.</summary>
    public static bool IsCmdletName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var dash = name.IndexOf('-', StringComparison.Ordinal);
        if (dash <= 0 || dash == name.Length - 1 || name.IndexOfAny(['.', '/', '\\', ':']) >= 0)
        {
            return false;
        }
        return Verbs.Contains(name[..dash]) && name[(dash + 1)..].All(c => char.IsAsciiLetterOrDigit(c) || c == '_');
    }

    private static string Spell(string name) => Spelling.GetValueOrDefault(name, name);

    private static Dictionary<string, string> CanonicalSpellings()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in Aliases.Values.Concat(Functions).Concat(CmdletTable.KnownNames).Concat(SdkCmdlets))
        {
            map.TryAdd(n, n);
        }
        return map;
    }
}
