using System.Security.Cryptography;
using System.Text;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Delivery.Setup;

/// <summary>How one setup run ended (M3-22a).</summary>
public enum SetupStatus
{
    /// <summary>Every setup command passed.</summary>
    Passed,

    /// <summary>A command ran and failed (non-zero exit, timeout, a cap); the output tail is kept.</summary>
    Failed,

    /// <summary>A command's program is not installed or not on PATH (DLV-039): a host setup, never a code defect.</summary>
    MissingProgram,

    /// <summary>A command is not one runnable command (a plan error the plan check should have caught).</summary>
    Refused,
}

/// <summary>Stable codes of the setup step (M3-22a).</summary>
public static class SetupCodes
{
    /// <summary>A setup command failed: the task stops with its real output (Environmental, no question, no rewrite).</summary>
    public const string Failed = "setup_failed";

    /// <summary>A setup command's program is missing; before the session the agent is told to ask for a host setup.</summary>
    public const string MissingProgram = "setup_missing_program";

    /// <summary>The setup changed files before the proof and they could not be committed, so the proof would not test a commit.</summary>
    public const string ChangedFiles = "setup_changed_files";

    /// <summary>
    /// The agent stopped on a command Autonomous mode does not run (the session's denials, then a question): a plain stop that
    /// names the command, never a question answered alone (M3-22a (3)).
    /// </summary>
    public const string CommandNeeded = "command_needed";
}

/// <summary>
/// M3-22a: the last setup run of a task, kept in the state for the next brief, the block and the rewrite (facts, not claims).
/// Every text is redacted already (the proof runner's evidence, DLV-048).
/// </summary>
/// <param name="Command">The command that ended the run (the failed one, or the last one when all passed).</param>
/// <param name="OutputTail">The end of that command's output.</param>
/// <param name="Detail">For a refusal or a missing program: the runner's reason.</param>
public sealed record SetupResult(SetupStatus Status, string? Command, int? ExitCode, string? OutputTail, string? Detail, DateTimeOffset At)
{
    /// <summary>One plain line for a model brief or a block detail.</summary>
    public string Line => Status switch
    {
        SetupStatus.Passed => $"the setup passed (`{Command}`)",
        SetupStatus.Failed => $"the setup command `{Command}` failed (exit {(ExitCode is { } e ? e.ToString(System.Globalization.CultureInfo.InvariantCulture) : "none")})",
        SetupStatus.MissingProgram => $"the setup command `{Command}` could not start: {Detail}",
        _ => $"the setup command `{Command}` was refused: {Detail}",
    };
}

/// <summary>
/// M3-22a: the project's setup commands, run by the app (never the agent) through the proof runner (Job Object limits,
/// timeouts, redaction), before the executor's session and before each proof, and in the scratch checkouts of an integration
/// and the final check. A run is skipped when none of the task's <see cref="TaskDocument.SetupInputs"/> exists yet (an empty
/// repository whose first task creates the manifest), and repeated only when their content changed (<see cref="InputsKey"/>).
/// No stack is named anywhere (principle 8): the commands and their inputs come from the approved plan.
/// </summary>
public static class TaskSetup
{
    /// <summary>The commit message's text for files a setup wrote before the proof (a lock file), committed by the app.</summary>
    public const string LeftoverText = "files the setup wrote";

    /// <summary>The key of a workspace with no inputs listed: the setup runs once.</summary>
    public const string NoInputs = "no-inputs";

    /// <summary>
    /// A hash of the inputs' paths and bytes, or null when the setup has nothing to read yet (inputs listed, none present).
    /// An input that cannot be read counts as changed (fail toward running the setup).
    /// </summary>
    public static string? InputsKey(string worktree, IReadOnlyList<string> inputs)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(worktree);
        ArgumentNullException.ThrowIfNull(inputs);
        if (inputs.Count == 0)
            return NoInputs;
        var any = false;
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var input in inputs)
        {
            sha.AppendData(Encoding.UTF8.GetBytes(input + "\n"));
            if (PlanCheck.SetupInputProblem(input) is not null)
                continue; // never read outside the workspace (the plan check refuses it anyway)
            var path = Path.Combine(worktree, input.Replace('\\', '/'));
            try
            {
                if (!File.Exists(path))
                {
                    sha.AppendData("absent\n"u8);
                    continue;
                }
                any = true;
                sha.AppendData(SHA256.HashData(File.ReadAllBytes(path)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                any = true;
                sha.AppendData(Encoding.UTF8.GetBytes("unreadable " + Guid.NewGuid().ToString("N")));
            }
        }
        return any ? Convert.ToHexStringLower(sha.GetHashAndReset()) : null;
    }

    /// <summary>
    /// Runs every setup command once, in order, stopping at the first that does not pass (no flaky rerun, no test cycle). The
    /// proof runner's error (a cancelled run, an unusable worktree) comes back as the error.
    /// </summary>
    public static async Task<Result<SetupResult, DeliveryError>> RunAsync(ITaskProof runner, IReadOnlyList<string> setup, string worktree,
        string sha, DateTimeOffset at, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(setup);
        var run = await runner.RunAsync(setup, worktree, sha, rerunAvailable: false, progress: null, ct).ConfigureAwait(false);
        if (!run.TryGetValue(out var evidence))
            return run.Error;
        return Of(evidence, setup, at);
    }

    /// <summary>The setup result of one proof-runner evidence over the setup list.</summary>
    public static SetupResult Of(ProofEvidence evidence, IReadOnlyList<string> setup, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(setup);
        var last = evidence.Runs.Count > 0 ? evidence.Runs[^1] : null;
        var index = last?.Index ?? evidence.Runs.Count;
        var command = At(evidence.Proof, index);
        return evidence.Status switch
        {
            ProofStatus.Passed or ProofStatus.PassedFlaky => new(SetupStatus.Passed, At(evidence.Proof, evidence.Proof.Count - 1), 0, last?.Run.OutputTail, null, at),
            ProofStatus.Failed => new(SetupStatus.Failed, command, last?.Run.ExitCode, last?.Run.OutputTail, null, at),
            ProofStatus.MissingProgram => new(SetupStatus.MissingProgram, NextCommand(evidence), last?.Run.ExitCode, last?.Run.OutputTail,
                evidence.Problem?.Detail ?? "the program is missing", at),
            _ => new(SetupStatus.Refused, NextCommand(evidence), null, null, evidence.Problem?.Detail ?? "the command could not run", at),
        };
    }

    /// <summary>A command refused or unresolvable before it ran is the one after the last run (a spawn failure is the last run).</summary>
    private static string? NextCommand(ProofEvidence evidence)
    {
        var ranLast = evidence.Runs.Count > 0 && evidence.Runs[^1].Run.ExitCode is null;
        var index = ranLast ? evidence.Runs[^1].Index : evidence.Runs.Count == 0 ? 0 : evidence.Runs[^1].Index + 1;
        return At(evidence.Proof, index);
    }

    private static string? At(IReadOnlyList<string> list, int index) =>
        list.Count == 0 ? null : list[Math.Clamp(index, 0, list.Count - 1)];

    /// <summary>The block of a setup that did not pass, with the real output (M3-22a (2)): Environmental, so no automatic rewrite.</summary>
    public static BlockInfo Block(SetupResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var code = result.Status == SetupStatus.MissingProgram ? SetupCodes.MissingProgram : SetupCodes.Failed;
        var tail = string.IsNullOrWhiteSpace(result.OutputTail) ? string.Empty
            : "\n" + string.Join('\n', result.OutputTail.Trim().Split('\n').TakeLast(20));
        return new BlockInfo(code, BlockClass.Environmental, result.Line + tail);
    }
}
