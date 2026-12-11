using System.Text;

namespace Kodemancer.Hosting;

/// <summary>
/// M3-11 (owner option c after M3-01b): what "Open administrator terminal" starts. Always Windows PowerShell 5.1 (owner Q5), with
/// <c>-NoLogo -NoProfile -NoExit -EncodedCommand</c> and a bootstrap that only prints <see cref="Guidance"/>, a constant of ours.
/// The command the user runs never travels here: it stays in the app with a Copy button and the user pastes it, so nothing is
/// typed at the prompt and nothing runs before the user presses Enter. <see cref="Arguments"/> takes no input on purpose.
/// The app starts the line through the shell's <c>runas</c> verb (UAC); the app itself never elevates.
/// </summary>
public static class AdminTerminalBootstrap
{
    /// <summary>The one line the window prints. ASCII, so the console's code page cannot garble it.</summary>
    public const string Guidance =
        "Kodemancer opened this window as administrator. Nothing has run. Copy one command in Kodemancer, paste it here "
        + "with Ctrl+V (not a right-click), read it, then press Enter.";

    /// <summary>The fixed switches before the encoded bootstrap.</summary>
    public const string Switches = "-NoLogo -NoProfile -NoExit -EncodedCommand ";

    /// <summary>
    /// <c>%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe</c> under <paramref name="systemRoot"/> (the Windows
    /// folder): a full path, never a name looked up on PATH, and never <c>pwsh</c>.
    /// </summary>
    public static string PowerShellPath(string systemRoot)
    {
        ArgumentException.ThrowIfNullOrEmpty(systemRoot);
        return systemRoot.TrimEnd('\\', '/') + @"\System32\WindowsPowerShell\v1.0\powershell.exe";
    }

    /// <summary>The whole argument line: the switches, then the bootstrap as UTF-16LE Base64 (what <c>-EncodedCommand</c> reads).</summary>
    public static string Arguments() => Switches + Encode(Script());

    /// <summary>
    /// The bootstrap in Windows PowerShell 5.1 syntax: one <c>Write-Host</c> of <see cref="Guidance"/> inside <c>&amp; { }</c>,
    /// so nothing is left in the user's session.
    /// </summary>
    public static string Script() => "& { Write-Host '" + Guidance.Replace("'", "''", StringComparison.Ordinal) + "' }";

    /// <summary>What <c>-EncodedCommand</c> takes: the script's UTF-16LE bytes in Base64.</summary>
    public static string Encode(string script)
    {
        ArgumentNullException.ThrowIfNull(script);
        return Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
    }
}
