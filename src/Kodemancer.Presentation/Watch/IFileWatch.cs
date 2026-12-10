using Kodemancer.Core.Models;

namespace Kodemancer.Presentation.Watch;

/// <summary>A change under a watched folder: the full path, or <see cref="Overflow"/> when the source lost events (reload everything).</summary>
public sealed record FileChange(string? Path, bool Overflow = false);

/// <summary>
/// M3-04 seam: change notifications under a folder, recursive. The real one is <see cref="FileSystemFileWatch"/>; tests use a
/// fake that raises changes by hand, so the board's reload is deterministic. The callback may run on any thread.
/// </summary>
public interface IFileWatch
{
    /// <summary>Starts watching <paramref name="folder"/>; dispose the result to stop. A missing folder is <c>watch_failed</c>.</summary>
    Result<IDisposable, PresentationError> Watch(string folder, Action<FileChange> changed);
}

/// <summary>
/// <see cref="FileSystemWatcher"/>, recursive. Atomic saves (temp file then replace) arrive as renames, so renames count;
/// a lost-events error (internal buffer overflow) is reported as <see cref="FileChange.Overflow"/> for a full reload.
/// </summary>
public sealed class FileSystemFileWatch : IFileWatch
{
    public Result<IDisposable, PresentationError> Watch(string folder, Action<FileChange> changed)
    {
        ArgumentNullException.ThrowIfNull(changed);
        if (!Directory.Exists(folder))
            return new PresentationError(PresentationCodes.WatchFailed, $"{folder} does not exist");
        FileSystemWatcher? watcher = null;
        try
        {
            watcher = new FileSystemWatcher(folder)
            {
                IncludeSubdirectories = true,
                InternalBufferSize = 64 * 1024,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
            };
            watcher.Changed += (_, e) => changed(new FileChange(e.FullPath));
            watcher.Created += (_, e) => changed(new FileChange(e.FullPath));
            watcher.Deleted += (_, e) => changed(new FileChange(e.FullPath));
            watcher.Renamed += (_, e) => changed(new FileChange(e.FullPath));
            watcher.Error += (_, _) => changed(new FileChange(null, Overflow: true));
            watcher.EnableRaisingEvents = true;
            return Result.Ok<IDisposable, PresentationError>(watcher);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or PlatformNotSupportedException)
        {
            watcher?.Dispose();
            return new PresentationError(PresentationCodes.WatchFailed, ex.Message);
        }
    }
}
