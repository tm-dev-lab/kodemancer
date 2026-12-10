namespace Kodemancer.Presentation.Session;

/// <summary>
/// M3-07: the UI thread, as a seam. The app's implementation wraps WinUI's <c>DispatcherQueue</c> (M3-05); tests use a queue
/// they drain on their own thread. <see cref="Post"/> must not block and must not run <paramref name="action"/> on the
/// caller's thread before it returns when the caller is a background thread; actions run in the order they were posted.
/// </summary>
public interface IUiDispatcher
{
    /// <summary>Queues <paramref name="action"/> for the UI thread. Throws only when the UI thread is gone (the app is closing).</summary>
    void Post(Action action);
}
