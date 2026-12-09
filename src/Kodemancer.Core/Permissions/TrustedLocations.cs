namespace Kodemancer.Core.Permissions;

/// <summary>
/// LTP-054: a program given by path (not a bare name looked up in PATH) is trusted only inside
/// system directories that agents cannot write: on Unix the root-owned binary folders and the
/// distribution .NET SDK; on Windows <c>System32</c> and the Program Files folders (.NET SDK, Git
/// for Windows). The test is lexical and works on the token shape (<c>/x</c> Unix, <c>C:\x</c>
/// Windows), so it is fail-closed on every OS: anything else, or a path with <c>..</c>, is not trusted.
/// </summary>
public static class TrustedLocations
{
    private static readonly string[] UnixDirectories =
    [
        "/bin/", "/sbin/", "/usr/bin/", "/usr/sbin/", "/usr/lib/dotnet/", "/usr/share/dotnet/",
    ];

    private static readonly Lazy<string[]> WindowsDirectories = new(() =>
    [
        Folder(Environment.GetEnvironmentVariable("SystemRoot"), @"C:\Windows") + @"system32\",
        Folder(Environment.GetEnvironmentVariable("ProgramFiles"), @"C:\Program Files"),
        Folder(Environment.GetEnvironmentVariable("ProgramW6432"), @"C:\Program Files"),
        Folder(Environment.GetEnvironmentVariable("ProgramFiles(x86)"), @"C:\Program Files (x86)"),
    ]);

    /// <summary>The program token names a path (it has a separator), as opposed to a bare name.</summary>
    public static bool IsPathQualified(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        return token.Contains('/', StringComparison.Ordinal) || token.Contains('\\', StringComparison.Ordinal)
            || token.Contains(':', StringComparison.Ordinal);
    }

    /// <summary>LTP-054: a path-qualified program inside a trusted system directory.</summary>
    public static bool IsTrustedProgram(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        if (token.Contains("..", StringComparison.Ordinal) || token.Contains('~', StringComparison.Ordinal))
        {
            return false;
        }
        if (token.StartsWith('/'))
        {
            return !token.Contains('\\', StringComparison.Ordinal) && UnixDirectories.Any(d => token.StartsWith(d, StringComparison.Ordinal));
        }
        var drive = token.Length >= 3 && char.IsAsciiLetter(token[0]) && token[1] == ':' && token[2] is '\\' or '/';
        if (!drive)
        {
            return false;
        }
        var normalized = token.Replace('/', '\\');
        return WindowsDirectories.Value.Any(d => normalized.StartsWith(d, StringComparison.OrdinalIgnoreCase));
    }

    private static string Folder(string? value, string fallback)
    {
        var folder = string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
        return folder.EndsWith('\\') ? folder : folder + "\\";
    }
}
