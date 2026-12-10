namespace Kodemancer.Core.Permissions.Shell;

/// <summary>How the composite gate treats a cmdlet (M1-18b).</summary>
public enum CmdletClass
{
    /// <summary>Not in any table: the normal gate under its canonical name (allow/deny globs apply).</summary>
    Other,

    /// <summary>Reads only; allow-eligible when every path argument stays in the workspace (read sandbox).</summary>
    ReadOnly,

    /// <summary>Writes files; its path arguments are checked like redirect targets and it always asks in M1-18b.</summary>
    Writer,

    /// <summary>Runs code, starts processes, loads code or reaches the network: never auto-allowed (LTP-070 extension).</summary>
    NeverAuto,

    /// <summary>Changes the current location, so later relative paths cannot be placed: asks with a hint to use <c>cwd</c>.</summary>
    Location,
}

/// <summary>How a parameter value is used.</summary>
public enum PathUse
{
    None,

    /// <summary>A path read (read sandbox).</summary>
    Read,

    /// <summary>A path written, created, moved or removed (write sandbox and protected paths).</summary>
    Write,

    /// <summary><c>Rename-Item -NewName</c>: a name next to the renamed item.</summary>
    NewName,

    /// <summary><c>New-Item -Name</c>: created under each <c>-Path</c> (or the working directory); the joined path is written.</summary>
    Child,
}

/// <summary>One parameter of a cmdlet: name, aliases, switch or value, and whether its value is a path.</summary>
public sealed record CmdletParameter(string Name, bool Switch = false, PathUse Path = PathUse.None, bool Literal = false, params string[] Aliases);

/// <summary>A cmdlet with its parameter table. <see cref="Positional"/> names parameters in position order.</summary>
public sealed record CmdletSpec(string Name, CmdletClass Class, IReadOnlyList<CmdletParameter> Parameters, IReadOnlyList<string> Positional, string? Remaining = null)
{
    /// <summary>Some parameter takes a path.</summary>
    public bool TakesPaths => Parameters.Any(p => p.Path != PathUse.None);
}

/// <summary>
/// The fixed cmdlet tables of the composite gate (M1-18b): read-only builtins, writers with their path parameters,
/// the never-auto list (LTP-070 extension) and the location changers. Names compare case-insensitively.
/// Parameter tables are deliberately small: an unknown parameter is not bound, and the part is not allow-eligible.
/// </summary>
public static class CmdletTable
{
    private static readonly CmdletParameter[] PathParams =
    [
        new("Path", Path: PathUse.Read),
        new("LiteralPath", Path: PathUse.Read, Literal: true, Aliases: ["PSPath", "LP"]),
    ];

    private static readonly CmdletParameter[] Filters = [new("Filter"), new("Include"), new("Exclude")];

    /// <summary>Common parameters accepted on every cmdlet of the tables (no variables: <c>-OutVariable</c> is not bound).</summary>
    public static readonly IReadOnlyList<CmdletParameter> Common =
    [
        new("ErrorAction", Aliases: ["ea"]), new("WarningAction", Aliases: ["wa"]), new("InformationAction", Aliases: ["infa"]),
        new("ProgressAction", Aliases: ["proga"]), new("Verbose", true, Aliases: ["vb"]), new("Debug", true, Aliases: ["db"]),
        new("WhatIf", true, Aliases: ["wi"]), new("Confirm", true, Aliases: ["cf"]),
    ];

    private static readonly IReadOnlyDictionary<string, CmdletSpec> Specs = Build(
    [
        // Read-only builtins (M1-18b).
        new("Get-ChildItem", CmdletClass.ReadOnly,
        [
            .. PathParams, .. Filters, new("Recurse", true, Aliases: ["s"]), new("Depth"), new("Force", true), new("Name", true),
            new("File", true, Aliases: ["af"]), new("Directory", true, Aliases: ["ad", "d"]), new("Hidden", true, Aliases: ["ah", "h"]),
            new("ReadOnly", true, Aliases: ["ar"]), new("System", true, Aliases: ["as"]), new("Attributes"),
        ], ["Path", "Filter"]),
        new("Get-Content", CmdletClass.ReadOnly,
        [
            .. PathParams, .. Filters, new("TotalCount", Aliases: ["First", "Head"]), new("Tail", Aliases: ["Last"]), new("ReadCount"),
            new("Raw", true), new("Encoding"), new("Delimiter"), new("Wait", true), new("Stream"), new("Force", true), new("AsByteStream", true),
        ], ["Path"]),
        new("Select-String", CmdletClass.ReadOnly,
        [
            .. PathParams, new("Pattern"), new("SimpleMatch", true), new("CaseSensitive", true), new("Context"), new("NotMatch", true),
            new("List", true), new("Quiet", true), new("AllMatches", true), new("Encoding"), new("Raw", true), new("NoEmphasis", true),
            new("Include"), new("Exclude"), new("Culture"),
        ], ["Pattern", "Path"]),
        new("Select-Object", CmdletClass.ReadOnly,
        [
            new("Property"), new("First"), new("Last"), new("Skip"), new("SkipLast"), new("Unique", true), new("ExpandProperty"),
            new("ExcludeProperty"), new("Index"), new("CaseInsensitive", true),
        ], ["Property"]),
        new("Sort-Object", CmdletClass.ReadOnly,
            [new("Property"), new("Descending", true), new("Unique", true), new("CaseSensitive", true), new("Top"), new("Bottom"), new("Stable", true)],
            ["Property"]),
        new("Measure-Object", CmdletClass.ReadOnly,
        [
            new("Property"), new("Line", true), new("Word", true), new("Character", true), new("Sum", true), new("Average", true),
            new("Maximum", true), new("Minimum", true), new("StandardDeviation", true), new("AllStats", true), new("IgnoreWhiteSpace", true),
        ], ["Property"]),
        new("Group-Object", CmdletClass.ReadOnly,
            [new("Property"), new("NoElement", true), new("CaseSensitive", true), new("AsHashTable", true), new("AsString", true)], ["Property"]),
        new("Get-Location", CmdletClass.ReadOnly, [], []),
        new("Test-Path", CmdletClass.ReadOnly,
            [.. PathParams, .. Filters, new("PathType", Aliases: ["Type"]), new("IsValid", true), new("OlderThan"), new("NewerThan")], ["Path"]),
        new("Resolve-Path", CmdletClass.ReadOnly,
            [.. PathParams, new("Relative", true), new("RelativeBasePath", Path: PathUse.Read)], ["Path"]),
        new("Write-Output", CmdletClass.ReadOnly, [new("InputObject"), new("NoEnumerate", true)], ["InputObject"], "InputObject"),
        new("Write-Host", CmdletClass.ReadOnly,
            [new("Object"), new("NoNewline", true), new("Separator"), new("ForegroundColor"), new("BackgroundColor")], ["Object"], "Object"),
        new("Out-String", CmdletClass.ReadOnly, [new("Width"), new("Stream", true), new("NoNewline", true)], []),
        new("Out-Null", CmdletClass.ReadOnly, [], []),
        new("Format-Table", CmdletClass.ReadOnly,
            [new("Property"), new("AutoSize", true), new("Wrap", true), new("HideTableHeaders", true), new("RepeatHeader", true), new("Force", true)],
            ["Property"]),
        new("Format-List", CmdletClass.ReadOnly, [new("Property"), new("Force", true)], ["Property"]),
        new("ConvertFrom-Json", CmdletClass.ReadOnly,
            [new("InputObject"), new("AsHashtable", true), new("Depth"), new("NoEnumerate", true), new("DateKind")], ["InputObject"]),
        new("ConvertTo-Json", CmdletClass.ReadOnly,
            [new("InputObject"), new("Depth"), new("Compress", true), new("AsArray", true), new("EnumsAsStrings", true), new("EscapeHandling")],
            ["InputObject"]),
        new("Get-Date", CmdletClass.ReadOnly, [new("Date"), new("Format"), new("UFormat"), new("AsUTC", true), new("DisplayHint")], ["Date"]),

        // Writers (M1-18b): path parameters are write targets.
        Content("Set-Content"), Content("Add-Content"),
        new("Clear-Content", CmdletClass.Writer, [.. WritePaths(), .. Filters, new("Force", true), new("Stream")], ["Path"]),
        new("Out-File", CmdletClass.Writer,
        [
            new("FilePath", Path: PathUse.Write, Aliases: ["Path"]), new("LiteralPath", Path: PathUse.Write, Literal: true, Aliases: ["PSPath", "LP"]),
            new("Encoding"), new("Append", true), new("Force", true), new("NoClobber", true, Aliases: ["NoOverwrite"]), new("NoNewline", true), new("Width"),
        ], ["FilePath", "Encoding"]),
        new("Tee-Object", CmdletClass.Writer,
        [
            new("FilePath", Path: PathUse.Write, Aliases: ["Path"]), new("LiteralPath", Path: PathUse.Write, Literal: true, Aliases: ["PSPath", "LP"]),
            new("Append", true), new("Encoding"),
        ], ["FilePath"]),
        new("New-Item", CmdletClass.Writer,
            [.. WritePaths(), new("Name", Path: PathUse.Child), new("ItemType", Aliases: ["Type"]), new("Value", Aliases: ["Target"]), new("Force", true)],
            ["Path"]),
        new("mkdir", CmdletClass.Writer, [.. WritePaths(), new("Name", Path: PathUse.Child), new("Value"), new("Force", true)], ["Path"]),
        new("Remove-Item", CmdletClass.Writer, [.. WritePaths(), .. Filters, new("Recurse", true), new("Force", true)], ["Path"]),
        Transfer("Copy-Item", PathUse.Read), Transfer("Move-Item", PathUse.Write),
        new("Rename-Item", CmdletClass.Writer, [.. WritePaths(), new("NewName", Path: PathUse.NewName), new("Force", true), new("PassThru", true)],
            ["Path", "NewName"]),

        // Review F-04: the SDK's other file-writing cmdlets (Microsoft.PowerShell.Archive, Utility, Host).
        Archive("Expand-Archive", []), Archive("Compress-Archive", [new("CompressionLevel"), new("Update", true)]),
        new("Export-Csv", CmdletClass.Writer,
        [
            .. WritePaths(), new("InputObject"), new("Delimiter"), new("UseCulture", true), new("Encoding"), new("Append", true), new("Force", true),
            new("NoClobber", true, Aliases: ["NoOverwrite"]), new("NoTypeInformation", true, Aliases: ["NTI"]),
            new("IncludeTypeInformation", true, Aliases: ["ITI"]), new("QuoteFields", Aliases: ["QF"]), new("UseQuotes", Aliases: ["UQ"]), new("NoHeader", true),
        ], ["Path", "Delimiter"]),
        new("Export-Clixml", CmdletClass.Writer,
            [.. WritePaths(), new("InputObject"), new("Depth"), new("Force", true), new("NoClobber", true, Aliases: ["NoOverwrite"]), new("Encoding")], ["Path"]),
        new("Start-Transcript", CmdletClass.Writer,
        [
            .. WritePaths(), new("OutputDirectory", Path: PathUse.Write), new("Append", true), new("Force", true),
            new("NoClobber", true, Aliases: ["NoOverwrite"]), new("IncludeInvocationHeader", true), new("UseMinimalHeader", true),
        ], ["Path"]),
        new("Export-Alias", CmdletClass.Writer,
        [
            .. WritePaths(), new("Name"), new("PassThru", true), new("As"), new("Append", true), new("Force", true),
            new("NoClobber", true, Aliases: ["NoOverwrite"]), new("Description"), new("Scope"),
        ], ["Path", "Name"]),
        new("Export-FormatData", CmdletClass.Writer,
        [
            new("Path", Path: PathUse.Write, Aliases: ["FilePath"]), new("LiteralPath", Path: PathUse.Write, Literal: true, Aliases: ["PSPath", "LP"]),
            new("InputObject"), new("Force", true), new("NoClobber", true, Aliases: ["NoOverwrite"]), new("IncludeScriptBlock", true),
        ], []),
    ]);

    /// <summary>Never auto-allowed (LTP-070 extension, M1-18b); <c>*-Cim*</c> and <c>*-Wmi*</c> by pattern.</summary>
    public static readonly IReadOnlySet<string> NeverAuto = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Invoke-Expression", "Invoke-Command", "Start-Process", "Start-Job", "Invoke-Item", "ForEach-Object", "Where-Object",
        "Add-Type", "New-Object", "Import-Module", "Set-Alias", "New-Alias", "Invoke-WebRequest", "Invoke-RestMethod",
        "Start-ThreadJob", "New-Module", "Invoke-History", "Enter-PSSession", "New-PSSession", "Register-ScheduledTask",
    };

    /// <summary>Windows defines a function per drive letter (<c>C:</c> is <c>Set-Location C:</c>); all 26, whatever drives exist.</summary>
    public static readonly IReadOnlyList<string> DriveFunctions = Enumerable.Range('A', 26).Select(c => $"{(char)c}:").ToList();

    /// <summary>Location changers: later relative paths could not be placed (M1-18b).</summary>
    public static readonly IReadOnlySet<string> Location = new HashSet<string>(
        ["Set-Location", "Push-Location", "Pop-Location", "cd..", "cd\\", "cd~", .. DriveFunctions], StringComparer.OrdinalIgnoreCase);

    /// <summary>Every name the tables know, in its canonical spelling.</summary>
    public static IEnumerable<string> KnownNames => Specs.Values.Select(s => s.Name).Concat(NeverAuto).Concat(Location);

    public static CmdletSpec? Find(string canonicalName) => Specs.GetValueOrDefault(canonicalName);

    /// <summary>The class of a canonical cmdlet name.</summary>
    public static CmdletClass ClassOf(string canonicalName)
    {
        ArgumentNullException.ThrowIfNull(canonicalName);
        if (Specs.TryGetValue(canonicalName, out var spec))
        {
            return spec.Class;
        }
        if (NeverAuto.Contains(canonicalName) || IsCimOrWmi(canonicalName))
        {
            return CmdletClass.NeverAuto;
        }
        return Location.Contains(canonicalName) ? CmdletClass.Location : CmdletClass.Other;
    }

    private static bool IsCimOrWmi(string name)
    {
        var dash = name.IndexOf('-', StringComparison.Ordinal);
        var noun = dash < 0 ? name : name[(dash + 1)..];
        return noun.StartsWith("Cim", StringComparison.OrdinalIgnoreCase) || noun.StartsWith("Wmi", StringComparison.OrdinalIgnoreCase);
    }

    private static CmdletParameter[] WritePaths() =>
    [
        new("Path", Path: PathUse.Write),
        new("LiteralPath", Path: PathUse.Write, Literal: true, Aliases: ["PSPath", "LP"]),
    ];

    private static CmdletSpec Content(string name) => new(name, CmdletClass.Writer,
        [.. WritePaths(), .. Filters, new("Value"), new("Encoding"), new("NoNewline", true), new("Force", true), new("PassThru", true), new("Stream")],
        ["Path", "Value"]);

    private static CmdletSpec Transfer(string name, PathUse source) => new(name, CmdletClass.Writer,
    [
        new("Path", Path: source), new("LiteralPath", Path: source, Literal: true, Aliases: ["PSPath", "LP"]),
        new("Destination", Path: PathUse.Write), .. Filters, new("Recurse", true), new("Force", true), new("Container", true), new("PassThru", true),
    ], ["Path", "Destination"]);

    private static CmdletSpec Archive(string name, CmdletParameter[] extra) => new(name, CmdletClass.Writer,
    [
        new("Path", Path: PathUse.Read), new("LiteralPath", Path: PathUse.Read, Literal: true, Aliases: ["PSPath", "LP"]),
        new("DestinationPath", Path: PathUse.Write), new("Force", true), new("PassThru", true), .. extra,
    ], ["Path", "DestinationPath"]);

    private static Dictionary<string, CmdletSpec> Build(IEnumerable<CmdletSpec> specs) =>
        specs.ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);
}
