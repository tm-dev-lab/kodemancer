using System.Text;

namespace Kodemancer.AdminTerminal.Spike;

/// <summary>
/// M3-01b spike (throwaway; M3-11 moves the builder into Hosting): the command line for the administrator terminal.
/// Owner decision (option c): Windows PowerShell 5.1 opens with a guidance-only bootstrap; the command never enters
/// the shell from Kodemancer: it stays in the app with a Copy button, and the user pastes it. The prompt prefill was
/// dropped after four CI runs (see the plan's Surprises).
/// </summary>
public static class AdminTerminalBootstrap
{
    public const string Guidance =
        "Kodemancer opened this administrator window. Nothing has run. Paste the command you copied in Kodemancer " +
        "with Ctrl+V, read it, then press Enter to run it.";

    public static string PowerShellExe =>
        Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");

    public static string Arguments() => "-NoLogo -NoProfile -NoExit -EncodedCommand " + Encode(Script());

    public static string Encode(string script) => Convert.ToBase64String(Encoding.Unicode.GetBytes(script));

    // PowerShell 5.1 syntax, inside & { } so nothing stays in the user's session. The guidance is a constant of ours.
    public static string Script() => "& { Write-Host '" + Guidance.Replace("'", "''", StringComparison.Ordinal) + "' }";
}
