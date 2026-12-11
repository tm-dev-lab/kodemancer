using Kodemancer.Core.Models;
using Kodemancer.Presentation.Board;

namespace Kodemancer.Presentation.Watch;

/// <summary>
/// What the Board binds to. <see cref="Snapshot"/> is the last good read, kept while <see cref="Error"/> shows why the latest
/// read failed (premium bar 3: the coded error state, never a crash); <see cref="WatchError"/> set means the board is not live.
/// </summary>
public sealed record BoardState(ProjectSnapshot? Snapshot, PresentationError? Error, PresentationError? WatchError, int Version);

/// <summary>
/// M3-04: the board's live source. Reads once on <see cref="Start"/>, then rereads after a quiet period (debounce) when a
/// file that changes the board moves: anything under <c>.kodemancer/</c> except <c>logs/</c>, and Git's HEAD and refs (an
/// integration commit, a branch switch). A burst of writes (a state save, a spend line, a lock) is one reload. Every change
/// is raised through <see cref="Changed"/> on the timer's thread; the app marshals it to the UI (M3-07's dispatcher).
/// </summary>
public sealed class BoardFeed : IDisposable
{
    public static readonly TimeSpan DefaultDebounce = TimeSpan.FromMilliseconds(250);

    private readonly string _root;
    private readonly Func<Result<ProjectSnapshot, PresentationError>> _load;
    private readonly IFileWatch _watch;
    private readonly TimeProvider _time;
    private readonly TimeSpan _debounce;
    private readonly Lock _gate = new();

    /// <summary>Held while <see cref="Changed"/> runs; <see cref="Dispose"/> takes it once, so no change is raised after it returns.</summary>
    private readonly Lock _raise = new();
    private IDisposable? _subscription;
    private ITimer? _timer;
    private bool _disposed;

    public BoardFeed(string repoRoot, Func<Result<ProjectSnapshot, PresentationError>> load, IFileWatch watch, TimeProvider time, TimeSpan? debounce = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(repoRoot);
        _root = Path.GetFullPath(repoRoot);
        _load = load ?? throw new ArgumentNullException(nameof(load));
        _watch = watch ?? throw new ArgumentNullException(nameof(watch));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _debounce = debounce ?? DefaultDebounce;
        Current = new BoardState(null, null, null, 0);
    }

    /// <summary>A feed over <see cref="ProjectSnapshotReader"/> and the real file system.</summary>
    public static BoardFeed ForProject(string repoRoot, SnapshotOptions options) =>
        new(repoRoot, () => ProjectSnapshotReader.Read(repoRoot, options), new FileSystemFileWatch(), TimeProvider.System);

    public BoardState Current { get; private set; }

    public event Action<BoardState>? Changed;

    /// <summary>Reads the board and starts watching; a watch that cannot start leaves a readable, not live, board.</summary>
    public BoardState Start()
    {
        var watched = _watch.Watch(_root, OnChange);
        lock (_gate)
        {
            _subscription = watched.IsSuccess ? watched.Value : null;
            Current = Current with { WatchError = watched.IsSuccess ? null : watched.Error };
        }
        return Reload();
    }

    /// <summary>Rereads now (also the timer's action); never throws: a failed read becomes <see cref="BoardState.Error"/>.</summary>
    public BoardState Reload()
    {
        BoardState next;
        lock (_gate)
        {
            if (_disposed)
                return Current;
            Result<ProjectSnapshot, PresentationError> read;
            try
            {
                read = _load();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Not swallowed: the error state names it and the last good snapshot stays on screen.
                read = new PresentationError(PresentationCodes.ReloadFailed, $"{ex.GetType().Name}: {ex.Message}");
            }
            next = read.IsSuccess
                ? Current with { Snapshot = read.Value, Error = null, Version = Current.Version + 1 }
                : Current with { Error = read.Error, Version = Current.Version + 1 };
            Current = next;
        }
        Raise(next);
        return next;
    }

    /// <summary>Whether a change under the project folder can move the board.</summary>
    public static bool IsRelevant(string root, FileChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (change.Overflow)
            return true;
        if (change.Path is null)
            return false;
        var rel = Path.GetRelativePath(root, change.Path).Replace('\\', '/');
        return (rel.StartsWith(".kodemancer/", StringComparison.Ordinal) && !rel.StartsWith(".kodemancer/logs/", StringComparison.Ordinal))
            || rel is ".git/HEAD" or ".git/packed-refs" || rel.StartsWith(".git/refs/", StringComparison.Ordinal);
    }

    private void OnChange(FileChange change)
    {
        if (!IsRelevant(_root, change))
            return;
        lock (_gate)
        {
            if (_disposed)
                return;
            // Debounce: each relevant change pushes the reload back by the quiet period.
            _timer ??= _time.CreateTimer(_ => Reload(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _timer.Change(_debounce, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>
    /// Raises outside the read's lock (a handler may read <see cref="Current"/>), but never after <see cref="Dispose"/>: a timer
    /// callback already past its check would otherwise post to a UI that is gone (CI M3-16: a test's disposed dispatcher).
    /// </summary>
    private void Raise(BoardState next)
    {
        lock (_raise)
        {
            if (Volatile.Read(ref _disposed))
                return;
            Changed?.Invoke(next);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            Volatile.Write(ref _disposed, true);
            _subscription?.Dispose();
            _timer?.Dispose();
        }
        lock (_raise)
        {
            // Waits for a raise in flight (on another thread; the same thread re-enters): after this, nothing is raised.
        }
    }
}
