namespace Kodemancer.Core.Tools.Commands.Helper;

/// <summary>
/// M1-18c: the exit code of a <c>run_command</c> line, as the shell helper reports it. PowerShell 7 decides what runs:
/// <list type="bullet">
/// <item><c>a &amp;&amp; b</c>: b runs only when a succeeded (<c>$?</c> true: a native exit code 0, or a cmdlet with no error);</item>
/// <item><c>a || b</c>: b runs only when a failed;</item>
/// <item><c>a; b</c> (or a newline): b always runs;</item>
/// <item><c>a | b</c>: one pipeline; its status is PowerShell's <c>$?</c> after it (<c>| Select-Object -First N</c> stops
/// the upstream native program once it has N lines).</item>
/// </list>
/// The final code, in order (the M1-18a spike rule, verified on Windows CI):
/// <list type="number">
/// <item><c>exit N</c> anywhere: N (also when it stops the line early);</item>
/// <item>a terminating error (<c>throw</c>, a parse-time-valid line that fails to start): 1;</item>
/// <item>the last statement succeeded (<c>$?</c>): 0, even after an earlier failure (<c>cmd /c exit 3; Write-Output hi</c> is 0);</item>
/// <item>it failed: the last native exit code when it is not 0 (<c>cmd /c exit 7</c> is 7), else 1.</item>
/// </list>
/// Known edge (documented, not hidden): a failing cmdlet after a failed native program reports that program's code
/// (<c>cmd /c exit 3; Get-Item missing</c> is 3, not 1): <c>$LASTEXITCODE</c> is not reset by cmdlets. The code is
/// still non-zero, which is what a proof or a chain relies on.
/// </summary>
public static class ShellExitStatus
{
    /// <param name="exitRequested">The N of an <c>exit N</c> the session reached, if any.</param>
    /// <param name="terminatingError">The invocation ended with a terminating error.</param>
    /// <param name="lastSucceeded"><c>$?</c> after the last statement.</param>
    /// <param name="lastExitCode"><c>$LASTEXITCODE</c>, when it holds an integer.</param>
    public static int Final(int? exitRequested, bool terminatingError, bool lastSucceeded, int? lastExitCode)
    {
        if (exitRequested is { } n)
        {
            return n;
        }
        if (terminatingError)
        {
            return 1;
        }
        if (lastSucceeded)
        {
            return 0;
        }
        return lastExitCode is { } code and not 0 ? code : 1;
    }
}
