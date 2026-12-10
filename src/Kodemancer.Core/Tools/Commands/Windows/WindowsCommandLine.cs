using System.Text;

namespace Kodemancer.Core.Tools.Commands.Windows;

/// <summary>
/// Builds <c>CreateProcess</c> command lines (LTP-053 Windows note). Pure string code, testable on
/// any OS. Ordinary programs get each argument quoted per the <c>CommandLineToArgvW</c> rules;
/// batch files run through <c>cmd.exe /d /e:ON /v:OFF /s /c</c> and are refused when an argument
/// holds a cmd metacharacter (BatBadBut, CVE-2024-24576).
/// </summary>
public static class WindowsCommandLine
{
    /// <summary>LTP-053: characters <c>cmd.exe</c> interprets in a batch file's arguments.</summary>
    public static readonly char[] CmdMetacharacters = ['&', '|', '<', '>', '^', '%', '!', '"', '\n', '\r'];

    /// <summary>Program (quoted) and arguments as one command line for an ordinary executable.</summary>
    public static string ForExecutable(string program, IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(arguments);
        var sb = new StringBuilder();
        // A path cannot contain `"`, so plain quotes are exact for argv[0], which the CRT parses without escapes.
        sb.Append('"').Append(program).Append('"');
        foreach (var a in arguments)
        {
            sb.Append(' ');
            AppendQuoted(sb, a);
        }
        return sb.ToString();
    }

    /// <summary>Null when the batch file may run with these arguments; otherwise the refusal (LTP-053).</summary>
    public static string? CheckBatchArguments(IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        foreach (var a in arguments)
        {
            if (a.IndexOfAny(CmdMetacharacters) >= 0)
            {
                return $"argument `{a}` contains a character that cmd.exe interprets (& | < > ^ % ! \" or a newline); "
                    + "batch files (.bat/.cmd) cannot take it safely";
            }
        }
        return null;
    }

    /// <summary>
    /// M1-18c: a batch file named in a PowerShell line (LTP-053, LTP-054). PowerShell rebuilds a batch file's command
    /// line with Legacy argument passing: only arguments with spaces are quoted and an embedded <c>"</c> is never
    /// escaped, so on top of <see cref="CheckBatchArguments"/> (BatBadBut) a trailing <c>\</c> is refused: it would
    /// escape the closing quote. <paramref name="tokens"/> holds the program first.
    /// </summary>
    public static string? CheckBatchThroughPowerShell(IReadOnlyList<string> tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        if (CheckBatchArguments(tokens) is { } refused)
        {
            return refused.Replace("batch files (.bat/.cmd)", "batch files (.bat/.cmd) run through PowerShell", StringComparison.Ordinal);
        }
        var trailing = tokens.FirstOrDefault(t => t.EndsWith('\\'));
        return trailing is null
            ? null
            : $"argument `{trailing}` ends with a backslash, which a batch file run through PowerShell cannot take safely; drop the trailing backslash";
    }

    /// <summary>
    /// Command line for <c>cmd.exe</c> running a batch file. Callers must have passed
    /// <see cref="CheckBatchArguments"/>; with no metacharacters, plain quoting is exact.
    /// </summary>
    public static string ForBatch(string cmdExe, string batchPath, IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        if (CheckBatchArguments(arguments) is { } refused)
        {
            throw new ArgumentException(refused, nameof(arguments));
        }
        var inner = new StringBuilder();
        inner.Append('"').Append(batchPath).Append('"');
        foreach (var a in arguments)
        {
            inner.Append(' ');
            inner.Append(a.Length == 0 || a.Any(c => c is ' ' or '\t') ? "\"" + a + "\"" : a);
        }
        // /s strips exactly the outer quotes and keeps the rest verbatim; /d skips AutoRun; /v:OFF disables `!` expansion.
        return $"\"{cmdExe}\" /d /e:ON /v:OFF /s /c \"{inner}\"";
    }

    /// <summary>Quotes one argument so <c>CommandLineToArgvW</c> returns it unchanged.</summary>
    public static void AppendQuoted(StringBuilder sb, string arg)
    {
        ArgumentNullException.ThrowIfNull(sb);
        ArgumentNullException.ThrowIfNull(arg);
        if (arg.Length > 0 && arg.IndexOfAny([' ', '\t', '\n', '\v', '"']) < 0)
        {
            sb.Append(arg);
            return;
        }
        sb.Append('"');
        var backslashes = 0;
        foreach (var c in arg)
        {
            if (c == '\\')
            {
                backslashes++;
                continue;
            }
            if (c == '"')
            {
                // 2n+1 backslashes then the quote: n literal backslashes and a literal quote.
                sb.Append('\\', (backslashes * 2) + 1).Append('"');
            }
            else
            {
                sb.Append('\\', backslashes).Append(c);
            }
            backslashes = 0;
        }
        // Before the closing quote, backslashes are doubled so they stay literal.
        sb.Append('\\', backslashes * 2).Append('"');
    }

    /// <summary>
    /// A Unicode environment block: <c>name=value\0</c> entries sorted case-insensitively, ending
    /// with an extra <c>\0</c> (the marshaller adds the final terminator).
    /// </summary>
    public static string EnvironmentBlock(IReadOnlyDictionary<string, string> environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        var sb = new StringBuilder();
        foreach (var (k, v) in environment.OrderBy(p => p.Key.ToUpperInvariant(), StringComparer.Ordinal))
        {
            if (k.Length == 0 || k.Contains('=', StringComparison.Ordinal) || k.Contains('\0', StringComparison.Ordinal) || v.Contains('\0', StringComparison.Ordinal))
            {
                continue;
            }
            sb.Append(k).Append('=').Append(v).Append('\0');
        }
        if (sb.Length == 0)
        {
            sb.Append('\0');
        }
        return sb.Append('\0').ToString();
    }
}
