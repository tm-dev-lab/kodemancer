using System.Diagnostics;
using Kodemancer.Core.Delivery;
using Kodemancer.Presentation.Finish;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;
using Kodemancer.Presentation.Tests.Shell;

namespace Kodemancer.Presentation.Tests.Finish;

/// <summary>M3-13 in the shell: the Board's ways in, the pages' scene words, and the final fix answered through M3-10's own panel.</summary>
public sealed class ShellFinishTests : IDisposable
{
    private readonly ShellHarness _h = new();

    [Fact]
    public async Task LaneAtTheFinalCheck_OpensTheFinalCheck()
    {
        using var repo = AppFixtures.Final();
        using var shell = _h.Shell(LaunchOptions.Default with { Path = repo.Root });
        await shell.InitializeAsync();
        Assert.True(shell.Board.Lane.Display.AtFinalCheck);

        shell.Board.GoToFinalCheckCommand.Execute(null);

        Assert.Equal(ShellPage.FinalCheck, shell.Page);
        await WaitFor(() => shell.SceneState == "final-check:rerunning");
    }

    [Fact]
    public async Task LaneAfterAPassedCheck_OpensTheFinalCheck_AllMet()
    {
        using var repo = AppFixtures.FinalPassed();
        using var shell = _h.Shell(LaunchOptions.Default with { Path = repo.Root });
        await shell.InitializeAsync();

        shell.Board.GoToFinalCheckCommand.Execute(null);

        await WaitFor(() => shell.SceneState == "final-check:all-met");
    }

    [Fact]
    public async Task LastDelivered_OpensTheDelivery_ThenTheReport()
    {
        using var repo = AppFixtures.FinalMet();
        using var shell = _h.Shell(LaunchOptions.Default with { Path = repo.Root });
        await shell.InitializeAsync();
        Assert.StartsWith("Last delivered: Export invoices as CSV", shell.Board.LastDelivered, StringComparison.Ordinal);

        shell.Board.GoToLastDeliveryCommand.Execute(null);
        await WaitFor(() => shell.SceneState == "delivery:delivered");
        shell.Finish.GoToReportCommand.Execute(null);

        Assert.Equal("report:content", shell.SceneState);
        shell.Finish.GoToBoardCommand.Execute(null);
        Assert.Equal(ShellPage.Board, shell.Page);
    }

    [Fact]
    public async Task SecondFailure_Held_TheDeliveryLeadsToTheFinalCheck()
    {
        using var repo = AppFixtures.FinalFailed();
        using var shell = _h.Shell(LaunchOptions.Default with { Path = repo.Root });
        await shell.InitializeAsync();

        shell.Board.GoToLastDeliveryCommand.Execute(null);
        await WaitFor(() => shell.SceneState == "delivery:held");
        Assert.False(shell.Finish.Delivery!.Proven);
        shell.Finish.GoToFinalCheckCommand.Execute(null);

        Assert.Equal(ShellPage.FinalCheck, shell.Page);
        await WaitFor(() => shell.SceneState == "final-check:still-not-met");
    }

    /// <summary>Review round 2: the held feature waits in Needs you; its panel's buttons open its report and its final check.</summary>
    [Fact]
    public async Task Held_ListedInNeedsYou_PlanTheFixOpensTheFix_OpenTheReport_M3_33()
    {
        using var repo = AppFixtures.FinalFailed();
        using var shell = _h.Shell(LaunchOptions.Default with { Path = repo.Root });
        await shell.InitializeAsync();

        var held = Assert.Single(shell.Waits.Items, i => i.Kind == WaitKind.Held);
        Assert.Equal(("Export invoices as CSV", "A goal was not met · Export invoices as CSV"), (held.Feature, held.Nav));
        shell.Waits.Select(held.Key);
        var panel = shell.Waits.Page.Decision!;

        await panel.PrimaryActionCommand.ExecuteAsync(null); // Plan the fix: Conversation on the fix (no AI service in the tests)
        Assert.Equal(ShellPage.Conversation, shell.Page);
        await WaitFor(() => shell.SceneState == "conversation:fix-problem");
        Assert.Equal("012", shell.FixPlan.SpecId);
        await panel.SecondaryActionCommand.ExecuteAsync(null);
        Assert.Equal(ShellPage.Report, shell.Page);
        await WaitFor(() => shell.SceneState == "report:content");
    }

    [Fact]
    public async Task FixWaiting_TheInsetIsM3_10sPanel_AnsweringUsesTheSameOption()
    {
        using var repo = AppFixtures.FinalFixWaiting();
        var answers = new List<(string Spec, string Task, string Option)>();
        var services = _h.Services with
        {
            AnswerWait = (_, spec, task, option, _, _) =>
            {
                answers.Add((spec, task, option));
                return (DeliveryError?)null;
            },
        };
        using var shell = _h.Shell(LaunchOptions.Default with { Path = repo.Root }, services: services);
        await shell.InitializeAsync();

        shell.Navigate(ShellPage.FinalCheck);
        await WaitFor(() => shell.SceneState == "final-check:fix-waiting" && shell.Finish.FixDecision is not null);
        var panel = shell.Finish.FixDecision!;
        Assert.Same(shell.Waits.FinalFixPanel("012"), panel); // one flow: the very panel Needs you shows
        Assert.Equal((NeedsYouText.RunFinalFix, NeedsYouText.FinishWithFailure), (panel.PrimaryText, panel.SecondaryText));

        await panel.PrimaryActionCommand.ExecuteAsync(null);

        Assert.Equal([("012", "T06", "confirm_final_fix")], answers);
        Assert.True(panel.IsResolved);
    }

    /// <summary>The UI scenes' paths (Scenes.Finish.cs), proven here: the Board's word first, then the link pressed.</summary>
    [Theory]
    [InlineData("", "final-check:rerunning")]
    [InlineData("invoicer-final-passed", "final-check:all-met")]
    [InlineData("invoicer-final-fix", "final-check:fix")]
    [InlineData("invoicer-final-fix-waiting", "final-check:fix-waiting")]
    public async Task ScenePath_TheLaneLinksToTheFinalCheck(string layer, string word)
    {
        using var repo = layer.Length == 0 ? AppFixtures.Final() : AppFixtures.Final(layer);
        using var shell = _h.Shell(LaunchOptions.Default with { Path = repo.Root });
        await shell.InitializeAsync();
        Assert.Equal("board:content", shell.SceneState);
        Assert.Equal("See the final check", BoardText.SeeFinalCheck);

        shell.Board.GoToFinalCheckCommand.Execute(null);

        await WaitFor(() => shell.SceneState == word);
    }

    [Fact]
    public async Task ScenePath_RerunUnderAnotherProcess_sLock_StillRerunning()
    {
        using var repo = AppFixtures.Final();
        var other = Process.GetProcesses().Select(p => p.Id).Where(id => id != Environment.ProcessId)
            .First(id => Real.StartTimeOf(id) is not null);
        var lockFile = Path.Combine(repo.Root, ".kodemancer", "state", "012.lock");
        Assert.True(RunLock.Acquire(lockFile, new OtherProcess(other)).TryGetValue(out var held));
        using (held)
        {
            using var shell = _h.Shell(LaunchOptions.Default with { Path = repo.Root });
            await shell.InitializeAsync();
            Assert.Equal("board:content", shell.SceneState);

            shell.Board.GoToFinalCheckCommand.Execute(null);

            await WaitFor(() => shell.SceneState == "final-check:rerunning");
        }
    }

    [Theory]
    [InlineData("invoicer-final-met", "", "delivery:delivered")]
    [InlineData("invoicer-final-met", "invoicer-final-fallback", "delivery:left-as-is")]
    [InlineData("invoicer-final-failed", "", "delivery:held")]
    [InlineData("invoicer-final-rerun-failed", "", "delivery:held")]
    public async Task ScenePath_NoFeatureRunning_OpensTheDelivery(string layer, string more, string word)
    {
        using var repo = more.Length == 0 ? AppFixtures.Final(layer) : AppFixtures.Final(layer, more);
        using var shell = _h.Shell(LaunchOptions.Default with { Path = repo.Root });
        await shell.InitializeAsync();
        Assert.Equal("board:no-feature", shell.SceneState);
        Assert.Equal("Open the delivery", FinishText.OpenTheDelivery);

        shell.Board.GoToLastDeliveryCommand.Execute(null);

        await WaitFor(() => shell.SceneState == word);
        Assert.Equal(("Open the report", "Back to the board", "Show details · a command to do it yourself"),
            (FinishText.OpenTheReport, FinishText.BackToBoard, FinishText.CommandDetails));
    }

    [Fact]
    public async Task ScenePath_Unpriced_TheLaneSaysSo()
    {
        using var repo = AppFixtures.Final("invoicer-unpriced");
        using var shell = _h.Shell(LaunchOptions.Default with { Path = repo.Root });
        await shell.InitializeAsync();

        Assert.Equal("board:content", shell.SceneState);
        Assert.Equal(["One AI model has no price list, so its spend shows as $0"], shell.Board.Lane.Display.NoPrice);
    }

    private static readonly SystemProcessProbe Real = new();

    private sealed class OtherProcess(int pid) : IProcessProbe
    {
        public int CurrentPid => pid;

        public DateTimeOffset? StartTimeOf(int id) => Real.StartTimeOf(id);
    }

    private static async Task WaitFor(Func<bool> done)
    {
        for (var i = 0; i < 1000 && !done(); i++)
            await Task.Delay(10);
        Assert.True(done());
    }

    public void Dispose() => _h.Dispose();
}
