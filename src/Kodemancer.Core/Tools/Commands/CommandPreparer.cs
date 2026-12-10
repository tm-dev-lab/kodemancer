using Kodemancer.Core.Models;

namespace Kodemancer.Core.Tools.Commands;

/// <summary>A command ready to launch: resolved program and the exact argument vector.</summary>
/// <param name="Tokens">The tokens as the model wrote them (LTP-053).</param>
/// <param name="Program">Absolute path of the executable to start.</param>
/// <param name="Arguments">Arguments passed to <paramref name="Program"/>.</param>
/// <param name="IsShellWrapper">
/// Windows <c>.bat</c>/<c>.cmd</c> (runs through cmd.exe) or the PowerShell host: a shell wrapper,
/// never auto-allowed (LTP-053, LTP-070; M1-06).
/// </param>
/// <param name="Host">How the tokens run.</param>
public sealed record PreparedCommand(
    IReadOnlyList<string> Tokens, string Program, IReadOnlyList<string> Arguments, bool IsShellWrapper, CommandHost Host)
{
    /// <summary>
    /// LTP-054, market audit Q7: an argument leaves the workspace. The gate then asks the human once with
    /// this reason; it never auto-runs (no allowlist, run grant, always or Full auto).
    /// </summary>
    public string? OutsideRoot { get; init; }
}

/// <summary>
/// Structural checks and resolution, before any permission step (LTP-053, LTP-054): program token
/// rules and PATH lookup, argument path rules, and the batch-file metacharacter refusal. Refusals
/// here are not permission denials.
/// </summary>
public static class CommandPreparer
{
    /// <param name="tokens">Output of <see cref="CommandTokenizer"/>.</param>
    /// <param name="host">Direct (default) or the explicit PowerShell host.</param>
    /// <param name="root">Canonical workspace root.</param>
    /// <param name="workingDirectory">Absolute working directory under the root.</param>
    /// <param name="environment">The child environment; its PATH and PATHEXT drive the lookup.</param>
    /// <param name="windows">Apply Windows rules.</param>
    /// <param name="isExecutable">File test; defaults to <see cref="ProgramResolver.IsExecutableFile"/>.</param>
    public static Result<PreparedCommand, string> Prepare(
        IReadOnlyList<string> tokens, CommandHost host, string root, string workingDirectory,
        IReadOnlyDictionary<string, string> environment, bool windows, Func<string, bool>? isExecutable = null)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentNullException.ThrowIfNull(environment);
        if (tokens.Count == 0)
        {
            return Fail("the command is empty");
        }
        isExecutable ??= ProgramResolver.IsExecutableFile;
        var path = CommandEnvironment.Get(environment, "PATH", windows);
        var pathExt = CommandEnvironment.Get(environment, "PATHEXT", windows);
        var args = tokens.Skip(1).ToList();
        var argCheck = ArgumentRules.Inspect(args, root, workingDirectory, windows);
        if (argCheck.Error is { } argError)
        {
            return Fail(argError);
        }
        var outside = argCheck.OutsideRoot;
        if (host == CommandHost.PowerShell)
        {
            if (ProgramResolver.CheckToken(tokens[0], windows) is { } tokenError)
            {
                return Fail(tokenError);
            }
            if (PowerShellHost.CheckArguments(tokens) is { } hostError)
            {
                return Fail(hostError);
            }
            foreach (var exe in PowerShellHost.Executables(windows))
            {
                var shell = ProgramResolver.Resolve(exe, path, pathExt, windows, isExecutable);
                if (shell.TryGetValue(out var found))
                {
                    return new PreparedCommand(tokens, found.Path, PowerShellHost.Arguments(tokens), true, host) { OutsideRoot = outside };
                }
            }
            return Fail("PowerShell (pwsh or powershell) was not found in PATH");
        }
        var resolved = ProgramResolver.Resolve(tokens[0], path, pathExt, windows, isExecutable);
        if (!resolved.TryGetValue(out var program))
        {
            return Fail(resolved.Error);
        }
        if (program.IsShellWrapper && Windows.WindowsCommandLine.CheckBatchArguments(args) is { } batchError)
        {
            return Fail(batchError);
        }
        return new PreparedCommand(tokens, program.Path, args, program.IsShellWrapper, host) { OutsideRoot = outside };
    }

    private static Result<PreparedCommand, string> Fail(string message) => Result.Fail<PreparedCommand, string>(message);
}
