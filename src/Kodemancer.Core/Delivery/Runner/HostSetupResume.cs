using System.Collections;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Git;
using Kodemancer.Core.Git.Worktrees;
using Kodemancer.Core.Models;
using Kodemancer.Core.Permissions;
using Kodemancer.Core.Tools.Commands;

namespace Kodemancer.Core.Delivery.Runner;

/// <summary>The host's current persistent environment (the registry on Windows); null where there is none to read.</summary>
public interface IHostEnvironmentSource
{
    IReadOnlyDictionary<string, string>? Read();
}

/// <summary>
/// Decision Log M1 Q2, <c>kodemancer setup-done &lt;spec&gt; &lt;task&gt;</c>: a task waiting for host setup runs its verify
/// command non-elevated, through the proof path (same checks, redaction), with the environment refreshed from the host.
/// A pass resumes the same attempt (nothing counted: no attempt, cycle or review round); a failure keeps it waiting with
/// the redacted output. Under the run lock taken as the runner takes it (<see cref="ReconcileStep.Lock(GitRepository, WorktreeLayout, string, IProcessProbe, Action{string}?, List{DeliveryWarning})"/>:
/// a dead run's lock is taken over and its stale Git locks cleared), compare-before-write, like <see cref="DeliveryRunner.Unblock"/>.
/// <paramref name="events"/> (M3-03) hears the wait cleared or kept; a listener failure is only traced (no report here).
/// </summary>
public sealed class HostSetupResume(GitRepository main, WorktreeLayout layout, ICommandRunner runner, IHostEnvironmentSource host,
    ProofOptions? proof = null, IProcessProbe? probe = null, Events.IDeliveryEvents? events = null)
{
    public async Task<Result<TaskState, DeliveryError>> ResumeAsync(string specId, string taskId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(main.WorkingDirectory, nameof(main));
        var paths = new DeliveryPaths(main.WorkingDirectory);
        if (!DeliveryIds.IsValid(specId) || !File.Exists(paths.StateFile(specId)))
            return new DeliveryError(RunnerCodes.SpecNotFound, $"no delivery state for spec '{specId}'");
        var locked = ReconcileStep.Lock(main, layout, paths.LockFile(specId), probe ?? new SystemProcessProbe(), null, []);
        if (!locked.TryGetValue(out var runLock))
            return locked.Error;
        using (runLock)
        {
            var state = new RunState(new StateStore(paths), specId, new Events.EventGuard(events)); // M3-03: the wait cleared or kept
            if (state.Load() is { } broken)
                return broken;
            if (state.State.Tasks.All(t => t.TaskId != taskId))
                return new DeliveryError(RunnerCodes.TaskNotFound, $"spec '{specId}' has no task '{taskId}' in its state");
            var task = state.Task(taskId);
            if (task.Status != DeliveryTaskStatus.NeedsYou || task.HostSetup is not { } setup || task.NeedsYou is not [.., { Kind: NeedsYouKind.HostSetup }])
                return new DeliveryError(RunnerCodes.NotWaitingHostSetup, $"task '{taskId}' is {task.Status}, not waiting for host setup");
            if (setup.VerifyWithheld)
            {
                // M2-15 review F-03: the stored text is the redacted one, not the command; never run it.
                return new DeliveryError(RunnerCodes.HostSetupVerifyWithheld, $"the verify command of task '{taskId}' held a secret, so it was "
                    + "not stored and cannot be run; reopen the task with `unblock` (retry or revise_task)");
            }
            var options = (proof ?? new ProofOptions()) with { HostEnvironment = Refreshed(host.Read()), TailBytes = 4096 };
            var worktree = layout.TaskPath(specId, taskId);
            var dir = Directory.Exists(worktree) ? worktree : layout.RepoRoot;
            var run = await new ProofRunner(runner, options).RunAsync([setup.VerifyCommand], dir, "host-setup-verify", false, ct).ConfigureAwait(false);
            if (!run.IsSuccess && run.Error.Code == ProofCodes.Cancelled)
                return run.Error;
            if (run.TryGetValue(out var evidence) && evidence.Status == ProofStatus.Passed)
            {
                // Q2: the same attempt resumes where it parked; only the wait is lifted.
                var resumed = task with { Status = task.ResumeStatus ?? DeliveryTaskStatus.InProgress, ResumeStatus = null, HostSetup = null };
                return state.Save(resumed) is { } notSaved ? notSaved : resumed;
            }
            var detail = !run.IsSuccess ? run.Error.Detail
                : evidence!.Problem is { } problem ? $"{problem.Code}: {problem.Detail}"
                : evidence.Runs.Count > 0 ? evidence.Runs[^1].Run.OutputTail : "the verify command did not pass";
            var failed = new DeliveryError(RunnerCodes.HostSetupVerifyFailed, $"`{setup.VerifyCommand}` did not pass: {detail}"
                + " (if the verify command itself is wrong, reopen the task with `unblock`)");
            var waiting = task with { NeedsYou = [.. task.NeedsYou, new NeedsYouRecord(NeedsYouKind.HostSetup, $"{failed.Code}: {detail}", DateTimeOffset.UtcNow)] };
            return state.Save(waiting) ?? failed;
        }
    }

    /// <summary>
    /// M2-15 review F-04: variables of the logon session, not of the persistent environment. The machine key holds
    /// <c>USERNAME=SYSTEM</c> and the native <c>PROCESSOR_ARCHITECTURE</c> (an emulated process sees another one), so
    /// the process keeps its own values for these whatever the host reads.
    /// </summary>
    public static readonly IReadOnlySet<string> SessionVariables = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "USERNAME", "USERDOMAIN", "USERPROFILE", "COMPUTERNAME", "PROCESSOR_ARCHITECTURE",
    };

    /// <summary>
    /// M2-15 review F-03: the request as stored and shown, every text redacted (DLV-048, fail closed). When that changed
    /// the verify command, it is marked <see cref="HostSetupRequest.VerifyWithheld"/> and never run.
    /// </summary>
    public static HostSetupRequest Redacted(HostSetupRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var verify = Redact(request.VerifyCommand);
        return request with
        {
            What = Redact(request.What),
            Why = Redact(request.Why),
            Origin = Redact(request.Origin),
            Commands = [.. request.Commands.Select(Redact)],
            VerifyCommand = verify,
            VerifyWithheld = request.VerifyWithheld || !string.Equals(verify, request.VerifyCommand, StringComparison.Ordinal),
        };
    }

    /// <summary>The process environment with the host's persistent values laid over it (process-only and session variables kept).</summary>
    public static IDictionary Refreshed(IReadOnlyDictionary<string, string>? fromHost)
    {
        var env = new Dictionary<string, string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (DictionaryEntry e in Environment.GetEnvironmentVariables())
            env[(string)e.Key] = e.Value as string ?? "";
        foreach (var (name, value) in Persistent(fromHost))
            env[name] = value;
        return env;
    }

    /// <summary>Lays the host's persistent values over this process's environment, for the commands a resumed run starts.</summary>
    public static void ApplyToProcess(IHostEnvironmentSource host)
    {
        ArgumentNullException.ThrowIfNull(host);
        foreach (var (name, value) in Persistent(host.Read()))
            Environment.SetEnvironmentVariable(name, value);
    }

    /// <summary>The host's values without the <see cref="SessionVariables"/> (F-04). Pure.</summary>
    public static IEnumerable<KeyValuePair<string, string>> Persistent(IReadOnlyDictionary<string, string>? fromHost) =>
        (fromHost ?? new Dictionary<string, string>()).Where(v => !SessionVariables.Contains(v.Key));

    private static string Redact(string text) => ProofRunner.RedactOrWithhold(SecretRedactor.Redact, text);
}
