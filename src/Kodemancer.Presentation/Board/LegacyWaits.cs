using Kodemancer.Core.Delivery;

namespace Kodemancer.Presentation.Board;

/// <summary>
/// M3-37 (review F-02): waits an earlier version left that no longer wait for the person. The next run resolves them by itself,
/// so the Board never counts them as waiting: the lane reads Stopped and Continue starts that run.
/// </summary>
public static class LegacyWaits
{
    /// <summary>A task Supervised parked for the person's acceptance (tested and approved); the next run integrates it.</summary>
    public static bool IsOldAcceptance(TaskState task) =>
        task is { Status: DeliveryTaskStatus.NeedsYou, ResumeStatus: DeliveryTaskStatus.Approved, NeedsYou: [.., { Kind: NeedsYouKind.Acceptance }] };
}
