using System.Text;
using System.Text.Json;
using Kodemancer.Core.Agents;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Models;

namespace Kodemancer.Hosting.Delivery;

/// <summary>The persisted queue order; <see cref="Problem"/> is set when the file could not be read (the order then falls back to spec order).</summary>
public sealed record QueueRead(IReadOnlyList<string> Order, DeliveryError? Problem);

/// <summary>Stable codes of the queue.</summary>
public static class QueueCodes
{
    /// <summary><c>project.queue.json</c> is unreadable or not the expected shape; the queue falls back to spec order and the next save rewrites it.</summary>
    public const string QueueUnreadable = "queue_unreadable";

    /// <summary>Move up named a spec that is not in the queue (an idea, a completed feature, an unknown id).</summary>
    public const string NotInQueue = "not_in_queue";
}

/// <summary>
/// M3-08: the order of the features waiting their turn, persisted in <c>.kodemancer/state/project.queue.json</c> (git-ignored like
/// all state). The file only orders: membership comes from the spec folders on disk, so a reconcile drops ids that are no
/// longer queued and appends new ones in spec order. Writes are atomic (temp + rename); a missing or corrupt file is spec order.
/// </summary>
public static class QueueOrder
{
    private sealed record QueueFile(int Version, IReadOnlyList<string> Order);

    public static string FilePath(DeliveryPaths paths) => paths.QueueFile;

    /// <summary>The persisted order as written (not reconciled). Missing is empty; corrupt is empty with <see cref="QueueCodes.QueueUnreadable"/>.</summary>
    public static QueueRead Load(DeliveryPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var read = AtomicFile.Read(FilePath(paths));
        if (!read.TryGetValue(out var file))
            return new QueueRead([], read.Error);
        if (!file.Exists)
            return new QueueRead([], null);
        try
        {
            var parsed = JsonSerializer.Deserialize<QueueFile>(file.Bytes, Json);
            if (parsed?.Order is { } order && order.All(id => id is not null && DeliveryIds.IsValid(id)))
                return new QueueRead(order.Distinct(StringComparer.Ordinal).ToList(), null);
        }
        catch (JsonException)
        {
            // falls through to the coded result below
        }
        return new QueueRead([], new DeliveryError(QueueCodes.QueueUnreadable, $"{FilePath(paths)} is not a queue file; spec order is used"));
    }

    public static DeliveryError? Save(DeliveryPaths paths, IReadOnlyList<string> order)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new QueueFile(1, order), Json);
        var current = AtomicFile.Read(FilePath(paths));
        if (!current.TryGetValue(out var snapshot))
            return current.Error;
        var written = AtomicFile.Write(FilePath(paths), bytes, snapshot.Hash);
        return written.IsSuccess ? null : written.Error;
    }

    /// <summary>The persisted ids still in <paramref name="members"/>, in their order, then the new members in the order given.</summary>
    public static IReadOnlyList<string> Reconcile(IReadOnlyList<string> persisted, IEnumerable<string> members)
    {
        var current = members.ToList();
        var set = current.ToHashSet(StringComparer.Ordinal);
        var kept = persisted.Where(set.Contains).ToList();
        var seen = kept.ToHashSet(StringComparer.Ordinal);
        return [.. kept, .. current.Where(seen.Add)];
    }

    /// <summary>Every feature in the queue, in spec order: spec folders and planner progress that are not ideas and not completed.</summary>
    public static Result<IReadOnlyList<string>, DeliveryError> Members(DeliveryPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        try
        {
            var specsDir = Path.Combine(paths.Root, "specs");
            var folders = Directory.Exists(specsDir) ? Directory.EnumerateDirectories(specsDir).Select(Path.GetFileName) : [];
            var planners = Directory.Exists(paths.StateDir)
                ? Directory.EnumerateFiles(paths.StateDir, "*.planner.json").Select(f => Path.GetFileName(f)[..^".planner.json".Length])
                : [];
            var ids = folders.Concat(planners).OfType<string>().Where(DeliveryIds.IsValid).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
            var store = new StateStore(paths);
            return ids.Where(id => !IsIdea(paths, id) && !(store.Load(id).TryGetValue(out var s) && s.State is { Status: SpecStatus.Completed })).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new DeliveryError(DeliveryCodes.IoError, ex.Message);
        }
    }

    /// <summary>The queue in its persisted order, reconciled with the disk (nothing written).</summary>
    public static Result<QueueRead, DeliveryError> Order(DeliveryPaths paths)
    {
        var members = Members(paths);
        if (!members.TryGetValue(out var ids))
            return members.Error;
        var read = Load(paths);
        return read with { Order = Reconcile(read.Order, ids) };
    }

    /// <summary>Move up: swaps <paramref name="specId"/> with the feature before it and saves; the first stays first. Returns the new order.</summary>
    public static Result<IReadOnlyList<string>, DeliveryError> MoveUp(DeliveryPaths paths, string specId)
    {
        var ordered = Order(paths);
        if (!ordered.TryGetValue(out var read))
            return ordered.Error;
        var order = read.Order.ToList();
        var at = order.IndexOf(specId);
        if (at < 0)
            return new DeliveryError(QueueCodes.NotInQueue, $"spec '{specId}' is not in the queue");
        if (at > 0)
            (order[at - 1], order[at]) = (order[at], order[at - 1]);
        return Save(paths, order) is { } error ? error : order;
    }

    /// <summary>
    /// The feature that starts by itself next, or null. Any active feature (running, BLOCKED or waiting for the human) holds
    /// the queue (owner decision, 2026-12-10), except one an Autonomous run parked (M3-24 (7)); otherwise the first approved
    /// feature in queue order that is not completed and not parked. M3-24 UI part B (owner, gap3 recommendation 7): a parked
    /// feature the human has answered (<see cref="Answered"/>) goes first, "Limit raised · goes on next"; it waited for the
    /// active one, so it starts once that one is delivered or parked.
    /// </summary>
    /// <param name="runCap">The run's own spending cap for a feature (the session's settings, not on disk); null for none.</param>
    public static Result<string?, DeliveryError> NextApproved(DeliveryPaths paths, IProcessProbe? probe = null, Func<string, decimal?>? runCap = null)
    {
        var active = ProjectGate.FindActive(paths, null, probe);
        if (!active.TryGetValue(out var found))
            return active.Error;
        if (found is not null)
            return Result.Ok<string?, DeliveryError>(null);
        var ordered = Order(paths);
        if (!ordered.TryGetValue(out var read))
            return ordered.Error;
        var store = new StateStore(paths);
        string? first = null, answered = null;
        foreach (var id in read.Order)
        {
            if (!store.Load(id).TryGetValue(out var s) || s.State is not { Approval: not null, Status: not SpecStatus.Completed } st)
                continue;
            // M3-24 (7): a feature an Autonomous run parked waits in Needs you; the queue goes on past it, until it is answered.
            if (!ProjectGate.IsParked(st))
                first ??= id;
            else if (answered is null && Answered(paths, st, runCap?.Invoke(id)))
                answered = id;
        }
        return Result.Ok<string?, DeliveryError>(answered ?? first);
    }

    /// <summary>
    /// M3-24 UI part B (review F-01): a parked feature the human has really answered, so it goes on next. Nothing may still
    /// wait (no task NEEDS_YOU or BLOCKED, no proposed final fix), and there must be positive evidence of the answer:
    /// <list type="bullet">
    /// <item>A <c>spec_budget</c> park: the limit its next run will use (<see cref="AutonomyConsents.EffectiveCap"/> of
    /// <paramref name="runCap"/> and the consent that covers the feature) is no longer reached by what it spent (the engine's own
    /// <see cref="SpendCaps.Reached"/>). This covers the final verification's budget stop, which leaves no task waiting:
    /// without this check the feature would be "answered" at once and run again and again. An unreadable spend log is not
    /// answered (fail closed).</item>
    /// <item>Any other park: it named a task, and that task no longer waits. A park with no task is never answered by
    /// inference; its next run starts by hand.</item>
    /// </list>
    /// The park mark itself clears when its next run starts, and a new park needs a new answer, so a run of an answered
    /// feature can never be chosen again without one.
    /// </summary>
    /// <param name="runCap">The run's own cap for this feature (a run setting, not on disk); null for none.</param>
    public static bool Answered(DeliveryPaths paths, SpecState state, decimal? runCap = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(state);
        if (state.Parked is not { } park || !ProjectGate.IsParked(state)
            || state.Tasks.Any(t => t.Status is DeliveryTaskStatus.NeedsYou or DeliveryTaskStatus.Blocked)
            || state.Final?.Status == FinalVerificationStatus.FixProposed)
            return false;
        if (park.Code == RunnerCodes.SpecBudget)
            return LimitAllows(paths, state.SpecId, runCap);
        return park.TaskId is { } task && state.Tasks.Any(t => string.Equals(t.TaskId, task, StringComparison.Ordinal));
    }

    /// <summary>
    /// Whether the feature's next run would start under its limit: none set, or above what it spent. The consent read is the
    /// one covering the feature (its own, else the project's), as <c>DeliveryService.Allowed</c> reads it; an unreadable file fails closed.
    /// </summary>
    private static bool LimitAllows(DeliveryPaths paths, string specId, decimal? runCap)
    {
        if (!AutonomyConsents.For(paths, specId).TryGetValue(out var consent))
            return false; // an unreadable consent file: not answered (fail closed)
        if (AutonomyConsents.EffectiveCap(runCap, consent) is not { } cap)
            return true;
        return SpendLog.Read(paths.SpendFile(specId)).TryGetValue(out var spent) && !SpendCaps.Reached(new RunBudget(MaxUsd: cap), spent.Spec);
    }

    private static bool IsIdea(DeliveryPaths paths, string id)
    {
        var file = paths.SpecFile(id);
        return File.Exists(file) && SpecHeader.Parse(Encoding.UTF8.GetString(File.ReadAllBytes(file))).TryGetValue(out var h) && h.IsIdea;
    }

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, WriteIndented = true };
}
