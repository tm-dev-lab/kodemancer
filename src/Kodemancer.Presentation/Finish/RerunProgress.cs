using Kodemancer.Core.Delivery.Events;

namespace Kodemancer.Presentation.Finish;

/// <summary>
/// M3-13: the live progress of the final verification's rerun, from the hosted run's events (a null task id is the final
/// verification, M2-18). Immutable: each event gives a new value, so the page redraws only on a real change. After a
/// reopen there are no events and every step reads as waiting, never guessed. M3-22h: the check's start (time and try)
/// and its clean copy, for the Board's final-check panel.
/// </summary>
public sealed record RerunProgress(IReadOnlyDictionary<int, RowState> Entries, bool Reviewing)
{
    public static RerunProgress None { get; } = new(new Dictionary<int, RowState>(), false);

    /// <summary>M3-22h: when this try of the check started (the run's clock); null when no start was seen (a reopen).</summary>
    public DateTimeOffset? StartedAt { get; init; }

    /// <summary>M3-22h: the try of the check (M3-36 tries once more by itself): 2 reads "Trying once more"; 0 when unseen.</summary>
    public int Attempt { get; init; }

    /// <summary>M3-22h: the clean copy is ready (the proofs come next).</summary>
    public bool CopyReady { get; init; }

    /// <summary>M3-22h: the reviewer's verdict on the goals was given in this try.</summary>
    public bool Judged { get; init; }

    public RowState State(int index) => index >= 0 && Entries.TryGetValue(index, out var s) ? s : RowState.Pending;

    /// <summary>The progress after <paramref name="e"/>; the same instance when the event is not the final verification's.</summary>
    public RerunProgress Apply(DeliveryEvent e) => e switch
    {
        // M3-22h: a new try starts every step over.
        FinalCheckStarted s => None with { StartedAt = s.At, Attempt = s.Attempt },
        FinalCopyReady => this with { CopyReady = true },
        ProofEntryStarted { TaskId: null } s => With(s.Index, RowState.Running),
        // A cancelled command did not fail: it goes back to waiting (the next run checks again).
        ProofEntryFinished { TaskId: null } f => With(f.Index, f.Outcome switch { "passed" => RowState.Passed, "cancelled" => RowState.Pending, _ => RowState.Failed }),
        ReviewStarted { TaskId: null } => this with { Reviewing = true, CopyReady = true },
        ReviewVerdictGiven { TaskId: null } => this with { Reviewing = false, Judged = true },
        _ => this,
    };

    private RerunProgress With(int index, RowState state)
    {
        // A new run of the check starts from its first entry: earlier marks belong to the previous run.
        var entries = index == 0 && state == RowState.Running ? new Dictionary<int, RowState>() : new Dictionary<int, RowState>(Entries);
        entries[index] = state;
        // A proof that runs means the copy is ready (a run seen from its middle, or before M3-22h's event).
        return this with { Entries = entries, Reviewing = false, CopyReady = true };
    }
}
