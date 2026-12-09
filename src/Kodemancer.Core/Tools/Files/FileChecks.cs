namespace Kodemancer.Core.Tools.Files;

/// <summary>Shared target checks for file tools (LTP-043).</summary>
internal static class FileChecks
{
    /// <summary>Null when <paramref name="p"/> is an existing regular file; otherwise the refusal.</summary>
    public static string? RequireRegular(ResolvedPath p) => FileKind.Of(p.Real) switch
    {
        EntryKind.Regular => null,
        EntryKind.Missing => $"file not found: `{p.Relative}`",
        EntryKind.Directory => $"`{p.Relative}` is a directory; use list_dir",
        _ => $"`{p.Relative}` is not a regular file",
    };

    /// <summary>Null when the write target is missing or a regular file; otherwise the refusal (LTP-043).</summary>
    public static string? RequireWritable(ResolvedPath p) => FileKind.Of(p.Real) switch
    {
        EntryKind.Regular or EntryKind.Missing => null,
        EntryKind.Directory => $"`{p.Relative}` is a directory; give a file path",
        _ => $"`{p.Relative}` exists but is not a regular file",
    };
}
