using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Models;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Shell;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>M3-34: the scope panel's words (gap1/Escalations B) from the engine's own offer: singular, plural and refused files.</summary>
public sealed class ScopePanelTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 11, 9, 0, 0, TimeSpan.Zero);

    private static DecisionPanelViewModel Panel(params string[] paths)
    {
        var task = new TaskState
        {
            TaskId = "T03",
            Status = DeliveryTaskStatus.NeedsYou,
            ResumeStatus = DeliveryTaskStatus.InProgress,
            NeedsYou = [new NeedsYouRecord(NeedsYouKind.NeedsScope, "needs_scope: " + string.Join(", ", paths) + ": the guide must change", At)],
            LastResult = new ExecutorResult([], [], [], "s", new ScopeRequest(paths, "the guide must change"), null),
        };
        var facts = new WaitFacts("Stream large exports", string.Join(", ", paths) + ": the guide must change", At, TaskTier.Normal)
        {
            Options = Unblock.OptionsFor(task, TaskTier.Normal),
            ScopeAsked = ScopeGrants.Requested(task),
            ScopeOffer = ScopeGrants.Offer(task),
        };
        var item = new WaitItem("wait:012/T03/needs_scope", WaitKind.Scope, "012", "Export invoices", "T03", NeedsYouText.OutsidePlan(paths.Length),
            NeedsYouText.NavFiles, At, PausedHere: false)
        {
            Item = new NeedsYouItem("012", "T03", NeedsYouKind.NeedsScope, "needs_scope") { Facts = facts },
        };
        return new DecisionPanelViewModel(item, "/repo", (_, _, _, _, _, _) => null, new FakeLauncher());
    }

    [Theory]
    [InlineData(0, "Allow these files")]
    [InlineData(1, "Allow this file")]
    [InlineData(2, "Allow these 2 files")]
    [InlineData(12, "Allow these 12 files")]
    public void AllowFiles_SingularAndPlural(int files, string expected) => Assert.Equal(expected, NeedsYouText.AllowFiles(files));

    [Fact]
    public void Panel_OneFile_ReadsAllowThisFile()
    {
        var panel = Panel("docs/api.md");

        Assert.Equal("Allow this file", panel.PrimaryText);
        Assert.Equal("The AI wants to change 1 file that was not in the plan", panel.Title);
    }

    [Fact]
    public void Panel_ProtectedFileAmongThem_CountsOnlyWhatCanBeAllowedAndSaysWhyPlainly()
    {
        var panel = Panel("docs/api.md", ".github/workflows/ci.yml");

        Assert.Equal("Allow this file", panel.PrimaryText);
        Assert.Equal(["docs/api.md", ".github/workflows/ci.yml"], panel.Files);
        Assert.Contains(".github/workflows/ci.yml can't be allowed here, so it stays as it is.", panel.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("grant_", panel.Body, StringComparison.Ordinal); // codes stay behind Show details
        Assert.Contains(".github/workflows/ci.yml · grant_protected_path", panel.Details);
    }

    [Fact]
    public void Panel_NothingCanBeAllowed_DontAllowIsTheOnePrimary()
    {
        var panel = Panel(".git/config");

        Assert.Equal("continue", panel.Primary?.Option);
        Assert.Equal(NeedsYouText.DontAllow, panel.PrimaryText);
        Assert.Null(panel.Secondary);
        Assert.Equal(NeedsYouText.ChangeTheTask, panel.ThirdText);
    }
}
