using System.Collections.Concurrent;
using Kodemancer.Presentation.Session;

namespace Kodemancer.Presentation.Tests.Session;

/// <summary>
/// The test UI thread: posted actions wait in a queue until the test drains it on its own thread, so a handler that runs
/// outside <see cref="Drain"/> was not marshalled. Waiting is on posts (a semaphore), never on time.
/// While <see cref="Drain"/> runs an action, the current <see cref="SynchronizationContext"/> posts to this queue, as the app's
/// UI thread does: an <c>await</c> begun on the "UI thread" resumes there through a post (e.g. <c>ProjectRuns.OpenAsync</c>
/// assigning the fresh session), never on a pool thread racing the drain and posting nothing a wait could wake on.
/// </summary>
internal sealed class QueuedDispatcher : IUiDispatcher, IDisposable
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    private readonly ConcurrentQueue<(Action Action, int Thread)> _queue = new();
    private readonly SemaphoreSlim _posted = new(0);
    private readonly SynchronizationContext _context;

    public QueuedDispatcher() => _context = new UiContext(this);

    /// <summary>True only while <see cref="Drain"/> runs actions: what a handler checks to prove it is on the "UI thread".</summary>
    public bool OnUiThread { get; private set; }

    public int Queued => _queue.Count;

    /// <summary>While <see cref="Drain"/> runs an action: the managed thread id that posted it (who did the work before the post).</summary>
    public int PostedFrom { get; private set; }

    /// <summary>Set to make <see cref="Post"/> throw, as a UI thread that is gone does.</summary>
    public bool Refuse { get; set; }

    private int _disposed;

    /// <summary>Posts after this are dropped, as the app's queue drops them once it shuts down (a feed's late timer, CI M3-16).</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
            _posted.Dispose();
    }

    public void Post(Action action)
    {
        if (Refuse)
            throw new InvalidOperationException("the UI thread is gone");
        Enqueue(action);
    }

    /// <summary>Queues work for <see cref="Drain"/> (dropped once disposed); <see cref="Refuse"/> is the app's seam only, not the context's.</summary>
    private void Enqueue(Action action)
    {
        if (Volatile.Read(ref _disposed) == 1)
            return;
        _queue.Enqueue((action, Environment.CurrentManagedThreadId));
        try
        {
            _posted.Release();
        }
        catch (ObjectDisposedException)
        {
            // Disposed between the check and the release: the test is over, nothing drains this queue any more.
        }
    }

    /// <summary>Runs every queued action on the caller's thread, in order.</summary>
    public int Drain()
    {
        var ran = 0;
        var outer = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(_context);
        OnUiThread = true;
        try
        {
            while (_queue.TryDequeue(out var posted))
            {
                PostedFrom = posted.Thread;
                posted.Action();
                ran++;
            }
        }
        finally
        {
            OnUiThread = false;
            SynchronizationContext.SetSynchronizationContext(outer);
        }
        return ran;
    }

    /// <summary>Drains as posts arrive until <paramref name="done"/> holds; fails after a generous limit (a hang, not a timing).</summary>
    public async Task DrainUntil(Func<bool> done, string what)
    {
        while (true)
        {
            Drain();
            if (done())
                return;
            if (!await _posted.WaitAsync(Limit))
                throw new TimeoutException("nothing more was posted while waiting for " + what);
        }
    }

    /// <summary>
    /// Drains as posts arrive until <paramref name="task"/> completes. A task completed through a posted action may finish just
    /// after the drain (its continuation runs asynchronously), so the wait is on the task or the next post, whichever comes first.
    /// </summary>
    public async Task DrainUntil(Task task, string what)
    {
        ArgumentNullException.ThrowIfNull(task);
        while (true)
        {
            Drain();
            if (task.IsCompleted)
                return;
            using var stop = new CancellationTokenSource();
            var posted = _posted.WaitAsync(Limit, stop.Token);
            if (await Task.WhenAny(task, posted) == task)
            {
                await stop.CancelAsync();
                await posted.ContinueWith(_ => { }, TaskScheduler.Default); // a release it took stays queued work: drained next
                Drain();
                return;
            }
            if (!await posted)
                throw new TimeoutException("nothing more was posted while waiting for " + what);
        }
    }

    /// <summary>The "UI thread" context: a continuation is one more post, drained in order with the rest.</summary>
    private sealed class UiContext(QueuedDispatcher ui) : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => ui.Enqueue(() => d(state));

        public override void Send(SendOrPostCallback d, object? state) =>
            throw new NotSupportedException("the test UI thread runs only what is posted to it");

        public override SynchronizationContext CreateCopy() => this;
    }
}
