using Kodemancer.Core.Delivery.Events;
using Kodemancer.Core.Permissions;

namespace Kodemancer.Presentation.Session;

/// <summary>
/// M3-07: the one ordered path from the run's threads to the UI thread. Delivery events, permission events and the session's
/// own status changes are posted here in the order they happen, so the app sees them in that order. After <see cref="Seal"/>
/// (the Closed status is the last post) nothing more is posted. Never throws into the engine: a dispatcher that refuses and
/// a subscriber that throws are reported through <c>onFailure</c> (logged by the session), never swallowed silently.
/// </summary>
internal sealed class SessionRelay(IUiDispatcher dispatcher, Action<DeliveryEvent> onDelivery, Action<PermissionEvent> onPermission,
    Action<string, Exception> onFailure) : IDeliveryEvents, IPermissionEventSink
{
    private readonly Lock _gate = new();
    private bool _sealed;

    public void Publish(DeliveryEvent e) => Post(() => onDelivery(e));

    public void Publish(PermissionEvent permissionEvent) => Post(() => onPermission(permissionEvent));

    /// <summary>Queues <paramref name="action"/> on the UI thread; false once sealed or when the dispatcher refused.</summary>
    public bool Post(Action action)
    {
        lock (_gate)
        {
            if (_sealed)
                return false;
            try
            {
                dispatcher.Post(() => Guarded(action));
                return true;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                onFailure(SessionCodes.DispatchFailed, ex);
                return false;
            }
        }
    }

    /// <summary>Posts <paramref name="last"/> and stops: whatever is posted later is dropped.</summary>
    public void Seal(Action last)
    {
        lock (_gate)
        {
            Post(last);
            _sealed = true;
        }
    }

    private void Guarded(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            onFailure(SessionCodes.ListenerFailed, ex);
        }
    }
}
