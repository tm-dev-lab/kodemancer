using Kodemancer.Core.Delivery.Events;

namespace Kodemancer.Presentation.Finish;

/// <summary>
/// M3-13: the live progress of the final verification's rerun, from the hosted run's events (a null task id is the final
/// verification, M2-18). Immutable: each event gives a new value, so the page redraws only on a real change. After a
/// reopen there are no events and every step reads as waiting, never guessed.
/// </summary>
public sealed record RerunProgress(IReadOnlyDictionary<int, RowState> Entries, bool Reviewing)
{
    public static RerunProgress None { get; } = new(new Dictionary<int, RowState>(), false);

    public RowState State(int index) => index >= 0 && Entries.TryGetValue(index, out var s) ? s : RowState.Pending;

    /// <summary>The progress after <paramref name="e"/>; the same instance when the event is not the final verification's.</summary>
    public RerunProgress Apply(DeliveryEvent e) => e switch
    {
        ProofEntryStarted { TaskId: null } s => With(s.Index, RowState.Running),
        // A cancelled command did not fail: it goes back to waiting (the next run checks again).
        ProofEntryFinished { TaskId: null } f => With(f.Index, f.Outcome switch { "passed" => RowState.Passed, "cancelled" => RowState.Pending, _ => RowState.Failed }),
        ReviewStarted { TaskId: null } => this with { Reviewing = true },
        ReviewVerdictGiven { TaskId: null } => this with { Reviewing = false },
        _ => this,
    };

    private RerunProgress With(int index, RowState state)
    {
        // A new run of the check starts from its first entry: earlier marks belong to the previous run.
        var entries = index == 0 && state == RowState.Running ? new Dictionary<int, RowState>() : new Dictionary<int, RowState>(Entries);
        entries[index] = state;
        return new RerunProgress(entries, false);
    }
}
