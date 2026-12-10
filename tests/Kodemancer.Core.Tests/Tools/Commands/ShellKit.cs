using Kodemancer.Core.Tools.Commands;
using Kodemancer.Core.Tools.Commands.Helper;
using Kodemancer.PowerShell;

namespace Kodemancer.Core.Tests.Tools.Commands;

/// <summary>M1-18c test kit: run_command with the real parser and a fake helper path (nothing is started).</summary>
internal static class ShellKit
{
    public const string FakeHelperPath = "/fake/shell/Kodemancer.Shell.exe";

    /// <summary>Allows every line that parses; the Allow carries the plan hash like the real gate.</summary>
    public static AllowAllCommandGate Gate { get; } = new(ShellParser.Instance);

    public static ShellHelperLocator FakeHelper { get; } = new(FakeHelperPath, exists: _ => true);

    public static RunCommandOptions Options(RunCommandOptions? options = null) =>
        (options ?? new RunCommandOptions()) with { ShellHelper = FakeHelper };
}

/// <summary>Records the helper launch and the command file it would read; returns a scripted result.</summary>
internal sealed class RecordingRunner : ICommandRunner
{
    public int Calls { get; private set; }

    public CommandSpec? Last { get; private set; }

    /// <summary>The command file's text, read while the "helper" runs (it is deleted afterwards).</summary>
    public string? CommandText { get; private set; }

    public string? StartError { get; init; }

    public bool TempExistedDuringRun { get; private set; }

    public Func<CommandSpec, CommandResult>? Result { get; init; }

    public Task<CommandResult> RunAsync(CommandSpec spec, CancellationToken ct)
    {
        Calls++;
        Last = spec;
        TempExistedDuringRun = Directory.Exists(CommandEnvironment.Get(spec.Environment, "TEMP", OperatingSystem.IsWindows()));
        var file = spec.Arguments.Count == 6 ? spec.Arguments[1] : null;
        CommandText = file is not null && File.Exists(file) ? File.ReadAllText(file) : null;
        if (StartError is { } e)
        {
            return Task.FromResult(CommandResult.StartFailure(e, spec));
        }
        return Task.FromResult(Result?.Invoke(spec)
            ?? new CommandResult { Termination = CommandTermination.Exited, ExitCode = 0, Stdout = "x", Limits = spec.Limits, Timeout = spec.Timeout });
    }
}
