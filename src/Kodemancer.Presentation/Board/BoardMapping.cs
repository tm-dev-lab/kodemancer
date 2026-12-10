using Kodemancer.Core.Delivery;
using DTS = Kodemancer.Core.Delivery.DeliveryTaskStatus;

namespace Kodemancer.Presentation.Board;

/// <summary>The board's columns, in drawing order (BLUEPRINT §4 UI vocabulary). Tasks land only in Ready to Delivered.</summary>
public enum BoardColumn
{
    Ideas,
    Planning,
    Ready,
    Building,
    Testing,
    Reviewing,
    Delivered,
}

/// <summary>What a card carries besides its column: a task that waits for the human keeps its column and gets a badge.</summary>
public enum CardBadge
{
    None,
    NeedsYou,
    Blocked,
}

/// <summary>
/// M3-04: task status and phase to a board column. The phase (M3-03) wins over the status for work in flight, so a resumed
/// review that proves the HEAD again (IN_REVIEW, PROVING) is in Testing; a null phase (state written before M3-03) maps by
/// status. NEEDS_YOU and BLOCKED keep the column of their phase, else of the status they resume to, else Ready, with a badge.
/// Delivered comes only from Git (principle 3, DLV-001): <paramref name="integrated"/> is whether the task's integration
/// commit is on the spec's branch; DONE in the file without that commit is not delivered and shows in Reviewing, where the
/// reconciler puts it back through the gates.
/// </summary>
public static class BoardMapping
{
    public static (BoardColumn Column, CardBadge Badge) Place(DTS status, TaskPhase? phase, DTS? resumeStatus, bool integrated)
    {
        if (integrated)
            return (BoardColumn.Delivered, CardBadge.None);
        return status switch
        {
            DTS.NeedsYou => (Waiting(phase, resumeStatus), CardBadge.NeedsYou),
            DTS.Blocked => (Waiting(phase, resumeStatus), CardBadge.Blocked),
            _ => (Active(status, phase), CardBadge.None),
        };
    }

    public static BoardColumn ForPhase(TaskPhase phase) => phase switch
    {
        TaskPhase.Executing => BoardColumn.Building,
        TaskPhase.Proving => BoardColumn.Testing,
        TaskPhase.Reviewing or TaskPhase.Integrating => BoardColumn.Reviewing,
        _ => throw new ArgumentOutOfRangeException(nameof(phase), phase, "a new phase needs its column"),
    };

    private static BoardColumn Active(DTS status, TaskPhase? phase) => status switch
    {
        DTS.Todo => BoardColumn.Ready,
        _ when phase is { } p => ForPhase(p),
        DTS.InProgress or DTS.ChangesRequested => BoardColumn.Building,
        DTS.InReview or DTS.Approved or DTS.Integrating or DTS.Done => BoardColumn.Reviewing,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "a new status needs its column"),
    };

    private static BoardColumn Waiting(TaskPhase? phase, DTS? resumeStatus) =>
        phase is { } p ? ForPhase(p)
        : resumeStatus is { } r and not (DTS.NeedsYou or DTS.Blocked) ? Active(r, null)
        : BoardColumn.Ready;
}
