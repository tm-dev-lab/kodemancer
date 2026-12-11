using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Intake;
using Kodemancer.Core.Git;
using Kodemancer.Hosting.Delivery;
using Kodemancer.Presentation.Intake;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;
using Kodemancer.Presentation.Tests.Shell;

namespace Kodemancer.Presentation.Tests.Intake;

/// <summary>
/// M3-23 (gap2/Intake, IntakeEdges) through the shell: the offer is read without a model call, only Analyze project runs the
/// analysis, the steps and the money show while it runs, Stop keeps what was read, and each edge has its own coded panel.
/// </summary>
public sealed class IntakeViewModelTests : IDisposable
{
    private readonly ShellHarness _h = new();

    private ShellViewModel Shell(FakeIntake intake) => _h.Shell(services: _h.Services with { Intake = intake });

    [Fact]
    public async Task Open_ProjectWithCode_OffersTheAnalysisWithoutRunningIt()
    {
        using var repo = AppFixtures.Ledgerly();
        var intake = new FakeIntake();
        using var shell = Shell(intake);

        await shell.OpenPathAsync(repo.Root);

        Assert.Equal("board:intake-offer", shell.SceneState);
        Assert.Empty(intake.Runs); // opening never spends (owner)
        Assert.Equal("Let Kodemancer get to know ledgerly first", shell.Intake.Title);
        Assert.Equal("you see what it spends while it reads", shell.Intake.SpendSub); // M3-35: no time or cost guessed
        Assert.Contains("3 rule files in .cursor/rules", shell.Intake.NotesSub, StringComparison.Ordinal);
        Assert.Contains("CLAUDE.md", shell.Intake.NotesSub, StringComparison.Ordinal);
        Assert.Equal(string.Empty, shell.Intake.DirtyLine);
        Assert.Equal("ledgerly · new to Kodemancer", shell.Board.Subtitle);
        Assert.Equal([StepState.Done, StepState.Done, StepState.Now], shell.Intake.Checklist.Select(r => r.State));
        Assert.False(Directory.Exists(Path.Combine(repo.Root, ".kodemancer")), "reading the offer writes nothing");
    }

    [Fact]
    public async Task Open_NoAiService_ShowsTheInsetAndAnalyzeIsOff()
    {
        using var repo = AppFixtures.Ledgerly();
        using var shell = Shell(new FakeIntake(ScriptedIntake.None));

        await shell.OpenPathAsync(repo.Root);

        Assert.Equal("board:intake-no-service", shell.SceneState);
        Assert.False(shell.Intake.AnalyzeCommand.CanExecute(null));
        Assert.Equal(StepState.Now, shell.Intake.Checklist[0].State);
        shell.Intake.ConnectServiceCommand.Execute(null);
        Assert.Equal(ShellPage.Settings, shell.Page);
    }

    [Fact]
    public async Task BackFromSettings_AServiceConnected_TheOfferIsReadAgain()
    {
        using var repo = AppFixtures.Ledgerly();
        var intake = new FakeIntake(ScriptedIntake.None);
        using var shell = Shell(intake);
        await shell.OpenPathAsync(repo.Root);
        shell.Intake.ConnectServiceCommand.Execute(null);

        intake.Change = o => o with { Binding = null, Model = ScriptedIntake.SceneModel, Connection = "Anthropic", Priced = true };
        shell.Navigate(ShellPage.Board);
        await shell.Intake.Settled;

        Assert.Equal("board:intake-offer", shell.SceneState);
        Assert.True(shell.Intake.AnalyzeCommand.CanExecute(null));
        Assert.Equal("Anthropic works", shell.Intake.Checklist[0].Sub);
    }

    [Fact]
    public async Task Review_AFeaturePlannedBeforeTheCheck_StillOffersTheSummary()
    {
        using var repo = AppFixtures.Base(); // features in line and ideas
        var paths = new DeliveryPaths(repo.Root);
        File.WriteAllText(paths.ProfileFile, FakeIntake.Profile().Render());
        using var shell = Shell(new FakeIntake());

        await shell.OpenPathAsync(repo.Root);

        Assert.True(shell.Intake.IsReview);
        Assert.DoesNotContain("new to Kodemancer", shell.Board.Subtitle, StringComparison.Ordinal);
        shell.Intake.OpenSummaryCommand.Execute(null);
        Assert.Equal("profile:review", shell.SceneState);
    }

    [Fact]
    public async Task Skip_OpensTheNewFeatureFlyout()
    {
        using var repo = AppFixtures.Ledgerly();
        using var shell = Shell(new FakeIntake());
        await shell.OpenPathAsync(repo.Root);

        shell.Intake.SkipCommand.Execute(null);

        Assert.Equal("board:new-feature", shell.SceneState);
    }

    [Fact]
    public async Task Analyze_ShowsTheStepsAndTheMoney_StopKeepsWhatWasRead()
    {
        using var repo = AppFixtures.Ledgerly();
        var intake = new FakeIntake
        {
            Progress = [new(IntakeStep.FindBuild, 0.12m), new(IntakeStep.ReadNotes, 0.18m), new(IntakeStep.ReadCode, 0.41m)],
        };
        using var shell = Shell(intake);
        await shell.OpenPathAsync(repo.Root);

        var running = shell.Intake.AnalyzeCommand.ExecuteAsync(null);
        _h.Time.Advance(TimeSpan.FromSeconds(112));

        Assert.Equal("board:intake-running", shell.SceneState);
        Assert.Equal([StepState.Done, StepState.Done, StepState.Done, StepState.Now, StepState.Todo], shell.Intake.Steps.Select(s => s.State));
        Assert.Equal("Reading the code, folder by folder", shell.Intake.Steps[3].Text);
        Assert.Equal("1:52 · $0.41 spent", shell.Intake.RunStatus); // M3-35: no limit unless the person set one
        Assert.Equal(0.6, shell.Intake.Progress, 3);

        shell.Intake.StopCommand.Execute(null);
        await running;

        Assert.Equal("board:intake-ended", shell.SceneState);
        Assert.Equal(IntakeText.StoppedTitle, shell.Intake.EndTitle);
        Assert.StartsWith(IntakeCodes.Stopped, shell.Intake.EndCode, StringComparison.Ordinal);
        Assert.Single(intake.Runs);
        Assert.Null(intake.Runs[0].Focus);
    }

    [Fact]
    public async Task Offer_PersonsOwnLimit_IsTheOnlyLimitShown_M3_35()
    {
        using var repo = AppFixtures.Ledgerly();
        var intake = new FakeIntake { Change = o => o with { Cap = 15m }, Progress = [new(IntakeStep.ReadCode, 0.41m)] };
        using var shell = Shell(intake);
        await shell.OpenPathAsync(repo.Root);

        Assert.Equal("it stops at your spending limit of $15.00", shell.Intake.SpendSub);
        var running = shell.Intake.AnalyzeCommand.ExecuteAsync(null);
        Assert.EndsWith("$0.41 spent, limit $15.00", shell.Intake.RunStatus, StringComparison.Ordinal);
        shell.Intake.StopCommand.Execute(null);
        await running;
    }

    [Fact]
    public async Task Analyze_Written_OpensTheSummaryToCheck()
    {
        using var repo = AppFixtures.Ledgerly();
        var intake = new FakeIntake { Writes = FakeIntake.Profile() };
        using var shell = Shell(intake);
        await shell.OpenPathAsync(repo.Root);

        var running = shell.Intake.AnalyzeCommand.ExecuteAsync(null);
        intake.End(IntakeEnd.Written);
        await running;

        Assert.Equal((ShellPage.Profile, "profile:review"), (shell.Page, shell.SceneState));
        Assert.Equal("ledgerly › About this project", shell.Profile.Breadcrumb);
        Assert.Equal("Finished in 3 min 10 s · cost $0.84", shell.Profile.Finished);
        Assert.Equal(0, shell.Profile.Answer);

        shell.Navigate(ShellPage.Board);
        Assert.Equal("board:intake-review", shell.SceneState); // not checked yet: "Open the summary"
    }

    [Fact]
    public async Task Large_OffersOnePartAtATime_ByFileCount_WithNoCost_M3_35()
    {
        using var repo = AppFixtures.Ledgerly();
        var intake = new FakeIntake
        {
            Change = o => o with
            {
                Large = true,
                Parts = [new PartOffer("api", 2140), new PartOffer("web", 3310)],
            },
        };
        using var shell = Shell(intake);
        await shell.OpenPathAsync(repo.Root);

        Assert.Equal("board:intake-large", shell.SceneState);
        Assert.Equal(["api", "web", "Everything"], shell.Intake.Parts.Select(p => p.Name));
        Assert.Equal(["2,140 files", "3,310 files", "2 parts"], shell.Intake.Parts.Select(p => p.Size));
        Assert.Equal("api, 2,140 files", shell.Intake.Parts[0].Spoken);
        Assert.Equal("Analyze api", shell.Intake.AnalyzePartText);

        shell.Intake.ChoosePart(shell.Intake.Parts[1]);
        Assert.Equal([false, true, false], shell.Intake.Parts.Select(p => p.Chosen));
        var running = shell.Intake.AnalyzePartCommand.ExecuteAsync(null);
        intake.End(IntakeEnd.LimitReached, IntakeCodes.LimitReached, 2.00m);
        await running;

        Assert.Equal("web", intake.Runs.Single().Focus);
        Assert.Equal(IntakeText.LimitTitle, shell.Intake.EndTitle);
    }

    [Fact]
    public async Task Open_MergeInProgress_ExplainsAndCheckAgainReadsAgain()
    {
        using var repo = AppFixtures.Ledgerly();
        var mergeHead = Path.Combine(repo.Root, ".git", "MERGE_HEAD");
        File.WriteAllText(mergeHead, new string('0', 40) + "\n");
        var intake = new FakeIntake();
        using var shell = Shell(intake);
        await shell.OpenPathAsync(repo.Root);

        Assert.Equal("board:intake-git-" + GitHealthCodes.MergeInProgress, shell.SceneState);
        Assert.Equal("A merge is not finished in this project", shell.Intake.GitTitle);

        File.Delete(mergeHead);
        shell.Intake.CheckAgainCommand.Execute(null);
        await shell.Intake.Settled;

        Assert.Equal("board:intake-offer", shell.SceneState);
        Assert.Equal(2, intake.Reads);
        Assert.Empty(intake.Runs); // Kodemancer never fixes Git for you, and never analyses on its own
    }

    [Fact]
    public async Task Open_ClonedKodemancerProject_RebuildsFromGitAndSaysWhereThingsStand()
    {
        using var repo = AppFixtures.Base();
        Directory.Delete(Path.Combine(repo.Root, ".kodemancer"), recursive: true);
        using var shell = Shell(new FakeIntake());

        await shell.OpenPathAsync(repo.Root);

        Assert.Equal("board:intake-rebuilt", shell.SceneState);
        Assert.Equal("invoicer already uses Kodemancer", shell.Intake.RebuiltTitle);
        // The fixture's plan commits hold the spec only (no task files), so both features come back with no task yet.
        Assert.Equal(["011 · Rate-limit login attempts · 0/0", "012 · Export invoices as CSV · 0/0"], shell.Intake.RebuiltDetails);
        Assert.Equal(IntakeText.RebuiltNothingRuns, shell.Intake.RebuiltNote);
        Assert.True(File.Exists(new DeliveryPaths(repo.Root).StateFile("012")));

        shell.Intake.OpenBoardCommand.Execute(null);

        Assert.False(shell.Intake.IsVisible);
        Assert.DoesNotContain("intake", shell.SceneState, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Open_Clone_SaysWhatWasDeliveredAndWhatIsHalfDone()
    {
        using var repo = AppFixtures.Clone();
        using var shell = Shell(new FakeIntake());

        await shell.OpenPathAsync(repo.Root);

        Assert.Equal("board:intake-rebuilt", shell.SceneState);
        Assert.Equal("1 feature delivered, 1 half done (2 of 5 tasks)", shell.Intake.RebuiltSummary);
        Assert.Equal(IntakeText.RebuiltRestart, shell.Intake.RebuiltNote);
    }

    [Fact]
    public async Task Open_SummaryNotChecked_OpensTheResultPage()
    {
        using var repo = AppFixtures.LedgerlyProfile();
        using var shell = Shell(new FakeIntake());
        await shell.OpenPathAsync(repo.Root);
        Assert.Equal("board:intake-review", shell.SceneState);

        shell.Intake.OpenSummaryCommand.Execute(null);

        Assert.Equal("profile:review", shell.SceneState);
        Assert.Equal("Read as they are and never changed: AGENTS.md, CLAUDE.md and 3 rule files in .cursor/rules.", shell.Profile.NotesLine);
        Assert.Equal((ProfileText.CommandsTitle(4), 0), (shell.Profile.CommandsTitle, shell.Profile.Answer));
        Assert.Equal(4, shell.Profile.Profile!.Steps.Count);
    }

    [Fact]
    public async Task Open_EmptyCommitAndAnUntrackedFile_KeepsTheNewProjectBoard()
    {
        var root = Directory.CreateTempSubdirectory("km-intake-empty-").FullName;
        try
        {
            LibGit2Sharp.Repository.Init(root);
            using (var git = new LibGit2Sharp.Repository(root))
            {
                var sig = new LibGit2Sharp.Signature("Fixture", "fixture@example.invalid", ShellHarness.Now);
                git.Commit("Initial commit", sig, sig, new LibGit2Sharp.CommitOptions { AllowEmptyCommit = true });
            }
            File.WriteAllText(Path.Combine(root, "todo.md"), "- milk\n"); // as "Create Git repository here" leaves a folder
            using var shell = Shell(new FakeIntake());

            await shell.OpenPathAsync(root);

            Assert.Equal("board:new-project", shell.SceneState); // S4: nothing to analyze yet
        }
        finally
        {
            Kodemancer.Testing.Repos.TempTree.Delete(root);
        }
    }

    public void Dispose() => _h.Dispose();
}
