using System.Text;
using System.Text.RegularExpressions;

namespace Kodemancer.Core.Tools.Commands;

/// <summary>
/// The opt-in PowerShell host (never the default; rulebook chapter 02 open question 3). Tokens stay
/// an argument vector: token 0 is invoked with <c>&amp;</c> and every argument becomes a
/// single-quoted literal, except a bare parameter name (<c>-Name</c> or <c>-Name:</c>, letters,
/// digits and <c>_</c> only), which cannot carry code. Nothing is expanded: no variables,
/// subexpressions or operators. The script goes through <c>-EncodedCommand</c> so the command line
/// carries only base64, sidestepping the PowerShell command-line quoting bugs.
/// </summary>
public static partial class PowerShellHost
{
    /// <summary>
    /// Structural refusal for every token (LTP-053, LTP-054). PowerShell resolves token 0 itself
    /// (<c>npm</c> may become <c>npm.cmd</c>) and rebuilds native command lines with Legacy argument
    /// passing (always on Windows PowerShell 5.1; for batch files on pwsh 7.3+): only arguments with
    /// spaces are quoted and an embedded <c>"</c> is never escaped. So a <c>"</c> could split one
    /// checked token into several native arguments, a cmd metacharacter could run code inside
    /// cmd.exe (BatBadBut), and a trailing <c>\</c> would escape the closing quote. All are refused.
    /// </summary>
    public static string? CheckArguments(IReadOnlyList<string> tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        if (Windows.WindowsCommandLine.CheckBatchArguments(tokens) is { } refused)
        {
            return refused.Replace("batch files (.bat/.cmd)", "the PowerShell host", StringComparison.Ordinal);
        }
        var trailing = tokens.FirstOrDefault(t => t.EndsWith('\\'));
        return trailing is null
            ? null
            : $"argument `{trailing}` ends with a backslash, which the PowerShell host cannot pass safely; drop the trailing backslash";
    }

    /// <summary>Executables tried in order. <c>powershell</c> (Windows PowerShell 5.1) only exists on Windows.</summary>
    public static IReadOnlyList<string> Executables(bool windows) => windows ? ["pwsh", "powershell"] : ["pwsh"];

    /// <summary>Host arguments: <c>-NoProfile -NonInteractive -NoLogo -EncodedCommand &lt;base64&gt;</c>.</summary>
    public static IReadOnlyList<string> Arguments(IReadOnlyList<string> tokens) =>
        ["-NoProfile", "-NonInteractive", "-NoLogo", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(Script(tokens)))];

    /// <summary>The script run by the host: UTF-8 output (LTP-061 Windows note), the call, then its exit status.</summary>
    public static string Script(IReadOnlyList<string> tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentOutOfRangeException.ThrowIfZero(tokens.Count);
        var call = new StringBuilder("& ").Append(Literal(tokens[0]));
        foreach (var t in tokens.Skip(1))
        {
            call.Append(' ').Append(ParameterName().IsMatch(t) ? t : Literal(t));
        }
        return string.Join('\n',
            "$ProgressPreference = 'SilentlyContinue'",
            "try { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false } catch { }",
            "$OutputEncoding = New-Object System.Text.UTF8Encoding $false",
            "$global:LASTEXITCODE = $null",
            call.ToString(),
            "$kmOk = $?",
            "if ($null -ne $global:LASTEXITCODE -and $global:LASTEXITCODE -ne 0) { exit $global:LASTEXITCODE }",
            "if (-not $kmOk) { exit 1 }",
            "exit 0");
    }

    /// <summary>A PowerShell single-quoted literal. Every single-quote form PowerShell accepts (' ‘ ’ ‚ ‛) is doubled.</summary>
    public static string Literal(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var sb = new StringBuilder("'");
        foreach (var c in value)
        {
            sb.Append(c);
            if (c is '\'' or '‘' or '’' or '‚' or '‛')
            {
                sb.Append(c);
            }
        }
        return sb.Append('\'').ToString();
    }

    [GeneratedRegex(@"^-[A-Za-z_][A-Za-z0-9_]*:?$")]
    private static partial Regex ParameterName();
}
