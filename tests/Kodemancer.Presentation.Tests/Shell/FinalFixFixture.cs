using Kodemancer.Core.Delivery;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>M3-10: turns a fixture feature into one whose final verification proposed a fix task (DLV-095), as the runner saves it.</summary>
internal static class FinalFixFixture
{
    public static void Propose(string root, string specId, string fixId)
    {
        var store = new StateStore(new DeliveryPaths(root));
        var loaded = store.Load(specId);
        Assert.True(loaded.IsSuccess);
        var snapshot = loaded.Value;
        var fix = new FinalFixTask(fixId, TaskTier.Normal, [], ["src/**"], [], ["every invoice is exported"]);
        var state = snapshot.State! with
        {
            Final = new FinalVerificationState(FinalVerificationStatus.FixProposed, "one global criterion is not met", ["every invoice is exported"], [],
                new DateTimeOffset(2026, 12, 10, 13, 0, 0, TimeSpan.Zero)) { Fix = fix },
        };
        Assert.True(store.Save(state, snapshot.Hash).IsSuccess);
    }
}
