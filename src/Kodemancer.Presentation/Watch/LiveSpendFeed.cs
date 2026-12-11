using Kodemancer.Core.Delivery;
using Kodemancer.Core.Models;
using Kodemancer.Presentation.Board;

namespace Kodemancer.Presentation.Watch;

/// <summary>
/// M3-09: the live spend of one feature. <see cref="Summary"/> is the last good read of the tail since the feature was followed
/// (null before one succeeded: the shell then draws the full read's figures); <see cref="Error"/> says why the latest read
/// failed. With an error, the summary is the last good one, possibly older than the Board's next full read.
/// </summary>
public sealed record LiveSpend(string SpecId, SpendSummary? Summary, IReadOnlyList<UnpricedModel> Unpriced, PresentationError? Error, int Version);

/// <summary>
/// M3-09: the title bar's and the lane's spend within one second of a model call, without the Board's full reread (which
/// walks Git per task). It tails the active feature's <c>spend.jsonl</c> (<see cref="SpendTail"/>) and rereads its price
/// records. Two triggers, one source: a hosted run's <c>SpendAppended</c> (raised after the line is durable) and each Board
/// snapshot read at once through <see cref="Poke"/>; a change of the file (the command line's run, or anything else) reads
/// after a short quiet period that never waits past <see cref="MaxWait"/>, so a steady stream of writes cannot starve it.
/// The event's own amounts are never added: the file is the one source, so a line is counted once whichever trigger read it.
/// Reads run one at a time on <see cref="Background"/> (the thread pool), never on the caller's thread and never under the
/// feed's lock (a contended file is retried with sleeps); pokes during a read are folded into one more read. A failed read
/// is read again after <see cref="RetryAfter"/>. <see cref="Changed"/> is raised on the reading thread; the shell marshals it.
/// </summary>
public sealed class LiveSpendFeed : IDisposable
{
    public static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(100);
    public static readonly TimeSpan MaxWait = TimeSpan.FromMilliseconds(500);
    public static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(1);

    private readonly string _root;
    private readonly DeliveryPaths _paths;
    private readonly IFileWatch _watch;
    private readonly TimeProvider _time;
    private readonly Lock _gate = new();
    private readonly Lock _raise = new();
    private IDisposable? _subscription;
    private ITimer? _timer;
    private ITimer? _retry;
    private DateTimeOffset? _firstPending;
    private SpendTail? _tail;
    private string? _specId;
    private int _version;
    private bool _reading;
    private bool _dirty;
    private bool _disposed;

    public LiveSpendFeed(string repoRoot, IFileWatch watch, TimeProvider time)
    {
        ArgumentException.ThrowIfNullOrEmpty(repoRoot);
        _root = Path.GetFullPath(repoRoot);
        _paths = new DeliveryPaths(_root);
        _watch = watch ?? throw new ArgumentNullException(nameof(watch));
        _time = time ?? throw new ArgumentNullException(nameof(time));
    }

    /// <summary>Where reads run: the thread pool. Tests may run them inline, or queue them to run on their own thread.</summary>
    public Action<Action> Background { get; init; } = work => ThreadPool.UnsafeQueueUserWorkItem(_ => work(), null);

    /// <summary>The tail of a spend log path (test seam: a tail whose reads fail).</summary>
    public Func<string, SpendTail> Tails { get; init; } = path => new SpendTail(path);

    /// <summary>The last read; null before the first, or with no feature followed.</summary>
    public LiveSpend? Current { get; private set; }

    public event Action<LiveSpend>? Changed;

    /// <summary>Starts watching the project (call it off the UI thread); a watch that cannot start leaves the pokes.</summary>
    public Result<bool, PresentationError> Start()
    {
        var watched = _watch.Watch(_root, OnChange);
        lock (_gate)
        {
            if (_disposed)
            {
                if (watched.IsSuccess)
                    watched.Value.Dispose();
                return true;
            }
            _subscription = watched.IsSuccess ? watched.Value : null;
        }
        return watched.IsSuccess ? true : watched.Error;
    }

    /// <summary>Follows the active feature (null: none); a new feature starts a fresh tail and is read at once.</summary>
    public void Follow(string? specId)
    {
        lock (_gate)
        {
            if (_disposed || string.Equals(specId, _specId, StringComparison.Ordinal))
                return;
            _specId = specId;
            _tail = specId is null ? null : Tails(_paths.SpendFile(specId));
            _retry?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            Current = null;
        }
        Poke();
    }

    /// <summary>Read now (a hosted model call, a Board snapshot, the timer): the read runs on <see cref="Background"/>.</summary>
    public void Poke()
    {
        lock (_gate)
        {
            if (_disposed || _tail is null)
                return;
            _firstPending = null;
            _timer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _dirty = true;
            if (_reading)
                return; // the read in flight reads once more when it ends
            _reading = true;
        }
        Background(ReadWhileDirty);
    }

    private void ReadWhileDirty()
    {
        while (true)
        {
            SpendTail tail;
            string spec;
            LiveSpend? seen;
            lock (_gate)
            {
                if (_disposed || _tail is null || _specId is null || !_dirty)
                {
                    _reading = false;
                    return;
                }
                _dirty = false;
                (tail, spec, seen) = (_tail, _specId, Current);
            }
            var read = tail.Read(); // outside the lock: a contended file is retried with sleeps
            var unpriced = read.IsSuccess ? SpendOverlay.Unpriced(PriceLog.Read(_paths.PriceFile(spec)), read.Value.Summary.Bindings) : null;
            LiveSpend? next = null;
            lock (_gate)
            {
                if (_disposed || !ReferenceEquals(tail, _tail))
                    continue; // another feature, or closed: this read is dropped and the loop ends or reads the new one
                if (!read.IsSuccess)
                {
                    // A failed read changes no figure: the last good totals (or none) stay with the error; read again soon.
                    _retry ??= _time.CreateTimer(_ => Poke(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                    _retry.Change(RetryAfter, Timeout.InfiniteTimeSpan);
                    if (seen?.Error != read.Error) // the same failure again draws nothing new
                        next = new LiveSpend(spec, seen?.Summary, seen?.Unpriced ?? [], read.Error, ++_version);
                }
                // Nothing new (the other trigger already read it), and the price records say the same: nothing to draw.
                else if (read.Value.Changed || seen is not { Error: null, Summary: not null } || !seen.Unpriced.SequenceEqual(unpriced!))
                {
                    next = new LiveSpend(spec, read.Value.Summary, unpriced!, null, ++_version);
                }
                if (next is not null)
                    Current = next;
            }
            if (next is not null)
                Raise(next);
        }
    }

    /// <summary>Whether a change is the followed feature's spend or price log (an overflow may be either).</summary>
    private bool Relevant(FileChange change)
    {
        if (change.Overflow)
            return true;
        if (change.Path is null || _specId is not { } spec)
            return false;
        var full = Path.GetFullPath(change.Path);
        return string.Equals(full, _paths.SpendFile(spec), StringComparison.OrdinalIgnoreCase)
            || string.Equals(full, _paths.PriceFile(spec), StringComparison.OrdinalIgnoreCase);
    }

    private void OnChange(FileChange change)
    {
        lock (_gate)
        {
            if (_disposed || !Relevant(change))
                return;
            var now = _time.GetUtcNow();
            _firstPending ??= now;
            // Quiet period, capped: the read never waits past MaxWait from the first change it covers.
            var due = TimeSpan.FromTicks(Math.Min(Quiet.Ticks, Math.Max(0, (_firstPending.Value + MaxWait - now).Ticks)));
            _timer ??= _time.CreateTimer(_ => Poke(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _timer.Change(due, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>Raises outside the read's lock, but never after <see cref="Dispose"/> returned (as <see cref="BoardFeed"/>).</summary>
    private void Raise(LiveSpend next)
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
            _retry?.Dispose();
        }
        lock (_raise)
        {
            // Waits for a raise in flight (on another thread; the same thread re-enters): after this, nothing is raised.
        }
    }
}
