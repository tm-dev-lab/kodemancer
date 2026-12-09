using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Kodemancer.Core.Tools.Files;

/// <summary>
/// Windows 8.3 short names (LTP-040, LTP-041 Windows notes): <c>GIT~1</c> names <c>.git</c>, so the
/// fixed exclusions must be checked on long names, and an existing alias is refused outright.
/// </summary>
public static class ShortNames
{
    private const string VerbatimPrefix = @"\\?\";
    private const int MaxPath = 260;

    /// <summary>A relative path with every existing component replaced by its long name.</summary>
    /// <param name="LongRelative"><c>/</c>-joined long form (or <c>.</c> for the root).</param>
    /// <param name="Alias">First existing component that is a short alias of a different long name; null when none.</param>
    public readonly record struct Expansion(string LongRelative, string? Alias);

    /// <summary>
    /// Walks <paramref name="relative"/> under <paramref name="root"/> and expands each existing
    /// component through <paramref name="longPathOf"/>, which returns the long full path of an
    /// existing entry, null when it does not exist, and throws <see cref="IOException"/> when it
    /// cannot tell (fail closed). Components past the first missing one are kept as written.
    /// </summary>
    public static Expansion Expand(string root, string relative, Func<string, string?> longPathOf)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(relative);
        ArgumentNullException.ThrowIfNull(longPathOf);
        var current = root;
        var exists = true;
        string? alias = null;
        var output = new List<string>();
        foreach (var part in relative.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".")
            {
                continue;
            }
            current = Path.Combine(current, part);
            var name = part;
            if (exists)
            {
                var longPath = longPathOf(current);
                if (longPath is null)
                {
                    exists = false;
                }
                else
                {
                    var longName = Path.GetFileName(Path.TrimEndingDirectorySeparator(longPath));
                    if (longName.Length > 0 && !string.Equals(longName, part, StringComparison.OrdinalIgnoreCase))
                    {
                        alias ??= part;
                        name = longName;
                    }
                }
            }
            output.Add(name);
        }
        return new Expansion(output.Count == 0 ? "." : string.Join('/', output), alias);
    }

    /// <summary>Long full path of an existing entry via <c>GetLongPathNameW</c>; null when it does not exist.</summary>
    [SupportedOSPlatform("windows")]
    public static string? WindowsLongPath(string path)
    {
        if (!Path.Exists(path))
        {
            return null;
        }
        return Call(GetLongPathName, path)
            ?? throw new IOException($"cannot resolve the long name of `{path}` (error {Marshal.GetLastPInvokeError()})");
    }

    /// <summary>Short (8.3) full path of an existing entry; equal to the input when 8.3 names are off. Null on failure.</summary>
    [SupportedOSPlatform("windows")]
    public static string? WindowsShortPath(string path) => Path.Exists(path) ? Call(GetShortPathName, path) : null;

    [SupportedOSPlatform("windows")]
    private static string? Call(Func<string, char[], uint, uint> api, string path)
    {
        var verbatim = path.Length >= MaxPath && !path.StartsWith(VerbatimPrefix, StringComparison.Ordinal);
        var input = verbatim ? VerbatimPrefix + path : path;
        var buffer = new char[Math.Max(input.Length + 1, MaxPath)];
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var n = api(input, buffer, (uint)buffer.Length);
            if (n == 0)
            {
                return null;
            }
            if (n < buffer.Length)
            {
                var result = new string(buffer, 0, (int)n);
                return verbatim && result.StartsWith(VerbatimPrefix, StringComparison.Ordinal) ? result[VerbatimPrefix.Length..] : result;
            }
            buffer = new char[n];
        }
        return null;
    }

    [SupportedOSPlatform("windows")]
    [DllImport("kernel32.dll", EntryPoint = "GetLongPathNameW", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetLongPathName(string path, [Out] char[] buffer, uint length);

    [SupportedOSPlatform("windows")]
    [DllImport("kernel32.dll", EntryPoint = "GetShortPathNameW", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetShortPathName(string path, [Out] char[] buffer, uint length);
}
