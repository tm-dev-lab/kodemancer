using Kodemancer.Core.Models;

namespace Kodemancer.Core.Delivery;

/// <summary>A state read: the state (null when no file exists yet) and the hash the next save must expect.</summary>
public sealed record StateSnapshot(SpecState? State, string? Hash);

/// <summary>
/// Reads and writes <c>.kodemancer/state/&lt;spec&gt;.json</c> atomically with compare-before-write (DLV-005/006):
/// every save passes the hash from the last load or save, and a file changed underneath is <c>external_edit</c>.
/// </summary>
public sealed class StateStore(DeliveryPaths paths)
{
    public Result<StateSnapshot, DeliveryError> Load(string specId)
    {
        var read = AtomicFile.Read(paths.StateFile(specId));
        if (!read.TryGetValue(out var file))
        {
            return read.Error;
        }
        if (!file.Exists)
        {
            return new StateSnapshot(null, null);
        }
        var state = DeliveryJson.Deserialize<SpecState>(file.Bytes);
        if (!state.TryGetValue(out var value))
        {
            return state.Error;
        }
        return Validate(value, specId) is { } problem
            ? new DeliveryError(DeliveryCodes.InvalidState, problem)
            : new StateSnapshot(value, file.Hash);
    }

    /// <summary>What makes a parsed state unusable downstream (ids reach paths and branch names, DLV-007), or null.</summary>
    private static string? Validate(SpecState state, string specId)
    {
        if (state.Version != SpecState.CurrentVersion)
        {
            return $"state version {state.Version} is not supported (expected {SpecState.CurrentVersion})";
        }
        if (!DeliveryIds.IsValid(state.SpecId) || state.SpecId != specId)
        {
            return $"state file names spec '{state.SpecId}', expected '{specId}'";
        }
        if (state.Tasks is null || state.Tasks.Any(t => t is null))
        {
            return "the task list is missing or has an empty entry";
        }
        if (state.Tasks.FirstOrDefault(t => !DeliveryIds.IsValid(t.TaskId)) is { } bad)
        {
            return $"task id '{bad.TaskId}' is not valid (DLV-007)";
        }
        if (state.Tasks.FirstOrDefault(t => t.Attempts < 0 || t.TestCycles < 0 || t.Interruptions < 0 || t.ReviewRetries < 0
            || t.Contested is null || t.RejectedShas is null || t.Findings is null || t.AttemptLog is null || t.NeedsYou is null) is { } broken)
        {
            return $"task '{broken.TaskId}' has a negative counter or a missing list";
        }
        var duplicate = state.Tasks.GroupBy(t => t.TaskId, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        return duplicate is null ? null : $"task id '{duplicate.Key}' appears more than once";
    }

    /// <summary>Saves the state if the file still has <paramref name="expectedHash"/>; returns the new snapshot.</summary>
    public Result<StateSnapshot, DeliveryError> Save(SpecState state, string? expectedHash)
    {
        ArgumentNullException.ThrowIfNull(state);
        var written = AtomicFile.Write(paths.StateFile(state.SpecId), DeliveryJson.Serialize(state), expectedHash);
        return written.Map(hash => new StateSnapshot(state, hash));
    }
}
