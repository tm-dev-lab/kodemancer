using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kodemancer.Core.Models;
using Kodemancer.Core.Tools.Commands;
using Kodemancer.Core.Tools.Files;
using TransportRedactor = Kodemancer.Core.Providers.Transport.SecretRedactor;

namespace Kodemancer.Core.Delivery.Proof;

/// <summary>
/// Runs a task's proof (BLUEPRINT §4 step 4.3, principles 8/9): each entry exactly as written, one command, through
/// <see cref="CommandPreparer"/> and the direct-spawn <see cref="ICommandRunner"/> (the Job Object runner on Windows),
/// never the PowerShell helper. Stops at the first entry that does not pass. Expected failures are results, never
/// exceptions. The worktree is the workspace root and the working directory.
/// </summary>
public sealed class ProofRunner : Runner.ITaskProof
{
    /// <summary>M2-06 review F-03: what replaces a text the redactor gave up on (fail closed, never the raw text).</summary>
    public const string Unredactable = "[withheld: this text could not be redacted in time]";

    private readonly ICommandRunner _runner;
    private readonly ProofOptions _options;

    public ProofRunner(ICommandRunner runner, ProofOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(runner);
        _runner = runner;
        _options = options ?? new ProofOptions();
    }

    /// <summary>DLV-031: SHA-256 of the proof list as a JSON array of the raw entries (framing keeps <c>["a b","c"]</c> apart from <c>["a","b c"]</c>).</summary>
    public static string HashProof(IReadOnlyList<string> proof)
    {
        ArgumentNullException.ThrowIfNull(proof);
        return AtomicFile.Hash(JsonSerializer.SerializeToUtf8Bytes(proof));
    }

    /// <param name="proof">The task's proof entries, as approved.</param>
    /// <param name="worktree">Absolute path of the task worktree; canonicalized here (links followed).</param>
    /// <param name="testedSha">The worktree HEAD the proof runs on (DLV-031).</param>
    /// <param name="rerunAvailable">DLV-037: the attempt has not spent its single flaky rerun yet.</param>
    /// <returns>The evidence; <c>empty_proof</c> for an empty list; <c>proof_cancelled</c> when <paramref name="ct"/> fired.</returns>
    public Task<Result<ProofEvidence, DeliveryError>> RunAsync(
        IReadOnlyList<string> proof, string worktree, string testedSha, bool rerunAvailable, CancellationToken ct) =>
        RunAsync(proof, worktree, testedSha, rerunAvailable, null, ct);

    /// <param name="progress">M3-03: each entry's start and finish, as codes (see <see cref="ProofEntryProgress"/>).</param>
    public async Task<Result<ProofEvidence, DeliveryError>> RunAsync(
        IReadOnlyList<string> proof, string worktree, string testedSha, bool rerunAvailable, Action<ProofEntryProgress>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(proof);
        ArgumentException.ThrowIfNullOrWhiteSpace(worktree);
        ArgumentException.ThrowIfNullOrWhiteSpace(testedSha);
        if (proof.Count == 0 || proof.Any(string.IsNullOrWhiteSpace))
        {
            return new DeliveryError(ProofCodes.EmptyProof, "the proof needs at least one command and no empty entries");
        }
        // LTP-040: arguments are compared to the root with every link followed, so the root must be canonical too.
        var canonical = PathSandbox.Canonicalize(Path.GetFullPath(worktree));
        if (!canonical.TryGetValue(out var root))
        {
            return new DeliveryError(ProofCodes.InvalidWorktree, canonical.Error);
        }
        var runs = new List<ProofEntryRun>();
        var warnings = new List<ProofWarning>();
        var status = ProofStatus.Passed;
        FailureSignature? failure = null;
        BlockInfo? problem = null;
        var rerunUsed = false;
        for (var i = 0; i < proof.Count && status is ProofStatus.Passed or ProofStatus.PassedFlaky; i++)
        {
            var prepared = Prepare(proof[i], root);
            if (!prepared.TryGetValue(out var spec))
            {
                problem = prepared.Error;
                status = problem.Code == ProofCodes.MissingProgram ? ProofStatus.MissingProgram : ProofStatus.Refused;
                progress?.Invoke(new(i, false, problem.Code, null));
                break;
            }
            progress?.Invoke(new(i, false, null, null));
            var first = await RunEntryAsync(spec, proof[i], i, isRerun: false, ct).ConfigureAwait(false);
            progress?.Invoke(Finished(i, false, first.Raw, ct));
            if (first.Raw.Termination == CommandTermination.Cancelled || ct.IsCancellationRequested)
            {
                return new DeliveryError(ProofCodes.Cancelled, "the proof run was cancelled");
            }
            runs.Add(first.Entry);
            if (first.Raw.Termination == CommandTermination.StartFailed)
            {
                // DLV-039: unspawnable is Environmental (on Windows the signal is the spawn failure, not 126/127).
                problem = Missing(Path.GetFileName(spec.Program), first.Raw.StartError ?? "the program could not be started");
                status = ProofStatus.MissingProgram;
                break;
            }
            var outcome = first;
            if (!Passed(first.Raw) && rerunAvailable && !rerunUsed && Rerunnable(first.Raw))
            {
                // DLV-037: one immediate rerun of the failed entry per attempt, recorded with both runs.
                rerunUsed = true;
                progress?.Invoke(new(i, true, null, null));
                outcome = await RunEntryAsync(spec, proof[i], i, isRerun: true, ct).ConfigureAwait(false);
                progress?.Invoke(Finished(i, true, outcome.Raw, ct));
                if (outcome.Raw.Termination == CommandTermination.Cancelled || ct.IsCancellationRequested)
                {
                    return new DeliveryError(ProofCodes.Cancelled, "the proof run was cancelled");
                }
                runs.Add(outcome.Entry);
                if (Passed(outcome.Raw))
                {
                    status = ProofStatus.PassedFlaky;
                    warnings.Add(new(ProofCodes.Flaky, i, FlakyDetail(first.Entry.Run)));
                }
            }
            if (!Passed(outcome.Raw))
            {
                status = ProofStatus.Failed;
                var timedOut = outcome.Raw.Termination == CommandTermination.TimedOut;
                failure = FailureSignature.From(outcome.Raw.ExitCode, timedOut, i, outcome.Entry.Run.OutputTail);
            }
            else if (outcome.Entry.SilentPass)
            {
                // DLV-040: a pass with no output of its own counts, but the reviewer sees it.
                warnings.Add(new(ProofCodes.SilentPass, i, $"`{outcome.Entry.Run.Command}` exited 0 with no output"));
            }
        }
        return new ProofEvidence
        {
            TestedSha = testedSha,
            ProofHash = HashProof(proof),
            Proof = proof.Select(Redact).ToList(),
            TestedAt = _options.Clock(),
            Status = status,
            Runs = runs,
            Warnings = warnings,
            Failure = failure,
            Problem = problem,
            RerunUsed = rerunUsed,
        };
    }

    /// <summary>
    /// The entry as one command: shell operators, hard denials, inline shell code and structural problems are refusals;
    /// an unresolvable program is <c>missing_program</c> (DLV-039). The checks run in this order so a resolver message
    /// is never parsed and a denied command is refused before its program is looked up.
    /// </summary>
    private Result<CommandSpec, BlockInfo> Prepare(string entry, string worktree)
    {
        var windows = OperatingSystem.IsWindows();
        var structural = ProofEntryCheck.Structural(entry, _options.Policy, windows);
        if (!structural.TryGetValue(out var tokens))
        {
            return Refuse(structural.Error.Code, structural.Error.Detail);
        }
        // PATH is the same in every entry's environment; only the temp folder differs, so a placeholder serves here.
        var env = Environment(Path.Combine(TempRoot, "km-proof"));
        var path = CommandEnvironment.Get(env, "PATH", windows);
        var pathExt = CommandEnvironment.Get(env, "PATHEXT", windows);
        if (!ProgramResolver.Resolve(tokens[0], path, pathExt, windows, _options.IsExecutable).IsSuccess)
        {
            return Result.Fail<CommandSpec, BlockInfo>(Missing(tokens[0], "not found in PATH or not executable"));
        }
        var prepared = CommandPreparer.Prepare(tokens, worktree, worktree, env, windows, _options.IsExecutable);
        if (!prepared.TryGetValue(out var command))
        {
            return Refuse(ProofCodes.InvalidEntry, prepared.Error);
        }
        if (command.OutsideRoot is { } outside)
        {
            return Refuse(ProofCodes.OutsideWorkspace, outside);
        }
        return new CommandSpec(command.Program, command.Arguments, worktree, env)
        {
            Timeout = _options.Timeout,
            Limits = _options.Limits,
            IsBatchFile = command.IsShellWrapper,
        };
    }

    private async Task<(ProofEntryRun Entry, CommandResult Raw)> RunEntryAsync(
        CommandSpec template, string entry, int index, bool isRerun, CancellationToken ct)
    {
        // A fresh temp folder per run (the /tmp lesson), removed afterwards whatever happened.
        var tempDir = Path.Combine(TempRoot, "km-proof-" + Guid.NewGuid().ToString("D"));
        try
        {
            Directory.CreateDirectory(tempDir);
            var spec = template with { Environment = Environment(tempDir) };
            var raw = await _runner.RunAsync(spec, ct).ConfigureAwait(false);
            // DLV-048 before DLV-032. The capture already cut each stream (LTP-061 head and tail): the line on each side of
            // that cut is dropped, since a secret split there no longer looks like one (M2-06 review F-02). What is left is
            // redacted whole and only then cut to the tail, so this second cut never splits a secret.
            var stdout = HeadTailBuffer.DropCutLines(raw.Stdout, raw.StdoutCut);
            var stderr = HeadTailBuffer.DropCutLines(raw.Stderr, raw.StderrCut);
            var combined = stderr.Length == 0 ? stdout : stdout.Length == 0 ? stderr : stdout + "\n" + stderr;
            var tail = TransportRedactor.Utf8Tail(Redact(combined), _options.TailBytes);
            var run = new ProofRun(Redact(entry), raw.ExitCode, raw.Termination == CommandTermination.TimedOut,
                (long)raw.Duration.TotalMilliseconds, tail);
            var silent = Passed(raw) && string.IsNullOrWhiteSpace(raw.Stdout) && string.IsNullOrWhiteSpace(raw.Stderr);
            return (new ProofEntryRun(index, run, isRerun, silent), raw);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var message = $"could not create the temp folder: {ex.Message}";
            var raw = CommandResult.StartFailure(message, template);
            return (new ProofEntryRun(index, new ProofRun(Redact(entry), null, false, 0, Redact(message)), isRerun, false), raw);
        }
        finally
        {
            DeleteTemp(tempDir);
        }
    }

    private string TempRoot => _options.TempRoot ?? Path.GetTempPath();

    private IReadOnlyDictionary<string, string> Environment(string tempDir) => CommandEnvironment.Build(
        _options.HostEnvironment ?? System.Environment.GetEnvironmentVariables(), tempDir, OperatingSystem.IsWindows(),
        _options.ExtraEnvironment, _options.ScrubVariables);

    private static bool Passed(CommandResult r) => r.Termination == CommandTermination.Exited && r.ExitCode == 0;

    /// <summary>M3-03: passed, failed, cancelled, or the termination as its code (timed_out, start_failed, memory_limit...).</summary>
    private static ProofEntryProgress Finished(int index, bool rerun, CommandResult r, CancellationToken ct) => new(index, rerun,
        ct.IsCancellationRequested ? "cancelled"
        : r.Termination == CommandTermination.Exited ? (r.ExitCode == 0 ? "passed" : "failed")
        : Events.DeliveryEventCodes.Of(r.Termination), r.ExitCode);

    /// <summary>DLV-037/DLV-039: a timeout, a kill by a cap or a start failure is never rerun as flaky.</summary>
    private static bool Rerunnable(CommandResult r) => r.Termination == CommandTermination.Exited;

    private static string FlakyDetail(ProofRun first)
    {
        var lines = first.OutputTail.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var exit = first.ExitCode?.ToString(CultureInfo.InvariantCulture) ?? "none";
        return $"`{first.Command}` failed (exit {exit}) and passed on its immediate rerun; first run ended with: "
            + string.Join(" | ", lines.TakeLast(5));
    }

    private Result<CommandSpec, BlockInfo> Refuse(string code, string detail) =>
        Result.Fail<CommandSpec, BlockInfo>(new BlockInfo(code, BlockClass.Quality, Redact(detail)));

    private BlockInfo Missing(string program, string detail) => new(
        ProofCodes.MissingProgram, BlockClass.Environmental, Redact($"program `{program}`: {detail}"));

    private string Redact(string text) => RedactOrWithhold(_options.Redact, text);

    /// <summary>
    /// DLV-048, fail closed (M2-06 review F-03): a redactor timeout withholds the text instead of throwing. Shared by
    /// every text the app sends to a model or stores (M2-09 review F-03).
    /// </summary>
    public static string RedactOrWithhold(Func<string, string> redact, string text)
    {
        ArgumentNullException.ThrowIfNull(redact);
        try
        {
            return redact(text);
        }
        catch (RegexMatchTimeoutException ex)
        {
            Trace.TraceWarning($"text of {text.Length} chars withheld: redaction timed out ({ex.Pattern.Length}-char pattern)");
            return Unredactable;
        }
    }

    private static void DeleteTemp(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"proof temp folder `{dir}` was not removed: {ex.Message}");
        }
    }
}
