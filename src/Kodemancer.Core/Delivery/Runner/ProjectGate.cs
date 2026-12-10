using Kodemancer.Core.Git;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Delivery.Runner;

/// <summary>Where an active spec stands, as a person reads it (<c>status</c> prints the name: <c>Blocked</c>, <c>NeedsYou</c>, ...).</summary>
public enum FeatureActivity
{
    /// <summary>A delivery run of it is live right now.</summary>
    Running,

    /// <summary>The spec is <c>BLOCKED</c>: a human answers with <c>unblock</c>.</summary>
    Blocked,

    /// <summary>A task waits for a human (<c>unblock</c>, <c>accept</c>, <c>approve</c> or host setup's <c>setup-done</c>).</summary>
    NeedsYou,

    /// <summary>Started, nothing waits on a human, no run is live: <c>deliver</c> resumes it.</summary>
    InProgress,
}

/// <summary>The spec that holds the project's single delivery slot, and where it stands.</summary>
public sealed record ActiveFeature(string SpecId, FeatureActivity Status);

/// <summary>
/// M2-29 (owner, mockup review): one feature delivers at a time per project. A spec is <b>active</b> when its state exists,
/// it is not <c>COMPLETED</c> and delivery has started (<see cref="SpecState.Delivering"/>, or for states written before
/// M2-29 a <c>BLOCKED</c> status or a task past <c>TODO</c>). RUNNING, <c>BLOCKED</c> and needs-you (host setup included)
/// are all active; there is no cancelled status, so only <c>COMPLETED</c> or a deleted state frees the slot. An approved spec
/// that never ran is queued, not active. Only <b>starting</b> a spec is refused while another is active: a spec that is
/// itself active is resumed and answered (<c>deliver</c>, <c>unblock</c>, <c>accept</c>, <c>setup-done</c>) whatever else is
/// active, so two specs active at once (states from before M2-29) never deadlock; each finishes, one run at a time.
/// Race safety: <c>state/project.runlock</c> (a <see cref="RunLock"/>: same dead-holder takeover and PID-reuse rules; not
/// <c>*.lock</c>, so M2-12's other-run check never sees it) is held for the whole run and taken before the spec lock, so of
/// two runs started at once exactly one checks and proceeds, and runs never overlap across specs.
/// </summary>
public static class ProjectGate
{
    public const string LockName = "project.runlock";

    /// <summary>
    /// Takes the project lock; refuses to start <paramref name="specId"/> while another spec is active, unless
    /// <paramref name="specId"/> is active itself (resuming is not starting). The caller disposes the lock after the run.
    /// </summary>
    internal static Result<RunLock, DeliveryError> Enter(DeliveryPaths paths, string specId, IProcessProbe probe)
    {
        var locked = RunLock.Acquire(Path.Combine(paths.StateDir, LockName), probe);
        if (!locked.TryGetValue(out var held))
            return locked.Error.Code == DeliveryCodes.LockHeld ? Busy(paths, specId, probe, locked.Error) : locked.Error;
        if (SelfActive(paths, specId))
            return held;
        var active = FindActive(paths, specId, probe);
        if (active.IsSuccess && active.Value is null)
            return held;
        held.Dispose();
        return active.IsSuccess ? Refusal(specId, active.Value!) : active.Error;
    }

    /// <summary>
    /// The spec other than <paramref name="except"/> that holds the project's slot (<see cref="HoldsSlot"/>: active and not parked),
    /// or null; an unreadable state fails closed (an error).
    /// </summary>
    public static Result<ActiveFeature?, DeliveryError> FindActive(DeliveryPaths paths, string? except = null, IProcessProbe? probe = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        try
        {
            var ids = Directory.Exists(paths.StateDir)
                ? Directory.EnumerateFiles(paths.StateDir, "*.json").Select(Path.GetFileNameWithoutExtension).OfType<string>()
                    .Where(id => DeliveryIds.IsValid(id) && !SameSpec(id, except)).Order(StringComparer.Ordinal).ToList()
                : [];
            var store = new StateStore(paths);
            foreach (var id in ids)
            {
                var loaded = store.Load(id);
                if (!loaded.TryGetValue(out var snapshot))
                    return new DeliveryError(loaded.Error.Code, $"the state of spec '{id}' cannot be read, so it may be active: {loaded.Error.Detail}");
                if (snapshot.State is { } s && HoldsSlot(s))
                    return new ActiveFeature(id, Activity(s, RunLock.IsLive(paths.LockFile(id), probe ?? new SystemProcessProbe())));
            }
            return Result.Ok<ActiveFeature?, DeliveryError>(null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new DeliveryError(DeliveryCodes.IoError, "the delivery states could not be listed: " + ex.Message);
        }
    }

    public static bool IsActive(SpecState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return state.Status != SpecStatus.Completed
            && (state.Delivering || state.Status == SpecStatus.Blocked || state.Tasks.Any(t => t.Status != DeliveryTaskStatus.Todo || t.Attempts > 0));
    }

    /// <summary>
    /// M3-24 (7): an active feature holds the project's slot for others unless an Autonomous run parked it in Needs you; a parked
    /// feature is still active for itself (answering it and resuming it pass <see cref="Enter"/>), but the queue goes on past it.
    /// </summary>
    public static bool HoldsSlot(SpecState state) => IsActive(state) && !IsParked(state);

    /// <summary>M3-24 (7): the last Autonomous run of the feature parked it; a new run of it clears the mark.</summary>
    public static bool IsParked(SpecState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return state.Parked is not null && state.Status != SpecStatus.Completed;
    }

    /// <summary>Spec ids name files, so they compare as paths do (case-insensitive on Windows), like M2-12's other-run check.</summary>
    internal static bool SameSpec(string a, string? b) => b is not null && string.Equals(a, b, GitNames.PathComparison);

    /// <summary>Whether the requester's own state is active; a missing or unreadable state is not (the other-spec check then runs, failing closed).</summary>
    private static bool SelfActive(DeliveryPaths paths, string specId) =>
        new StateStore(paths).Load(specId).TryGetValue(out var snapshot) && snapshot.State is { } s && IsActive(s);

    /// <summary>Where an active spec stands; <paramref name="running"/> is whether its run lock is live (M3-04 draws it on the board).</summary>
    public static FeatureActivity Activity(SpecState s, bool running) =>
        running ? FeatureActivity.Running
        : s.Status == SpecStatus.Blocked ? FeatureActivity.Blocked
        : s.Tasks.Any(t => t.Status == DeliveryTaskStatus.NeedsYou) ? FeatureActivity.NeedsYou
        : FeatureActivity.InProgress;

    /// <summary>
    /// The project lock is live. The same spec running keeps M2-01's plain <c>lock_held</c>. Another spec's live run refuses
    /// a start (<c>another_feature_active</c>) but only delays a resume (<c>lock_held</c>, run again). With no live spec lock,
    /// a run is between taking the project lock and its spec lock: <c>lock_held</c>, naming the project lock.
    /// </summary>
    private static DeliveryError Busy(DeliveryPaths paths, string specId, IProcessProbe probe, DeliveryError error)
    {
        try
        {
            if (RunLock.IsLive(paths.LockFile(specId), probe))
                return error; // the same spec runs: lock_held, as before M2-29
            var other = Directory.EnumerateFiles(paths.StateDir, "*.lock").Select(Path.GetFileNameWithoutExtension).OfType<string>()
                .Where(id => DeliveryIds.IsValid(id) && !SameSpec(id, specId)).Order(StringComparer.Ordinal)
                .FirstOrDefault(id => RunLock.IsLive(paths.LockFile(id), probe));
            if (other is null)
                return ProjectLockHeld();
            if (SelfActive(paths, specId))
                return new DeliveryError(DeliveryCodes.LockHeld, $"spec '{other}' is running and holds the project lock; one run at a time per project, "
                    + $"so run '{specId}' again when that run ends");
            return Refusal(specId, new ActiveFeature(other, FeatureActivity.Running));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ProjectLockHeld();
        }
    }

    private static DeliveryError ProjectLockHeld() =>
        new(DeliveryCodes.LockHeld, $"another delivery run holds the project lock ({LockName}; one run at a time per project), so run again when it ends");

    private static DeliveryError Refusal(string specId, ActiveFeature active)
    {
        var other = active.SpecId;
        var advice = active.Status switch
        {
            FeatureActivity.Blocked or FeatureActivity.NeedsYou =>
                $"answer it: `kodemancer status {other}` lists the waiting task and its options, then `kodemancer unblock {other} <task> --option <id>` "
                + $"(or `kodemancer setup-done {other} <task>` after host setup)",
            FeatureActivity.Running => $"wait for its run to end, then `kodemancer deliver {other}` resumes it if it is not COMPLETED",
            _ => $"resume it with `kodemancer deliver {other}`",
        };
        return new(RunnerCodes.AnotherFeatureActive, $"spec '{other}' is active ({Label(active.Status)}); one feature delivers at a time, "
            + $"so '{specId}' cannot start until '{other}' is COMPLETED; {advice}");
    }

    private static string Label(FeatureActivity status) => status switch
    {
        FeatureActivity.Running => "RUNNING",
        FeatureActivity.Blocked => "BLOCKED",
        FeatureActivity.NeedsYou => "NEEDS_YOU",
        _ => "IN_PROGRESS",
    };
}
