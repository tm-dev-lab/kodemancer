using System.Collections;
using Kodemancer.Core.Permissions;
using Kodemancer.Core.Tools.Commands;

namespace Kodemancer.Core.Delivery.Proof;

/// <summary>
/// Configuration of the proof runner, set by the host app. Nothing here says how to test a project (BLUEPRINT principle
/// 9); the only project input is <see cref="Policy"/>, whose denied patterns narrow what may run.
/// </summary>
public sealed record ProofOptions
{
    /// <summary>DLV-032: per entry wall-clock limit, 600 s by default.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(600);

    /// <summary>DLV-032: bytes of combined output kept per entry, tail-biased.</summary>
    public int TailBytes { get; init; } = 64 * 1024;

    /// <summary>LTP-063 caps of the Job Object (Windows) for each entry.</summary>
    public ResourceLimits Limits { get; init; } = ResourceLimits.ForThisMachine();

    /// <summary>Where per-entry temp folders are made; defaults to the system temp folder.</summary>
    public string? TempRoot { get; init; }

    /// <summary>Host environment the child inherits from (minus secret names, M1-16); defaults to this process's.</summary>
    public IDictionary? HostEnvironment { get; init; }

    /// <summary>Exact variable names never passed to the child (the app's own key variables).</summary>
    public IReadOnlyList<string> ScrubVariables { get; init; } = [];

    public IReadOnlyDictionary<string, string>? ExtraEnvironment { get; init; }

    /// <summary>Executable-file test for program resolution; tests may replace it.</summary>
    public Func<string, bool> IsExecutable { get; init; } = ProgramResolver.IsExecutableFile;

    public Func<DateTimeOffset> Clock { get; init; } = () => DateTimeOffset.UtcNow;

    /// <summary>
    /// M2-06 review F-01: the project's command policy. Only its denied patterns apply (with the built-ins, LTP-068);
    /// its allowlist does not, since a proof entry never needs approval to run.
    /// </summary>
    public CommandPolicy Policy { get; init; } = CommandPolicy.Empty;

    /// <summary>DLV-048 redaction of every text in the evidence; tests may replace it to exercise the fail-closed path.</summary>
    public Func<string, string> Redact { get; init; } = SecretRedactor.Redact;
}

/// <summary>
/// M3-03: one entry of a proof run starting (<see cref="Outcome"/> null) or finishing. Ids and codes only, never the command
/// text or its output. Outcomes: <c>passed</c>, <c>failed</c>, <c>cancelled</c>, another termination as its code
/// (<c>timed_out</c>, <c>start_failed</c>, <c>memory_limit</c>...), and for an entry refused before it ran (no start reported)
/// the <see cref="ProofCodes"/> problem code (a refusal or <c>missing_program</c>).
/// </summary>
public sealed record ProofEntryProgress(int Index, bool Rerun, string? Outcome, int? ExitCode);

/// <summary>Overall outcome of one proof run.</summary>
public enum ProofStatus
{
    Passed,

    /// <summary>DLV-037: an entry failed and passed on its immediate rerun; the reviewer must acknowledge it (M2-08).</summary>
    PassedFlaky,

    Failed,

    /// <summary>An entry is not one runnable command (a plan error, M2-05 should have caught it); nothing after it ran.</summary>
    Refused,

    /// <summary>DLV-039: the program could not be resolved or spawned; Environmental, never rerun as flaky.</summary>
    MissingProgram,
}

/// <summary>Stable codes of proof problems, warnings and errors.</summary>
public static class ProofCodes
{
    /// <summary>The entry holds an unquoted shell operator: one entry is one command (Decision Log "Proof").</summary>
    public const string ShellOperator = "shell_operator";

    /// <summary>M2-06 review F-01: the entry hits a hard denial (privilege, encoded PowerShell, a denied pattern).</summary>
    public const string DeniedCommand = "denied_command";

    /// <summary>M2-06 review F-01: the entry hands code to a shell, cmd or PowerShell (<see cref="ProofEntryCheck.ShellWrapper"/>).</summary>
    public const string ShellWrapper = "shell_wrapper";

    /// <summary>M2-22: the entry is past the wrapper and expansion caps (<see cref="ProofEntryCheck.TooComplex"/>).</summary>
    public const string TooComplex = CommandShape.TooComplexCode;

    /// <summary>The entry cannot be tokenized or its program or arguments break LTP-053/LTP-054.</summary>
    public const string InvalidEntry = "invalid_entry";

    /// <summary>An argument leaves the worktree; only a human may allow that (market audit Q7) and the runner has none.</summary>
    public const string OutsideWorkspace = "outside_workspace";

    public const string MissingProgram = "missing_program";

    public const string TestsFailed = "tests_failed";

    public const string SilentPass = "silent_pass";

    public const string Flaky = "flaky";

    public const string Cancelled = "proof_cancelled";

    /// <summary>The worktree path cannot be canonicalized.</summary>
    public const string InvalidWorktree = "invalid_worktree";

    public const string EmptyProof = DeliveryCodes.EmptyProof;
}

/// <summary>One execution of one proof entry. <see cref="Run"/> is the receipt's shape (already redacted, DLV-048).</summary>
public sealed record ProofEntryRun(int Index, ProofRun Run, bool IsRerun, bool SilentPass);

/// <summary>Non-blocking remark the reviewer sees (DLV-037 flaky, DLV-040 silent pass).</summary>
public sealed record ProofWarning(string Code, int Index, string Detail);

/// <summary>
/// DLV-031: what the app proved, bound to the tested SHA and to a hash of the proof list as written. Every text in it
/// is redacted (DLV-048). <see cref="Problem"/> is set for <see cref="ProofStatus.Refused"/> and
/// <see cref="ProofStatus.MissingProgram"/>; <see cref="Failure"/> for <see cref="ProofStatus.Failed"/>.
/// </summary>
public sealed record ProofEvidence
{
    public required string TestedSha { get; init; }

    /// <summary>SHA-256 of the proof list as a JSON array of the raw entries (<see cref="ProofRunner.HashProof"/>).</summary>
    public required string ProofHash { get; init; }

    /// <summary>The proof list, redacted; the receipt's test command (principle 9).</summary>
    public required IReadOnlyList<string> Proof { get; init; }

    public required DateTimeOffset TestedAt { get; init; }

    public required ProofStatus Status { get; init; }

    /// <summary>In run order; a rerun follows the run it repeats.</summary>
    public required IReadOnlyList<ProofEntryRun> Runs { get; init; }

    public IReadOnlyList<ProofWarning> Warnings { get; init; } = [];

    public FailureSignature? Failure { get; init; }

    public BlockInfo? Problem { get; init; }

    /// <summary>DLV-037: this run spent the attempt's single rerun; the caller records it for the attempt.</summary>
    public bool RerunUsed { get; init; }

    public bool Passed => Status is ProofStatus.Passed or ProofStatus.PassedFlaky;
}
