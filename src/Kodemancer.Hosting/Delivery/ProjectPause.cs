using System.Text.Json;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Autonomy;
using Kodemancer.Core.Models;

namespace Kodemancer.Hosting.Delivery;

/// <summary>
/// M3-24 (9): the one Pause for everything (convention check, 2026-12-10). While <c>.kodemancer/state/project.pause.json</c> exists no
/// delivery of the project starts or resumes, in any mode and from the app or the CLI (<see cref="DeliveryService.Prepare(HostContext, string, DeliverySettings, string?, Func{Core.Catalog.ModelCatalog}, DeliveryListeners?)"/>
/// refuses with <see cref="AutonomyCodes.Paused"/>); the app also stops its live run at the next safe point. Resume removes it.
/// </summary>
public static class ProjectPause
{
    public const string FileName = "project.pause.json";

    private sealed record PauseFile(int Version, DateTimeOffset PausedAt);

    public static string FilePath(DeliveryPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return Path.Combine(paths.StateDir, FileName);
    }

    /// <summary>When the project was paused; null when it is not. An unreadable file counts as paused (fail closed).</summary>
    public static DateTimeOffset? PausedAt(DeliveryPaths paths)
    {
        var read = AtomicFile.Read(FilePath(paths));
        if (!read.TryGetValue(out var file))
            return DateTimeOffset.MinValue;
        if (!file.Exists)
            return null;
        try
        {
            return JsonSerializer.Deserialize<PauseFile>(file.Bytes, Json)?.PausedAt ?? DateTimeOffset.MinValue;
        }
        catch (JsonException)
        {
            return DateTimeOffset.MinValue; // a damaged file still pauses: only Resume lifts it
        }
    }

    public static bool IsPaused(DeliveryPaths paths) => PausedAt(paths) is not null;

    /// <summary>Pauses the project; pausing a paused project keeps the first time.</summary>
    public static DeliveryError? Pause(DeliveryPaths paths, DateTimeOffset now)
    {
        if (IsPaused(paths))
            return null;
        try
        {
            Directory.CreateDirectory(paths.StateDir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new DeliveryError(DeliveryCodes.IoError, ex.Message);
        }
        var written = AtomicFile.Write(FilePath(paths), JsonSerializer.SerializeToUtf8Bytes(new PauseFile(1, now), Json), null);
        return written.IsSuccess ? null : written.Error;
    }

    /// <summary>Lifts the pause; resuming a project that is not paused does nothing.</summary>
    public static DeliveryError? Resume(DeliveryPaths paths)
    {
        try
        {
            File.Delete(FilePath(paths));
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new DeliveryError(DeliveryCodes.IoError, ex.Message);
        }
    }

    /// <summary>The coded refusal of a start while paused.</summary>
    public static Result<bool, DeliveryError> CheckNotPaused(DeliveryPaths paths) =>
        IsPaused(paths) ? new DeliveryError(AutonomyCodes.Paused, "the project is paused; resume it to let features run") : true;

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, WriteIndented = true };
}
