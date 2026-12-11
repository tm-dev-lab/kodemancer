using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Fix;
using Kodemancer.Presentation.Fix;

namespace Kodemancer.Presentation.Tests.Fix;

/// <summary>M3-22a (review F-01): a fix task's setup is approved with the fix, so the pane shows it next to the proof.</summary>
public sealed class FixSetupDisplayTests
{
    private static FixPage Page(TaskDocument task)
    {
        var draft = new FixDraft("Fix it", "Why.", "Read it", [new FixTaskFile(task.Id, "")]);
        var facts = new FixFacts("012", "Export invoices", [], null, FixPlanState.Start("012", 1) with { Draft = draft }, [task], null, null, false);
        return FixDisplay.Page(facts);
    }

    [Fact]
    public void Page_FixTaskWithSetup_ShownAfterTheProof_M3_22a()
    {
        var task = new TaskDocument("T3", "Save the file", [], ["src/**"], TaskTier.Normal, [], ["npm test"], [], "Do it", ["It saves"], [])
        {
            Setup = ["npm ci"],
        };

        Assert.Equal("Proved by: npm test · first prepared by: npm ci", Assert.Single(Page(task).Pane!.Tasks).Proof);
        Assert.Equal("Proved by: npm test", Assert.Single(Page(task with { Setup = [] }).Pane!.Tasks).Proof);
    }
}
