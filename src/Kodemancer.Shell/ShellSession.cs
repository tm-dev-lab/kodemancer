using System.Management.Automation;
using System.Management.Automation.Runspaces;
using Kodemancer.Core.Models;
using Kodemancer.Core.Tools.Commands.Helper;

namespace Kodemancer.Shell;

/// <summary>
/// Runs the wrapped script in the locked session and streams it: pipeline output (native stdout included, as lines)
/// and <c>Write-Host</c> to stdout; errors (native stderr lines included) and warnings to stderr. Returns the exit
/// code by <see cref="ShellExitStatus"/>, or an error when the session itself could not start.
/// </summary>
internal static class ShellSession
{
    public static Result<int, string> Run(string script, TextWriter stdout, TextWriter stderr)
    {
        LockedSession.LockProcessEnvironment();
        var host = new ExitHost();
        Runspace runspace;
        try
        {
            runspace = RunspaceFactory.CreateRunspace(host, LockedSession.Create());
            runspace.Open();
        }
        catch (Exception ex) when (ex is PSInvalidOperationException or RuntimeException or InvalidRunspaceStateException or IOException)
        {
            return Result.Fail<int, string>($"the PowerShell session could not start: {ex.Message}");
        }
        using (runspace)
        {
            using var prelude = System.Management.Automation.PowerShell.Create(runspace);
            prelude.AddScript(LockedSession.Prelude).Invoke();
            using var ps = System.Management.Automation.PowerShell.Create(runspace);
            var output = new PSDataCollection<string>();
            output.DataAdded += (_, e) => stdout.WriteLine(output[e.Index]);
            ps.Streams.Error.DataAdded += (_, e) => stderr.WriteLine(Render(ps.Streams.Error[e.Index]));
            ps.Streams.Warning.DataAdded += (_, e) => stderr.WriteLine("WARNING: " + ps.Streams.Warning[e.Index]);
            ps.Streams.Information.DataAdded += (_, e) =>
            {
                var record = ps.Streams.Information[e.Index];
                if (record.Tags.Contains("PSHOST"))
                {
                    stdout.WriteLine(record.MessageData); // Write-Host: pwsh prints it on stdout
                }
            };
            ps.AddScript(script).AddCommand("Out-String").AddParameter("Stream");
            var terminating = false;
            try
            {
                ps.Invoke(null, output);
            }
            catch (RuntimeException ex)
            {
                // A terminating error (throw, a failed start): the line ends here and the code is not 0.
                terminating = true;
                stderr.WriteLine(Render(ex.ErrorRecord));
            }
            stdout.Flush();
            stderr.Flush();
            var ok = runspace.SessionStateProxy.GetVariable(ScriptWrapper.StatusVariable) as bool?;
            var last = runspace.SessionStateProxy.GetVariable("LASTEXITCODE") is int code ? code : (int?)null;
            return ShellExitStatus.Final(host.ExitCode, terminating, ok ?? !ps.HadErrors, last);
        }
    }

    /// <summary>A native stderr line as written; a PowerShell error as <c>Command: message</c>, like pwsh's concise view.</summary>
    private static string Render(ErrorRecord record)
    {
        if (record.Exception is RemoteException || record.CategoryInfo.Reason == nameof(RemoteException))
        {
            return record.ToString();
        }
        var command = record.InvocationInfo?.MyCommand?.Name;
        return string.IsNullOrEmpty(command) ? record.ToString() : $"{command}: {record}";
    }
}
