using Kodemancer.Core.Delivery;
using Kodemancer.Core.Models;
using Kodemancer.Hosting.Delivery;
using Kodemancer.Hosting.Processes;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;
using Kodemancer.Presentation.Watch;
using Kodemancer.Testing.Repos;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>
/// M3-24 UI part A on Linux: the lane's Guided | Autonomous switch reads the feature's own consent, Autonomous opens the
/// consent dialog (gap2/AutonomousConsent), "Turn on Autonomous" records the consent through Hosting with Git's name, Cancel
/// records nothing, Guided withdraws it at once; the feed then reads the same mode back from the file.
/// </summary>
public sealed class AutonomySwitchTests : IDisposable
{
    private readonly ShellHarness _h = new();

    public void Dispose() => _h.Dispose();

    private static DeliveryPaths Paths(FixtureRepo repo) => new(repo.Root);

    private async Task<ShellViewModel> Open(FixtureRepo repo, decimal? cap = 15.00m)
    {
        var shell = _h.Shell(LaunchOptions.Default with { Path = repo.Root, SpendCapUsd = cap });
        await shell.InitializeAsync();
        return shell;
    }

    private void Reload(FixtureRepo repo)
    {
        _h.Watch.Raise(AutonomyConsents.FilePath(Paths(repo)));
        _h.Time.Advance(BoardFeed.DefaultDebounce);
    }

    [Fact]
    public async Task Open_NoConsent_SwitchReadsGuided()
    {
        using var repo = AppFixtures.Live();
        using var shell = await Open(repo);

        Assert.False(shell.Board.IsAutonomous);
        Assert.Equal("How this feature runs: Guided", shell.Board.ModeName);
        Assert.False(shell.Board.Consent.IsOpen);
    }

    [Fact]
    public async Task Open_FeatureConsent_SwitchReadsAutonomous()
    {
        using var repo = AppFixtures.DecidedAlone();
        using var shell = await Open(repo);

        Assert.True(shell.Board.IsAutonomous);
        Assert.Equal("How this feature runs: Autonomous", shell.Board.ModeName);
    }

    [Fact]
    public void Read_ProjectConsentOnly_IsAutonomousOnTheLane_M3_15()
    {
        using var repo = AppFixtures.Live();
        var project = new AutonomyConsent(ConsentScope.Project, null, "Ana", ShellHarness.Now, null);
        Assert.True(AutonomyConsents.Record(Paths(repo), project).IsSuccess);

        var lane = AppFixtures.Read(repo).Active!;

        Assert.Equal(project, lane.Consent); // review F-04 closed: the lane reads the covering consent, as the run does
        Assert.True(BoardDisplay.Lane(lane).Autonomous);
    }

    [Fact]
    public void Read_ProjectConsentAndTheLaneChoseGuided_IsGuided()
    {
        using var repo = AppFixtures.Live();
        Assert.True(AutonomyConsents.Record(Paths(repo), new AutonomyConsent(ConsentScope.Project, null, "Ana", ShellHarness.Now, null)).IsSuccess);
        var spec = AppFixtures.Read(repo).Active!.SpecId;
        Assert.Null(AutonomyConsents.ChooseGuided(Paths(repo), spec));

        var lane = AppFixtures.Read(repo).Active!;

        Assert.Null(lane.Consent);
        Assert.False(BoardDisplay.Lane(lane).Autonomous);
    }

    [Fact]
    public void Read_UnreadableConsentFile_IsGuidedAndTheLaneStillShows()
    {
        using var repo = AppFixtures.DecidedAlone();
        File.WriteAllText(AutonomyConsents.FilePath(Paths(repo)), "not json");

        var snapshot = AppFixtures.Read(repo);

        Assert.NotNull(snapshot.Active);
        Assert.Null(snapshot.Active.Consent);
        Assert.DoesNotContain(snapshot.Problems, p => p.File?.EndsWith(AutonomyConsents.FileName, StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task ChooseAutonomous_OpensTheDialogForTheFeatureWithTheCapAndTheSpend()
    {
        using var repo = AppFixtures.Live();
        using var shell = await Open(repo);

        await shell.Board.ChooseAutonomousCommand.ExecuteAsync(null);

        var dialog = shell.Board.Consent;
        Assert.True(dialog.IsOpen);
        Assert.True(shell.IsModalOpen);
        Assert.Equal("board:autonomous-consent", shell.SceneState);
        Assert.Equal("012", dialog.SpecId);
        Assert.StartsWith("Export invoices as CSV will keep going without waiting for you.", dialog.Intro, StringComparison.Ordinal);
        Assert.Equal("$15.00", dialog.LimitText);
        Assert.Equal("Optional. Leave empty for no limit; if you set one, it stops at that amount and the next feature in line starts. "
            + "$4.68 is spent so far.", dialog.LimitNote);
        Assert.Equal(IdentityCheck.Ready, dialog.Identity);
        Assert.True(dialog.AcceptCommand.CanExecute(null));
        Assert.False(shell.Board.IsAutonomous); // nothing changes until it is accepted
        Assert.Contains(_h.Runner.Runs, r => r.Args == "config --get user.name" && r.Folder == repo.Root);
    }

    [Fact]
    public async Task Accept_RecordsTheFeatureConsentWithGitsNameAndTheDate_AndTheFeedReadsAutonomous()
    {
        using var repo = AppFixtures.Live();
        using var shell = await Open(repo);
        await shell.Board.ChooseAutonomousCommand.ExecuteAsync(null);
        shell.Board.Consent.LimitText = "$20";

        shell.Board.Consent.AcceptCommand.Execute(null);

        Assert.False(shell.Board.Consent.IsOpen);
        Assert.True(shell.Board.IsAutonomous);
        Assert.Equal("board:content", shell.SceneState);
        var recorded = AutonomyConsents.For(Paths(repo), "012");
        Assert.True(recorded.IsSuccess);
        Assert.Equal(new AutonomyConsent(ConsentScope.Feature, "012", "someone", ShellHarness.Now, 20m), recorded.Value);

        Reload(repo);

        Assert.True(shell.Board.IsAutonomous);
        Assert.True(shell.Board.Lane.Display.Autonomous);
    }

    [Fact]
    public async Task Cancel_RecordsNothingAndStaysGuided()
    {
        using var repo = AppFixtures.Live();
        using var shell = await Open(repo);
        await shell.Board.ChooseAutonomousCommand.ExecuteAsync(null);

        shell.Board.Consent.CancelCommand.Execute(null);

        Assert.False(shell.Board.Consent.IsOpen);
        Assert.False(shell.Board.IsAutonomous);
        Assert.False(File.Exists(AutonomyConsents.FilePath(Paths(repo))));
        Assert.Equal("board:content", shell.SceneState);
    }

    [Fact]
    public async Task ChooseGuided_WhileAutonomous_WithdrawsTheConsentWithoutADialog()
    {
        using var repo = AppFixtures.DecidedAlone();
        using var shell = await Open(repo);

        shell.Board.ChooseGuidedCommand.Execute(null);

        Assert.False(shell.Board.Consent.IsOpen);
        Assert.False(shell.Board.IsAutonomous);
        Assert.Null(AutonomyConsents.For(Paths(repo), "012").Value);
        Reload(repo);
        Assert.False(shell.Board.IsAutonomous);
    }

    [Fact]
    public async Task ChooseGuided_SaveFails_StaysAutonomousAndSaysWhy()
    {
        using var repo = AppFixtures.DecidedAlone();
        using var shell = await Open(repo);
        File.WriteAllText(AutonomyConsents.FilePath(Paths(repo)), "not json"); // read again on withdraw: refused, never overwritten

        shell.Board.ChooseGuidedCommand.Execute(null);

        Assert.True(shell.Board.IsAutonomous);
        Assert.Equal(DeliveryCodes.InvalidState, shell.Board.ModeProblem?.Code);
    }

    [Fact]
    public async Task Open_GitHasNoIdentity_PrimaryStaysOffWithTheReason()
    {
        using var repo = AppFixtures.Live();
        _h.Runner.Answer = args => args[0] == "config" ? new ProcessOutcome(1, string.Empty) : new ProcessOutcome(0, string.Empty);
        using var shell = await Open(repo);

        await shell.Board.ChooseAutonomousCommand.ExecuteAsync(null);

        Assert.True(shell.Board.Consent.IdentityMissing);
        Assert.False(shell.Board.Consent.AcceptCommand.CanExecute(null));
        Assert.Equal("board:consent-identity-missing", shell.SceneState);
        Assert.DoesNotContain(_h.Runner.Runs, r => r.Args.StartsWith("config --global", StringComparison.Ordinal) || r.Args.Contains("user.name ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Open_GitCannotStart_PrimaryStaysOffWithTheCode()
    {
        using var repo = AppFixtures.Live();
        _h.Runner.Answer = _ => null;
        using var shell = await Open(repo);

        await shell.Board.ChooseAutonomousCommand.ExecuteAsync(null);

        Assert.True(shell.Board.Consent.IdentityUnreadable);
        Assert.Equal(ShellCodes.GitNotFound, shell.Board.Consent.Problem?.Code);
        Assert.False(shell.Board.Consent.AcceptCommand.CanExecute(null));
    }

    [Fact]
    public async Task Accept_NoLimit_RecordsAConsentWithoutALimit()
    {
        // Owner, 2026-12-10: no spending limit by default; the field is optional and empty is a valid answer.
        using var repo = AppFixtures.Live();
        using var shell = await Open(repo, cap: null);

        await shell.Board.ChooseAutonomousCommand.ExecuteAsync(null);

        Assert.Equal(string.Empty, shell.Board.Consent.LimitText);
        Assert.Null(shell.Board.Consent.LimitError);
        Assert.Equal("No limit", AutonomyText.LimitPlaceholder);
        Assert.True(shell.Board.Consent.AcceptCommand.CanExecute(null));
        shell.Board.Consent.Cancel();
        shell.Board.Consent.Cancel(); // a second cancel (Esc twice) is a no-op
        Assert.False(shell.Board.IsAutonomous);

        await shell.Board.ChooseAutonomousCommand.ExecuteAsync(null);
        shell.Board.Consent.AcceptCommand.Execute(null);

        Assert.True(shell.Board.IsAutonomous);
        var recorded = AutonomyConsents.For(new DeliveryPaths(repo.Root), "012").Value;
        Assert.Equal((ConsentScope.Feature, (decimal?)null), (recorded!.Scope, recorded.SpendLimitUsd));
    }

    [Fact]
    public async Task LimitText_Invalid_ShowsThePlainErrorAndTurnsThePrimaryOff()
    {
        using var repo = AppFixtures.Live();
        using var shell = await Open(repo);
        await shell.Board.ChooseAutonomousCommand.ExecuteAsync(null);

        shell.Board.Consent.LimitText = "0";

        Assert.Equal(AutonomyText.LimitNotPositive, shell.Board.Consent.LimitError);
        Assert.False(shell.Board.Consent.AcceptCommand.CanExecute(null));
        shell.Board.Consent.AcceptCommand.Execute(null);
        Assert.True(shell.Board.Consent.IsOpen);
        Assert.False(File.Exists(AutonomyConsents.FilePath(Paths(repo))));
    }

    [Fact]
    public async Task Accept_FileUnreadable_KeepsTheDialogOpenWithTheCode()
    {
        using var repo = AppFixtures.Live();
        using var shell = await Open(repo);
        await shell.Board.ChooseAutonomousCommand.ExecuteAsync(null);
        File.WriteAllText(AutonomyConsents.FilePath(Paths(repo)), "not json");

        shell.Board.Consent.AcceptCommand.Execute(null);

        Assert.True(shell.Board.Consent.IsOpen);
        Assert.Equal(DeliveryCodes.InvalidState, shell.Board.Consent.Problem?.Code);
        Assert.False(shell.Board.IsAutonomous);
    }

    [Fact]
    public async Task Navigate_AwayFromTheBoard_ClosesTheDialogUnanswered()
    {
        using var repo = AppFixtures.Live();
        using var shell = await Open(repo);
        await shell.Board.ChooseAutonomousCommand.ExecuteAsync(null);

        shell.Navigate(ShellPage.Settings);

        Assert.False(shell.Board.Consent.IsOpen);
        Assert.False(shell.IsModalOpen);
        Assert.False(File.Exists(AutonomyConsents.FilePath(Paths(repo))));
    }

    [Fact]
    public async Task Reload_LaneShowsNoFeature_ClosesTheDialog()
    {
        using var repo = AppFixtures.Live();
        using var shell = await Open(repo);
        await shell.Board.ChooseAutonomousCommand.ExecuteAsync(null);

        File.Delete(Path.Combine(repo.Root, ".kodemancer", "state", "012.json"));
        Reload(repo);

        Assert.False(shell.Board.Consent.IsOpen);
        Assert.Equal("board:no-feature", shell.SceneState);
    }

    [Theory]
    [InlineData("15", 15.0)]
    [InlineData("$15.00", 15.0)]
    [InlineData(" $ 1,000.50 ", 1000.5)]
    [InlineData("4.69", 4.69)]
    public void ParseLimit_Valid_IsTheAmount(string text, double expected) =>
        Assert.Equal(((decimal?)expected, (string?)null), AutonomyConsentViewModel.ParseLimit(text, 4.68m));

    [Theory]
    [InlineData("abc", AutonomyText.LimitNotAnAmount)]
    [InlineData("15.001", AutonomyText.LimitNotAnAmount)]
    [InlineData("1e3", AutonomyText.LimitNotAnAmount)]
    [InlineData("15,50", AutonomyText.LimitNotAnAmount)] // review F-01: not 1550
    [InlineData("1,5", AutonomyText.LimitNotAnAmount)]
    [InlineData("15,5,0", AutonomyText.LimitNotAnAmount)]
    [InlineData("1,00,0", AutonomyText.LimitNotAnAmount)]
    [InlineData(",100", AutonomyText.LimitNotAnAmount)]
    [InlineData("1,000.", AutonomyText.LimitNotAnAmount)]
    [InlineData("$-", AutonomyText.LimitNotAnAmount)]
    [InlineData("0", AutonomyText.LimitNotPositive)]
    [InlineData("-5", AutonomyText.LimitNotPositive)]
    [InlineData("4.68", "The limit must be above the $4.68 already spent.")]
    public void ParseLimit_Invalid_IsAPlainError(string text, string error) =>
        Assert.Equal(((decimal?)null, error), AutonomyConsentViewModel.ParseLimit(text, 4.68m));

    [Fact]
    public void ParseLimit_Empty_IsNoLimitAndNoErrorYet() =>
        Assert.Equal(((decimal?)null, (string?)null), AutonomyConsentViewModel.ParseLimit("  ", 0m));
}
