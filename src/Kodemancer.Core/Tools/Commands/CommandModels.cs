namespace Kodemancer.Core.Tools.Commands;

/// <summary>Why a command stopped (LTP-064: the model is told which limit killed it).</summary>
public enum CommandTermination
{
    /// <summary>The process exited on its own.</summary>
    Exited,

    /// <summary>The time limit expired and the tree was killed (LTP-059).</summary>
    TimedOut,

    /// <summary>The caller cancelled and the tree was killed (LTP-062).</summary>
    Cancelled,

    /// <summary>The memory cap tripped (LTP-063, LTP-064).</summary>
    MemoryLimit,

    /// <summary>The process-count cap tripped (LTP-063, LTP-064).</summary>
    ProcessLimit,

    /// <summary>The process could not be started.</summary>
    StartFailed,
}

/// <summary>How a limit was detected: a Job Object notification is definitive; output markers are a heuristic (LTP-064).</summary>
public enum LimitEvidence
{
    None,
    JobNotification,
    OutputMarkers,
}

/// <summary>How the command tokens are run (LTP-053; PowerShell only when explicitly asked).</summary>
public enum CommandHost
{
    /// <summary>The program is started directly, with the arguments as a vector. The default.</summary>
    Direct,

    /// <summary>The tokens run through <c>pwsh</c>/<c>powershell -NoProfile -NonInteractive</c>, each argument a literal.</summary>
    PowerShell,
}

/// <summary>Live progress for a heartbeat (LTP-065). <see cref="LastLine"/> is a complete, control-stripped line or null.</summary>
public sealed record CommandProgress(long BytesCaptured, string? LastLine, TimeSpan Elapsed, TimeSpan Limit);

/// <summary>A fully resolved process launch: absolute program, argument vector, explicit environment.</summary>
public sealed record CommandSpec
{
    public CommandSpec(string program, IReadOnlyList<string> arguments, string workingDirectory, IReadOnlyDictionary<string, string> environment)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(program);
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentException.ThrowIfNullOrWhiteSpace(workingDirectory);
        ArgumentNullException.ThrowIfNull(environment);
        Program = program;
        Arguments = arguments;
        WorkingDirectory = workingDirectory;
        Environment = environment;
    }

    /// <summary>Absolute path of the program to start.</summary>
    public string Program { get; init; }

    public IReadOnlyList<string> Arguments { get; init; }

    public string WorkingDirectory { get; init; }

    /// <summary>The complete child environment; nothing is inherited (LTP-062).</summary>
    public IReadOnlyDictionary<string, string> Environment { get; init; }

    /// <summary>LTP-059: 300 s for <c>run_command</c>. The clock starts when the process starts.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(300);

    public ResourceLimits Limits { get; init; } = ResourceLimits.ForThisMachine();

    /// <summary>Called on every heartbeat while the command runs (LTP-065). Must not throw.</summary>
    public Action<CommandProgress>? OnProgress { get; init; }

    public TimeSpan HeartbeatInterval { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Windows: the program is a <c>.bat</c>/<c>.cmd</c> and must run through <c>cmd.exe</c> (LTP-053).</summary>
    public bool IsBatchFile { get; init; }
}

/// <summary>Outcome of one command. Output is already bounded per stream (LTP-061).</summary>
public sealed record CommandResult
{
    public required CommandTermination Termination { get; init; }

    /// <summary>Exit code of the main process; null when it never started or its code is unknown.</summary>
    public int? ExitCode { get; init; }

    /// <summary>Head/tail of stdout, decoded lossily as UTF-8 (LTP-061).</summary>
    public string Stdout { get; init; } = string.Empty;

    public string Stderr { get; init; } = string.Empty;

    /// <summary>Total bytes the stream produced, including any dropped middle.</summary>
    public long StdoutBytes { get; init; }

    public long StderrBytes { get; init; }

    /// <summary>From process start to main-process exit or kill.</summary>
    public TimeSpan Duration { get; init; }

    public TimeSpan Timeout { get; init; }

    public required ResourceLimits Limits { get; init; }

    public LimitEvidence LimitEvidence { get; init; }

    /// <summary>Why the start failed (only with <see cref="CommandTermination.StartFailed"/>).</summary>
    public string? StartError { get; init; }

    public static CommandResult StartFailure(string message, CommandSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return new() { Termination = CommandTermination.StartFailed, StartError = message, Limits = spec.Limits, Timeout = spec.Timeout };
    }
}

/// <summary>Runs one resolved command: no shell, null stdin, explicit env, whole-tree kill (LTP-053, LTP-062).</summary>
public interface ICommandRunner
{
    /// <summary>Never throws for expected failures: a start failure, timeout or cancellation is a typed result.</summary>
    Task<CommandResult> RunAsync(CommandSpec spec, CancellationToken ct);
}

/// <summary>Picks the runner for the current OS.</summary>
public static class CommandRunners
{
    public static ICommandRunner ForCurrentOs() =>
        OperatingSystem.IsWindows() ? new Windows.WindowsCommandRunner() : new PosixCommandRunner();
}
