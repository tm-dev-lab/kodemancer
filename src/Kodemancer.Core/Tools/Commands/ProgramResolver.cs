using Kodemancer.Core.Models;

namespace Kodemancer.Core.Tools.Commands;

/// <summary>A program token resolved to a file. <see cref="IsShellWrapper"/> marks Windows <c>.bat</c>/<c>.cmd</c> (LTP-053).</summary>
public sealed record ResolvedProgram(string Path, bool IsShellWrapper);

/// <summary>
/// LTP-054 program token rules and LTP-053 lookup: a bare name is searched in <c>PATH</c> (times
/// <c>PATHEXT</c> on Windows, case-insensitively); an absolute path is taken as is; a relative path
/// with a separator and any <c>..</c> are refused. The current directory is never searched, and
/// empty <c>PATH</c> entries are skipped, so a file planted in the workspace cannot shadow a tool.
/// Pure over <paramref name="isExecutable"/>, so the Windows rules are testable on any OS.
/// </summary>
public static class ProgramResolver
{
    public const string DefaultPathExt = ".COM;.EXE;.BAT;.CMD";

    /// <summary>LTP-053 Windows note: these run through <c>cmd.exe</c>, which re-parses the arguments.</summary>
    public static bool IsBatchExtension(string path) =>
        path.EndsWith(".bat", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase);

    /// <summary>LTP-054 structural rules on token 0; null when acceptable.</summary>
    public static string? CheckToken(string token, bool windows)
    {
        ArgumentNullException.ThrowIfNull(token);
        if (token.Length == 0)
        {
            return "the program name is empty";
        }
        if (token.Contains("..", StringComparison.Ordinal))
        {
            return $"the program `{token}` must not contain `..`";
        }
        if (token[0] == '~' || (windows && ArgumentRules.HasWindowsVariable(token)))
        {
            return $"the program `{token}` uses a home or environment reference; use the bare name or an absolute path";
        }
        var hasSeparator = token.Contains('/', StringComparison.Ordinal) || (windows && token.Contains('\\', StringComparison.Ordinal));
        if (hasSeparator && !IsAbsolute(token, windows))
        {
            return $"the program `{token}` is a relative path; use the bare name (looked up in PATH) or an absolute path";
        }
        if (windows && token.Contains(':', StringComparison.Ordinal) && !IsAbsolute(token, windows))
        {
            return $"the program `{token}` has a drive-relative form; use an absolute path";
        }
        return null;
    }

    /// <summary>Applies <see cref="CheckToken"/>, then resolves the token to an executable file.</summary>
    public static Result<ResolvedProgram, string> Resolve(
        string token, string? pathVariable, string? pathExt, bool windows, Func<string, bool> isExecutable)
    {
        ArgumentNullException.ThrowIfNull(isExecutable);
        if (CheckToken(token, windows) is { } refused)
        {
            return refused;
        }
        if (IsAbsolute(token, windows))
        {
            foreach (var candidate in Candidates(token, pathExt, windows))
            {
                if (isExecutable(candidate))
                {
                    return new ResolvedProgram(candidate, windows && IsBatchExtension(candidate));
                }
            }
            return $"the program `{token}` was not found or is not executable";
        }
        var separator = windows ? ';' : ':';
        foreach (var rawDir in (pathVariable ?? string.Empty).Split(separator))
        {
            if (SearchableDirectory(rawDir, windows) is not { } dir)
            {
                continue;
            }
            foreach (var candidate in Candidates(Join(dir, token, windows), pathExt, windows))
            {
                if (isExecutable(candidate))
                {
                    return new ResolvedProgram(candidate, windows && IsBatchExtension(candidate));
                }
            }
        }
        return $"the program `{token}` was not found in PATH";
    }

    /// <summary>The default executable test for this OS: a regular file, with an execute bit on Unix.</summary>
    public static bool IsExecutableFile(string path)
    {
        if (!File.Exists(path))
        {
            return false;
        }
        if (OperatingSystem.IsWindows())
        {
            return true;
        }
        const UnixFileMode anyExecute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
        return (File.GetUnixFileMode(path) & anyExecute) != 0;
    }

    /// <summary>
    /// Review F-02: a PATH entry the lookup searches, unquoted and trimmed, or null. Only entries that do not depend on
    /// the current drive or directory: drive-absolute or UNC (<c>\\server\share</c>) on Windows, <c>/</c>-absolute
    /// elsewhere. PowerShell would search a relative entry (<c>.</c>, <c>node_modules\.bin</c>) against the session's
    /// location, where the model can write; <see cref="CommandEnvironment.Build"/> drops those from the child's PATH, so
    /// the gate and the helper search the same directories.
    /// </summary>
    public static string? SearchableDirectory(string rawEntry, bool windows)
    {
        ArgumentNullException.ThrowIfNull(rawEntry);
        var dir = rawEntry.Trim().Trim('"');
        return dir.Length > 0 && (IsAbsolute(dir, windows) || (windows && IsUnc(dir))) ? dir : null;
    }

    /// <summary><c>\\server\share...</c> (either separator): absolute, whatever the current location.</summary>
    private static bool IsUnc(string path) =>
        path.Length >= 3 && (path[0] is '\\' or '/') && (path[1] is '\\' or '/') && path[2] is not ('\\' or '/');

    internal static bool IsAbsolute(string path, bool windows)
    {
        if (!windows)
        {
            return path.StartsWith('/');
        }
        // Drive-absolute only (`C:\x`, `C:/x`); `\x` and `C:x` depend on the current drive or directory.
        return path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && (path[2] == '\\' || path[2] == '/');
    }

    private static IEnumerable<string> Candidates(string basePath, string? pathExt, bool windows)
    {
        if (!windows)
        {
            yield return basePath;
            yield break;
        }
        var exts = (string.IsNullOrWhiteSpace(pathExt) ? DefaultPathExt : pathExt)
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(e => e.StartsWith('.'))
            .ToList();
        if (exts.Any(e => basePath.EndsWith(e, StringComparison.OrdinalIgnoreCase)))
        {
            // `git.exe` names a file directly; `git` is tried with each PATHEXT extension in order.
            yield return basePath;
            yield break;
        }
        foreach (var e in exts)
        {
            yield return basePath + e;
        }
    }

    private static string Join(string dir, string name, bool windows)
    {
        var sep = windows ? '\\' : '/';
        return dir.EndsWith('/') || dir.EndsWith('\\') ? dir + name : dir + sep + name;
    }
}
