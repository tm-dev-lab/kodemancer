using System.Globalization;
using System.Management.Automation;
using System.Management.Automation.Host;
using System.Management.Automation.Runspaces;
using System.Text;
using Microsoft.PowerShell;

namespace Kodemancer.Shell;

/// <summary>
/// The locked session (Decision Log "Q1 shell", M1-18a spike): a runspace, never the console host, so profiles are
/// never read and native exit codes survive; module autoload off; only the built-in modules shipped in the helper's
/// own <c>Modules</c> folder, imported by path; that folder is the whole <c>PSModulePath</c>; UTF-8 without BOM for
/// native input, <c>&gt;</c> and <c>Out-File</c>; plain-text rendering (no ANSI); no progress records.
/// </summary>
internal static class LockedSession
{
    private static readonly string[] DefaultModules =
        ["Microsoft.PowerShell.Management", "Microsoft.PowerShell.Utility", "Microsoft.PowerShell.Security"];

    public static string ModuleDirectory => Path.Combine(AppContext.BaseDirectory, "Modules");

    /// <summary>Set before the engine starts: it reads these at first use.</summary>
    public static void LockProcessEnvironment()
    {
        Environment.SetEnvironmentVariable("POWERSHELL_TELEMETRY_OPTOUT", "1");
        Environment.SetEnvironmentVariable("POWERSHELL_UPDATECHECK", "Off");
        Environment.SetEnvironmentVariable("POWERSHELL_CLI_TELEMETRY_OPTOUT", "1");
        Environment.SetEnvironmentVariable("PSModulePath", ModuleDirectory);
    }

    public static InitialSessionState Create()
    {
        var iss = InitialSessionState.CreateDefault2();
        if (OperatingSystem.IsWindows())
        {
            // The gate already asks for every script (.ps1) part (LTP-070); the policy must not block what was approved.
            iss.ExecutionPolicy = ExecutionPolicy.Bypass;
        }
        iss.Variables.Add(new SessionStateVariableEntry(
            "PSModuleAutoLoadingPreference", PSModuleAutoLoadingPreference.None, "Kodemancer: no module autoload"));
        iss.Variables.Add(new SessionStateVariableEntry(
            "OutputEncoding", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), "Kodemancer: UTF-8 without BOM to native commands"));
        foreach (var name in DefaultModules)
        {
            var psd1 = Path.Combine(ModuleDirectory, name, name + ".psd1");
            if (File.Exists(psd1))
            {
                iss.ImportPSModule(psd1);
            }
        }
        return iss;
    }

    /// <summary>Runs first inside the session: the engine may add user and system paths to PSModulePath on start-up.</summary>
    public static string Prelude =>
        $"$env:PSModulePath = '{ModuleDirectory.Replace("'", "''", StringComparison.Ordinal)}'\n"
        + "$PSDefaultParameterValues['Out-File:Encoding'] = 'utf8NoBOM'\n"
        + "$PSDefaultParameterValues['Set-Content:Encoding'] = 'utf8NoBOM'\n"
        + "$PSDefaultParameterValues['Add-Content:Encoding'] = 'utf8NoBOM'\n"
        + "$PSStyle.OutputRendering = 'PlainText'\n"
        + "$ProgressPreference = 'SilentlyContinue'\n";
}

/// <summary>
/// The minimal host: no UI (<c>Write-Host</c> reaches the information stream), and <c>exit N</c> lands in
/// <see cref="SetShouldExit"/>; a hostless runspace would drop it (M1-18a spike).
/// </summary>
internal sealed class ExitHost : PSHost
{
    public int? ExitCode { get; private set; }

    public override string Name => "Kodemancer.Shell";

    public override Version Version { get; } = new(1, 0);

    public override Guid InstanceId { get; } = Guid.NewGuid();

    public override PSHostUserInterface? UI => null;

    public override CultureInfo CurrentCulture => CultureInfo.CurrentCulture;

    public override CultureInfo CurrentUICulture => CultureInfo.CurrentUICulture;

    public override void SetShouldExit(int exitCode) => ExitCode = exitCode;

    public override void EnterNestedPrompt() => throw new NotSupportedException("no nested prompts in Kodemancer.Shell");

    public override void ExitNestedPrompt() => throw new NotSupportedException("no nested prompts in Kodemancer.Shell");

    public override void NotifyBeginApplication()
    {
    }

    public override void NotifyEndApplication()
    {
    }
}
