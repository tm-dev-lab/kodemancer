using System.Text;
using System.Text.Json;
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
    /// feature in queue order that is not completed and not parked.
    /// </summary>
    public static Result<string?, DeliveryError> NextApproved(DeliveryPaths paths, IProcessProbe? probe = null)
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
        foreach (var id in read.Order)
        {
            // M3-24 (7): a feature an Autonomous run parked waits in Needs you; the queue goes on past it.
            if (store.Load(id).TryGetValue(out var s) && s.State is { Approval: not null, Status: not SpecStatus.Completed } st && !ProjectGate.IsParked(st))
                return id;
        }
        return Result.Ok<string?, DeliveryError>(null);
    }

    private static bool IsIdea(DeliveryPaths paths, string id)
    {
        var file = paths.SpecFile(id);
        return File.Exists(file) && SpecHeader.Parse(Encoding.UTF8.GetString(File.ReadAllBytes(file))).TryGetValue(out var h) && h.IsIdea;
    }

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, WriteIndented = true };
}
