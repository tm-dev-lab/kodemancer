namespace Kodemancer.Core.Tools.Commands;

/// <summary>A script PowerShell runs for a bare name.</summary>
/// <param name="Script">The script's path.</param>
/// <param name="BeforeProgram">
/// True when it sits in an earlier PATH directory than the program PATH x PATHEXT resolved, or nothing resolved: the
/// text then names a different file than the one that runs. False when it sits next to the program (npm ships
/// <c>npm.ps1</c> next to <c>npm.cmd</c>): whoever can write there can plant the program too (review F-03).
/// </param>
public sealed record ScriptShadowHit(string Script, bool BeforeProgram);

/// <summary>
/// M1-18c review F-01 (LTP-070): PowerShell's command lookup also matches <c>&lt;name&gt;.ps1</c> in every PATH
/// directory, not only PATH x PATHEXT. A script earlier on PATH than the program the gate resolved (or in the same
/// directory: npm ships <c>npm.ps1</c> next to <c>npm.cmd</c>, and the script wins) is what the session runs. The
/// conservative rule: walk PATH in order; a <c>&lt;name&gt;.ps1</c> found in a directory at or before the directory of
/// the resolved program, or anywhere when nothing resolves, makes the part a script part (never auto-allowed).
/// Only bare names are looked up this way; a path names its file.
/// </summary>
public static class ScriptShadow
{
    /// <summary>The script PowerShell may run for <paramref name="name"/>, or null.</summary>
    /// <param name="name">The command name as written.</param>
    /// <param name="pathVariable">The child's PATH.</param>
    /// <param name="resolvedProgram">The program PATH x PATHEXT found, or null when none.</param>
    /// <param name="windows">Windows separators and case-insensitive directory comparison.</param>
    /// <param name="exists">File test (a script needs no execute bit).</param>
    public static ScriptShadowHit? Find(string name, string? pathVariable, string? resolvedProgram, bool windows, Func<string, bool> exists)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(exists);
        if (name.Length == 0 || name.IndexOfAny(['/', '\\']) >= 0 || name.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase)
            || ProgramResolver.IsAbsolute(name, windows))
        {
            return null;
        }
        var stopAt = resolvedProgram is null ? null : DirectoryOf(resolvedProgram, windows);
        foreach (var rawDir in (pathVariable ?? string.Empty).Split(windows ? ';' : ':'))
        {
            // Review F-02: the directories ProgramResolver searches, and the only ones left in the child's PATH.
            if (ProgramResolver.SearchableDirectory(rawDir, windows) is not { } dir)
            {
                continue;
            }
            var atProgram = stopAt is not null && SameDirectory(dir, stopAt, windows);
            var script = Join(dir, name + ".ps1", windows);
            if (exists(script))
            {
                return new ScriptShadowHit(script, BeforeProgram: !atProgram);
            }
            if (atProgram)
            {
                return null;
            }
        }
        return null;
    }

    private static string DirectoryOf(string path, bool windows)
    {
        var cut = windows ? path.LastIndexOfAny(['\\', '/']) : path.LastIndexOf('/');
        return cut <= 0 ? path : path[..cut];
    }

    private static bool SameDirectory(string a, string b, bool windows) =>
        string.Equals(a.TrimEnd('\\', '/'), b.TrimEnd('\\', '/'), windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static string Join(string dir, string name, bool windows) =>
        dir.EndsWith('/') || dir.EndsWith('\\') ? dir + name : dir + (windows ? '\\' : '/') + name;
}
