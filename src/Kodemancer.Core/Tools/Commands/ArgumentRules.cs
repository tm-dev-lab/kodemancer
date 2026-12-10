using System.Text.RegularExpressions;
using Kodemancer.Core.Tools.Files;

namespace Kodemancer.Core.Tools.Commands;

/// <summary>
/// LTP-054 argument rules. Arguments are not inspected as scripts, but every positional argument,
/// every <c>--opt=value</c> value and every token after <c>--</c> must resolve inside the workspace
/// (LTP-040, links followed); <c>~</c> is refused; a <c>--flag</c> or short option may not carry a
/// path. On Windows, <c>/flag</c> and <c>/flag:value</c> are option syntax (the value is checked as
/// a path), and <c>%VAR%</c> and <c>$env:</c> references cannot be placed. Malformed options are
/// structural refusals; a path that leaves the workspace (or cannot be placed) is not refused but
/// asks the human once with the reason (market audit Q7, <see cref="Inspect"/>). Neither is a denial.
/// </summary>
public static partial class ArgumentRules
{
    /// <summary>Null when every argument is acceptable; otherwise the first problem, refusal or out-of-root.</summary>
    /// <param name="arguments">Tokens after the program.</param>
    /// <param name="root">Canonical workspace root.</param>
    /// <param name="workingDirectory">Absolute directory the command runs in, under the root.</param>
    /// <param name="windows">Apply the Windows option and variable rules.</param>
    public static string? Check(IReadOnlyList<string> arguments, string root, string workingDirectory, bool windows)
    {
        var r = Inspect(arguments, root, workingDirectory, windows);
        return r.Error ?? r.OutsideRoot;
    }

    /// <summary>
    /// Every argument is checked (a later malformed token still refuses after an out-of-root one).
    /// <see cref="ArgumentCheck.Error"/> is a structural refusal; <see cref="ArgumentCheck.OutsideRoot"/>
    /// names the first path that leaves the workspace, for a human-only ask (market audit Q7).
    /// </summary>
    public static ArgumentCheck Inspect(IReadOnlyList<string> arguments, string root, string workingDirectory, bool windows)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var afterDoubleDash = false;
        string? outside = null;
        foreach (var t in arguments)
        {
            var problem = afterDoubleDash ? CheckPath(t, t, root, workingDirectory, windows) : CheckToken(t, root, workingDirectory, windows);
            if (problem is { Outside: false } error)
            {
                return new(error.Message, outside);
            }
            outside ??= problem?.Message;
            afterDoubleDash |= !afterDoubleDash && t == "--";
        }
        return new(null, outside);
    }

    /// <summary>True when <paramref name="text"/> holds a <c>%NAME%</c> or <c>$env:</c> reference (LTP-054 Windows note).</summary>
    public static bool HasWindowsVariable(string text) =>
        WindowsVariable().IsMatch(text) || text.Contains("$env:", StringComparison.OrdinalIgnoreCase);

    private static Problem? CheckToken(string t, string root, string cwd, bool windows)
    {
        if (t == "--" || t == "-")
        {
            return null;
        }
        if (t.StartsWith("--", StringComparison.Ordinal))
        {
            var eq = t.IndexOf('=', StringComparison.Ordinal);
            var name = eq < 0 ? t : t[..eq];
            if (HasPathChars(name))
            {
                return Problem.Refused(eq < 0
                    ? $"option `{t}` carries a path; use --option=value with a path inside the workspace"
                    : $"option name `{name}` must not contain `/`, `\\` or `..`");
            }
            return eq < 0 ? null : CheckPath(t[(eq + 1)..], t, root, cwd, windows);
        }
        if (t.StartsWith('-'))
        {
            return HasPathChars(t) ? Problem.Refused($"short option `{t}` must not carry a path; pass the path as a separate argument") : null;
        }
        if (windows && WindowsOption().Match(t) is { Success: true } m)
        {
            return m.Groups["value"].Success ? CheckPath(m.Groups["value"].Value, t, root, cwd, windows) : null;
        }
        return CheckPath(t, t, root, cwd, windows);
    }

    private static Problem? CheckPath(string value, string token, string root, string cwd, bool windows)
    {
        if (value.Length == 0)
        {
            return null;
        }
        if (value[0] == '~')
        {
            return Problem.Refused($"argument `{token}` refers to a home directory (`~`), which is outside the workspace");
        }
        if (windows && HasWindowsVariable(value))
        {
            return Problem.OutsideRoot($"argument `{token}` uses an environment variable reference, which cannot be placed inside the workspace");
        }
        var unc = value.StartsWith(@"\\", StringComparison.Ordinal) || value.StartsWith("//", StringComparison.Ordinal);
        var drive = value.Length >= 2 && char.IsAsciiLetter(value[0]) && value[1] == ':';
        if (unc || (windows && drive && !OperatingSystem.IsWindows()))
        {
            return Problem.OutsideRoot($"argument `{token}` resolves outside the workspace");
        }
        string full;
        try
        {
            full = Path.GetFullPath(Path.IsPathRooted(value) ? value : Path.Combine(cwd, value));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Problem.Refused($"argument `{token}` is not a usable path: {ex.Message}");
        }
        var real = PathSandbox.Canonicalize(full);
        if (!real.TryGetValue(out var realPath))
        {
            return Problem.Refused($"argument `{token}`: {real.Error}");
        }
        return PathRules.IsUnder(root, realPath, PathSandbox.IgnoreCase)
            ? null
            : Problem.OutsideRoot($"argument `{token}` resolves outside the workspace");
    }

    private sealed record Problem(string Message, bool Outside)
    {
        public static Problem Refused(string message) => new(message, false);

        public static Problem OutsideRoot(string message) => new(message, true);
    }

    private static bool HasPathChars(string s) =>
        s.Contains('/', StringComparison.Ordinal) || s.Contains('\\', StringComparison.Ordinal) || s.Contains("..", StringComparison.Ordinal);

    [GeneratedRegex(@"%[A-Za-z_][A-Za-z0-9_()]*%")]
    private static partial Regex WindowsVariable();

    /// <summary><c>/x</c>, <c>/flag</c>, <c>/flag:value</c>: a Windows option, not a root-relative path.</summary>
    [GeneratedRegex(@"^/[A-Za-z0-9?][A-Za-z0-9_\-]*(:(?<value>.*))?$")]
    private static partial Regex WindowsOption();
}

/// <summary>Result of <see cref="ArgumentRules.Inspect"/>.</summary>
/// <param name="Error">A structural refusal (LTP-054): malformed option or unusable path.</param>
/// <param name="OutsideRoot">The first argument that leaves the workspace: asks the human once (market audit Q7).</param>
public sealed record ArgumentCheck(string? Error, string? OutsideRoot);
