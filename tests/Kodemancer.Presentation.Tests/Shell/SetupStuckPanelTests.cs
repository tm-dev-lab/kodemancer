using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Setup;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Shell;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>
/// M3-22a: a task stopped by the environment (a command Autonomous mode does not run, or the app's setup) says why in plain words
/// in the stuck panel's existing body; the code and the engine's detail stay behind Show details.
/// </summary>
public sealed class SetupStuckPanelTests
{
    private static DecisionPanelViewModel Panel(string blockCode, string detail)
    {
        var facts = new WaitFacts("Base do app", detail, null, TaskTier.Simple) { BlockCode = blockCode };
        var item = new WaitItem("wait:001/T01/" + blockCode, WaitKind.Stuck, "001", "Create the app", "T01", "stuck", "nav", null, false)
        {
            Item = new NeedsYouItem("001", "T01", null, blockCode) { Facts = facts },
        };
        return new DecisionPanelViewModel(item, Path.GetTempPath(), (_, _, _, _, _, _) => null, new FakeLauncher());
    }

    [Theory]
    [InlineData(SetupCodes.CommandNeeded, "does not allow")]
    [InlineData(SetupCodes.Failed, "setup command failed")]
    [InlineData(SetupCodes.MissingProgram, "not installed on this computer")]
    [InlineData(SetupCodes.ChangedFiles, "the tests did not run")]
    public void Stuck_EnvironmentBlock_PlainSentenceInTheBodyNoCode_M3_22a(string code, string expected)
    {
        var panel = Panel(code, "the task stopped on commands Autonomous mode does not run: `npm -v`: script (LTP-070)");

        Assert.Contains(expected, panel.Body, StringComparison.Ordinal);
        Assert.Contains("Show details", panel.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(code, panel.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("LTP", panel.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("npm", panel.Body, StringComparison.Ordinal);
    }

    [Fact]
    public void StuckBecause_OtherBlocks_NoSentence_M3_22a()
    {
        Assert.Null(NeedsYouText.StuckBecause("rejections"));
        Assert.Null(NeedsYouText.StuckBecause(null));
        Assert.Equal(string.Empty, Panel("tests_failed", "boom").Body);
    }
}
