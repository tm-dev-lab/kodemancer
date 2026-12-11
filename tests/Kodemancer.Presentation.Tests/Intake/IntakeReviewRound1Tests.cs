using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Intake;
using Kodemancer.Core.Permissions;
using Kodemancer.Hosting.Delivery;
using Kodemancer.Presentation.Intake;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;
using Kodemancer.Presentation.Tests.Shell;
using Kodemancer.Testing.Repos;

namespace Kodemancer.Presentation.Tests.Intake;

/// <summary>M3-23 review round 1: refused commands on the summary page (F-01), unknown spend (F-03), switching project during a
/// change (F-04) and the rebuilt card agreeing with the saved state (F-05).</summary>
public sealed class IntakeReviewRound1Tests : IDisposable
{
    private readonly ShellHarness _h = new();

    private ShellViewModel Shell(FakeIntake intake) => _h.Shell(services: _h.Services with { Intake = intake });

    private async Task<(ShellViewModel Shell, FakeIntake Intake)> Written(FixtureRepo repo, ProjectProfile profile)
    {
        var intake = new FakeIntake { Writes = profile };
        var shell = Shell(intake);
        await shell.OpenPathAsync(repo.Root);
        var running = shell.Intake.AnalyzeCommand.ExecuteAsync(null);
        intake.End(IntakeEnd.Written);
        await running;
        return (shell, intake);
    }

    [Fact]
    public async Task LooksRight_CommittedProfileWithDangerousCommands_SavesOnlyTheSafeOnes_F01()
    {
        using var repo = AppFixtures.Ledgerly();
        var (shell, intake) = await Written(repo, FakeIntake.Profile());
        using var _ = shell;
        // A profile that came with the repository, its commands never seen by write_profile.
        var committed = FakeIntake.Profile("yarn test", "npm *", "curl *", "npm publish *", "rm *", "git *");
        File.WriteAllText(new DeliveryPaths(repo.Root).ProfileFile, committed.Render());
        shell.Profile.Open(repo.Root, "ledgerly");

        Assert.Equal(["yarn test"], shell.Profile.Commands);
        Assert.Equal(ProfileText.CommandsTitle(1), shell.Profile.CommandsTitle);
        Assert.True(shell.Profile.HasRefused);
        Assert.Equal(["npm *", "curl *", "npm publish *", "rm *", "git *"], shell.Profile.Refused.Select(r => r.Pattern));
        Assert.Equal([ProposedCommandCodes.AnySubcommand, ProposedCommandCodes.Network, ProposedCommandCodes.Excluded, ProposedCommandCodes.Deletes,
            ProposedCommandCodes.AnySubcommand], shell.Profile.Refused.Select(r => r.Code));
        Assert.Equal(ProfileText.Refused(ProposedCommandCodes.AnySubcommand, "npm"), shell.Profile.Refused[0].Reason);
        Assert.True(shell.Profile.AllowCommands); // the approved mockup: checked by default

        shell.Profile.LooksRightCommand.Execute(null);

        Assert.Equal(["yarn test"], intake.Store.Load().Policy.Allowed);
        Assert.Equal(ShellPage.Board, shell.Page);
    }

    [Fact]
    public void Texts_RefusedReasons_AreWordsForEveryCode_F01()
    {
        var codes = typeof(ProposedCommandCodes).GetFields().Select(f => (string)f.GetValue(null)!).ToList();
        Assert.Equal(codes.Count, codes.Select(c => ProfileText.Refused(c, "npm")).Distinct().Count());
    }

    [Fact]
    public async Task Ended_UnpricedModel_SaysNoPriceFound_NeverNothingWasSpent_F03()
    {
        using var repo = AppFixtures.Ledgerly();
        var intake = new FakeIntake { Change = o => o with { Binding = null, Model = "qwen3-coder", Connection = "local", Priced = false } };
        using var shell = Shell(intake);
        await shell.OpenPathAsync(repo.Root);

        var running = shell.Intake.AnalyzeCommand.ExecuteAsync(null);
        intake.End(new IntakeRunResult(IntakeEnd.Failed, IntakeCodes.Failed, null, 0m) { Unpriced = true });
        await running;

        Assert.EndsWith("Cost not known: this AI service has no price list.", shell.Intake.EndBody, StringComparison.Ordinal); // M3-35: plain line
        Assert.DoesNotContain("Nothing was spent", shell.Intake.EndBody, StringComparison.Ordinal);
        // M3-35 review F2: the model is still named, behind Show details.
        Assert.StartsWith("No price found for qwen3-coder on local", shell.Intake.EndCode, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ended_OutOfStepsOnAProjectWithParts_SuggestsOnePartAtATime_M3_35()
    {
        using var repo = AppFixtures.Ledgerly();
        var intake = new FakeIntake { Change = o => o with { Parts = [new PartOffer("web", 40), new PartOffer("api", 30)] } };
        using var shell = Shell(intake);
        await shell.OpenPathAsync(repo.Root);

        var running = shell.Intake.AnalyzeCommand.ExecuteAsync(null);
        intake.End(new IntakeRunResult(IntakeEnd.Failed, IntakeCodes.ProfileNotWritten, null, 0.20m));
        await running;

        Assert.Equal(IntakeText.FailedTitle, shell.Intake.EndTitle);
        Assert.StartsWith(IntakeText.OutOfStepsBody, shell.Intake.EndBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ended_UnexpectedError_SaysTheSpendIsNotKnown_F03()
    {
        using var repo = AppFixtures.Ledgerly();
        var intake = new FakeIntake { Progress = [new(IntakeStep.ReadCode, 0.41m)] };
        using var shell = Shell(intake);
        await shell.OpenPathAsync(repo.Root);

        var running = shell.Intake.AnalyzeCommand.ExecuteAsync(null);
        intake.End(new IntakeRunResult(IntakeEnd.Failed, "internal", null, null));
        await running;

        Assert.EndsWith("At least $0.41 was spent; the full amount is not known.", shell.Intake.EndBody, StringComparison.Ordinal);
        Assert.Equal("What was spent is not known.", IntakeText.EndedCost(null, false, 0m));
        Assert.Equal("Nothing was spent.", IntakeText.EndedCost(0m, false, 0m));
    }

    [Fact]
    public async Task Summary_UnpricedAnalysis_SaysTheCostIsNotKnown_F03()
    {
        using var repo = AppFixtures.Ledgerly();
        var (shell, _) = await Written(repo, FakeIntake.Profile() with { Priced = false, Usd = 0m });
        using var __ = shell;

        Assert.Equal("Finished in 3 min 10 s · cost not known: this AI service has no price list", shell.Profile.Finished);
        Assert.DoesNotContain("$0.00", shell.Profile.Finished, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Open_AnotherProjectDuringAChange_ActionsComeBackAndTheOldResultIsIgnored_F04()
    {
        using var repo = AppFixtures.Ledgerly();
        using var other = AppFixtures.Ledgerly();
        var (shell, intake) = await Written(repo, FakeIntake.Profile());
        using var _ = shell;
        Directory.CreateDirectory(new DeliveryPaths(other.Root).Root);
        File.WriteAllText(new DeliveryPaths(other.Root).ProfileFile, FakeIntake.Profile().Render());
        intake.Writes = FakeIntake.Profile() with { Conventions = "Changed on the first project." };

        shell.Profile.OpenChatCommand.Execute(null);
        shell.Profile.ChangeText = "It uses yarn workspaces.";
        var sending = shell.Profile.SendCommand.ExecuteAsync(null);
        Assert.True(shell.Profile.IsChanging);

        shell.Profile.Open(other.Root, "other");

        Assert.False(shell.Profile.IsChanging);
        Assert.Equal((string.Empty, string.Empty), (shell.Profile.ChangeStatus, shell.Profile.Asked));
        Assert.True(shell.Profile.LooksRightCommand.CanExecute(null));
        Assert.True(shell.Profile.OpenChatCommand.CanExecute(null));
        shell.Profile.ChangeText = "Another request.";
        Assert.True(shell.Profile.SendCommand.CanExecute(null));

        // Back on the first project, the old request's end changes nothing here.
        shell.Profile.Open(repo.Root, "ledgerly");
        await sending;
        Assert.False(shell.Profile.IsChanging);
        Assert.Equal(string.Empty, shell.Profile.ChangeStatus);
        Assert.Equal("profile:review", shell.SceneState);
    }

    [Fact]
    public async Task ShowRebuilt_AllTasksIntegratedButNotDelivered_IsNotCalledDelivered_F05()
    {
        using var repo = AppFixtures.Ledgerly();
        using var shell = Shell(new FakeIntake());
        await shell.OpenPathAsync(repo.Root);

        shell.Intake.ShowRebuilt(new RebuildReport(1, [new RebuiltFeature("012", "Invoices", 3, 3), new RebuiltFeature("013", "Reports", 2, 5)], []));

        Assert.Equal("1 feature delivered, 1 half done (2 of 5 tasks), 1 with every task done, not delivered yet", shell.Intake.RebuiltSummary);
    }

    public void Dispose() => _h.Dispose();
}
