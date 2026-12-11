using System.Collections.Concurrent;
using Kodemancer.Presentation.Session;

namespace Kodemancer.Presentation.Tests.Session;

/// <summary>
/// The test UI thread: posted actions wait in a queue until the test drains it on its own thread, so a handler that runs
/// outside <see cref="Drain"/> was not marshalled. Waiting is on posts (a semaphore), never on time.
/// </summary>
internal sealed class QueuedDispatcher : IUiDispatcher, IDisposable
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    private readonly ConcurrentQueue<(Action Action, int Thread)> _queue = new();
    private readonly SemaphoreSlim _posted = new(0);

    /// <summary>True only while <see cref="Drain"/> runs actions: what a handler checks to prove it is on the "UI thread".</summary>
    public bool OnUiThread { get; private set; }

    public int Queued => _queue.Count;

    /// <summary>While <see cref="Drain"/> runs an action: the managed thread id that posted it (who did the work before the post).</summary>
    public int PostedFrom { get; private set; }

    /// <summary>Set to make <see cref="Post"/> throw, as a UI thread that is gone does.</summary>
    public bool Refuse { get; set; }

    public void Dispose() => _posted.Dispose();

    public void Post(Action action)
    {
        if (Refuse)
            throw new InvalidOperationException("the UI thread is gone");
        _queue.Enqueue((action, Environment.CurrentManagedThreadId));
        _posted.Release();
    }

    /// <summary>Runs every queued action on the caller's thread, in order.</summary>
    public int Drain()
    {
        var ran = 0;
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
}
