using Kodemancer.Core.Delivery;
using Kodemancer.Presentation.Board;
using DTS = Kodemancer.Core.Delivery.DeliveryTaskStatus;

namespace Kodemancer.Presentation.Tests.Board;

public sealed class BoardMappingTests
{
    /// <summary>The M3-04 table: status, phase (null = state from before M3-03), resume status, integrated, then column and badge.</summary>
    public static TheoryData<DTS, TaskPhase?, DTS?, bool, BoardColumn, CardBadge> Table => new()
    {
        // Todo -> Ready.
        { DTS.Todo, null, null, false, BoardColumn.Ready, CardBadge.None },
        // Executing or changes requested -> Building.
        { DTS.InProgress, TaskPhase.Executing, null, false, BoardColumn.Building, CardBadge.None },
        { DTS.InProgress, null, null, false, BoardColumn.Building, CardBadge.None },
        { DTS.ChangesRequested, TaskPhase.Executing, null, false, BoardColumn.Building, CardBadge.None },
        { DTS.ChangesRequested, null, null, false, BoardColumn.Building, CardBadge.None },
        // Proving -> Testing; the phase wins over the status (a resumed review proves the HEAD again).
        { DTS.InProgress, TaskPhase.Proving, null, false, BoardColumn.Testing, CardBadge.None },
        { DTS.InReview, TaskPhase.Proving, null, false, BoardColumn.Testing, CardBadge.None },
        // Reviewing, approved, integrating -> Reviewing.
        { DTS.InReview, TaskPhase.Reviewing, null, false, BoardColumn.Reviewing, CardBadge.None },
        { DTS.InReview, null, null, false, BoardColumn.Reviewing, CardBadge.None },
        { DTS.Approved, TaskPhase.Reviewing, null, false, BoardColumn.Reviewing, CardBadge.None },
        { DTS.Approved, null, null, false, BoardColumn.Reviewing, CardBadge.None },
        { DTS.Integrating, TaskPhase.Integrating, null, false, BoardColumn.Reviewing, CardBadge.None },
        { DTS.Integrating, null, null, false, BoardColumn.Reviewing, CardBadge.None },
        // DONE -> Delivered, from Git only (principle 3, DLV-001).
        { DTS.Done, null, null, true, BoardColumn.Delivered, CardBadge.None },
        { DTS.Done, null, null, false, BoardColumn.Reviewing, CardBadge.None },
        { DTS.InReview, TaskPhase.Reviewing, null, true, BoardColumn.Delivered, CardBadge.None },
        { DTS.Integrating, TaskPhase.Integrating, null, true, BoardColumn.Delivered, CardBadge.None },
        // Needs you and Blocked keep their column (phase, else resume status, else Ready) with a badge.
        { DTS.NeedsYou, TaskPhase.Executing, DTS.InProgress, false, BoardColumn.Building, CardBadge.NeedsYou },
        { DTS.NeedsYou, TaskPhase.Reviewing, DTS.Approved, false, BoardColumn.Reviewing, CardBadge.NeedsYou },
        { DTS.NeedsYou, null, DTS.Approved, false, BoardColumn.Reviewing, CardBadge.NeedsYou },
        { DTS.NeedsYou, null, null, false, BoardColumn.Ready, CardBadge.NeedsYou },
        { DTS.Blocked, TaskPhase.Reviewing, null, false, BoardColumn.Reviewing, CardBadge.Blocked },
        { DTS.Blocked, TaskPhase.Proving, null, false, BoardColumn.Testing, CardBadge.Blocked },
        { DTS.Blocked, null, DTS.InProgress, false, BoardColumn.Building, CardBadge.Blocked },
        { DTS.Blocked, null, DTS.Blocked, false, BoardColumn.Ready, CardBadge.Blocked },
        { DTS.Blocked, null, null, false, BoardColumn.Ready, CardBadge.Blocked },
    };

    [Theory]
    [MemberData(nameof(Table))]
    public void Place_Table_GivesColumnAndBadge(DTS status, TaskPhase? phase, DTS? resume, bool integrated, BoardColumn column, CardBadge badge) =>
        Assert.Equal((column, badge), BoardMapping.Place(status, phase, resume, integrated));

    /// <summary>A status or phase added later fails here until it has a column.</summary>
    [Fact]
    public void Place_EveryStatusPhaseAndResume_HasATaskColumn()
    {
        TaskPhase?[] phases = [null, .. Enum.GetValues<TaskPhase>()];
        DTS?[] resumes = [null, .. Enum.GetValues<DTS>()];
        foreach (var status in Enum.GetValues<DTS>())
        {
            foreach (var phase in phases)
            {
                foreach (var resume in resumes)
                {
                    var (column, badge) = BoardMapping.Place(status, phase, resume, integrated: false);
                    Assert.InRange(column, BoardColumn.Ready, BoardColumn.Reviewing);
                    Assert.Equal(status switch { DTS.NeedsYou => CardBadge.NeedsYou, DTS.Blocked => CardBadge.Blocked, _ => CardBadge.None }, badge);
                    Assert.Equal((BoardColumn.Delivered, CardBadge.None), BoardMapping.Place(status, phase, resume, integrated: true));
                }
            }
        }
    }

    [Fact]
    public void Place_TodoWithAStalePhase_StaysReady() =>
        Assert.Equal((BoardColumn.Ready, CardBadge.None), BoardMapping.Place(DTS.Todo, TaskPhase.Reviewing, null, integrated: false));
}
