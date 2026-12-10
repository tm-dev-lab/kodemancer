using Kodemancer.Core.Delivery.Events;
using Kodemancer.Core.Permissions;
using Kodemancer.Presentation.Session;

namespace Kodemancer.Presentation.Tests.Session;

/// <summary>Everything a session raised, in the order the UI thread saw it, and whether each arrived on that thread.</summary>
internal sealed class SessionRecorder
{
    private readonly QueuedDispatcher _ui;

    public SessionRecorder(ProjectSession session, QueuedDispatcher ui)
    {
        _ui = ui;
        session.StatusChanged += s => Add(s);
        session.DeliveryRaised += e => Add(e);
        session.PermissionRaised += e => Add(e);
    }

    /// <summary>Statuses, delivery events and permission events, interleaved as raised.</summary>
    public List<object> All { get; } = [];

    /// <summary>How many arrived outside the dispatcher's drain (must stay 0).</summary>
    public int OffUiThread { get; private set; }

    public IEnumerable<SessionStatus> Statuses => All.OfType<SessionStatus>();

    public IEnumerable<SessionPhase> Phases => Statuses.Select(s => s.Phase);

    public IEnumerable<DeliveryEvent> Delivery => All.OfType<DeliveryEvent>();

    public IEnumerable<PermissionEvent> Permissions => All.OfType<PermissionEvent>();

    public SessionStatus? Last => Statuses.LastOrDefault();

    public bool Reached(SessionPhase phase) => Statuses.Any(s => s.Phase == phase);

    /// <summary>The index of the first recorded item matching <paramref name="match"/>, or -1.</summary>
    public int IndexOf(Func<object, bool> match) => All.FindIndex(x => match(x));

    private void Add(object item)
    {
        if (!_ui.OnUiThread)
            OffUiThread++;
        All.Add(item);
    }
}
