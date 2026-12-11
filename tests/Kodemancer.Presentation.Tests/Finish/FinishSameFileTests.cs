using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Models;
using Kodemancer.Presentation.Finish;
using Kodemancer.Presentation.Intake;
using Kodemancer.Presentation.Tests.Board;
using Kodemancer.Presentation.Tests.Session;
using Kodemancer.Presentation.Tests.Shell;
using Kodemancer.Testing.Fakes;
using Kodemancer.Testing.Repos;

namespace Kodemancer.Presentation.Tests.Finish;

/// <summary>
/// M3-39 (gap3/SameFile 1-6): "you and the AI changed the same file" on the Delivery page. The mockups' words; one choice for all
/// files and a choice per file; the answer saved through Hosting, then the feature's run started; the steps while it is applied;
/// the delivered page's Restore. The app never answers by itself.
/// </summary>
public sealed class FinishSameFileTests
{
    private sealed class Harness
    {
        public List<(IReadOnlyDictionary<string, SameFileChoice> Choices, string? Shown)> Answers { get; } = [];

        public Result<SameFileState, PresentationError>? AnswerResult { get; set; }

        public List<string> Restores { get; } = [];

        public Func<string, Result<FileBackup, PresentationError>>? RestoreResult { get; set; }

        public FinishViewModel Create(Kodemancer.Presentation.Session.IUiDispatcher dispatcher, ManualTimeProvider time) =>
            new(new FinishDeps(dispatcher, time, new FakeClipboard(), new FakeLauncher(), _ => 15.00m,
                (_, _) => new PresentationError("unused", "no check here"))
            {
                AnswerSameFile = (root, spec, choices, shown) =>
                {
                    Answers.Add((choices, shown));
                    return AnswerResult ?? new SameFileState("x", SameFileSource.Uncommitted, "t", "b", [], SameFileStage.Answered, DateTimeOffset.UnixEpoch);
                },
                RestoreBackup = (root, spec, id) =>
                {
                    Restores.Add(id);
                    return RestoreResult?.Invoke(id) ?? new PresentationError(BackupCodes.NotFound, "none");
                },
            });
    }

    private static async Task<FinishViewModel> Shown(Harness h, QueuedDispatcher ui, FixtureRepo repo)
    {
        var vm = h.Create(ui, new ManualTimeProvider(new DateTimeOffset(2026, 12, 10, 16, 48, 0, TimeSpan.Zero)));
        vm.Shown = FinishPageKind.Delivery;
        vm.Follow(repo.Root, AppFixtures.Read(repo));
        await ui.DrainUntil(() => vm.State == FinishState.Content, "the feature shown");
        return vm;
    }

    [Fact]
    public async Task Asked_OneFile_PageHasTheMockupsWords_M3_39()
    {
        using var repo = AppFixtures.FinalMet();
        SameFileScene.Ask(repo.Root, "012");
        using var ui = new QueuedDispatcher();
        using var vm = await Shown(new Harness(), ui, repo);

        var page = vm.Delivery!;
        Assert.Equal(DeliveryStage.SameFile, page.Stage);
        Assert.Equal("Export invoices as CSV is ready", page.Headline);
        Assert.Equal("Waiting for you", page.SameFileBadge);
        Assert.Equal("Every goal is met. It goes into your project as soon as you answer the question on the right.", page.Lede);
        Assert.Equal(3, page.CardTiles.Count); // no "left to do" while it waits (frame 1)
        Assert.False(page.Proven);
        Assert.Null(page.Command);
        Assert.Equal(string.Empty, page.Code);
        var card = page.SameFile!;
        Assert.Equal("You changed README.md while I was working, and I changed it too.", card.Question);
        Assert.Equal("Which version should go into your project? Nothing is lost: the version you don't keep is saved in a backup you can restore.", card.Which);
        Assert.Equal("Join both: I combine your change and mine, then check every goal again.", card.JoinHint);
        Assert.True(card.CanJoinAll);
        Assert.True(card.CanSeeDifferences);
        Assert.False(card.HasAskedAgain);
        Assert.Equal("delivery:same-file", vm.DeliveryWord);
        Assert.True(vm.JoinAllCommand.CanExecute(null));
    }

    [Fact]
    public async Task SeeTheDifferences_ShowsEachSidesAddedLines_AndWhatJoinKeeps_M3_39()
    {
        using var repo = AppFixtures.FinalMet();
        SameFileScene.Ask(repo.Root, "012");
        using var ui = new QueuedDispatcher();
        using var vm = await Shown(new Harness(), ui, repo);

        vm.ToggleDifferencesCommand.Execute(null);

        Assert.Equal("delivery:same-file-differences", vm.DeliveryWord);
        var row = vm.Delivery!.SameFile!.Only!;
        Assert.Equal("README.md, the part you both changed", row.DiffHeading);
        Assert.Equal([new DiffLine("• Send a reminder when an invoice is late", DiffMark.Added)], row.MineLines.Where(l => l.IsAdded));
        Assert.Contains(new DiffLine("• Download all invoices as a CSV file", DiffMark.Added), row.AiLines);
        Assert.Contains(new DiffLine("## Exporting invoices", DiffMark.Added), row.AiLines);
        Assert.Contains(new DiffLine("• Track who has paid", DiffMark.Same), row.MineLines); // the lines around the change
        Assert.Equal("Join both keeps your new line and my 5 new lines.", row.JoinKeeps);
        Assert.Equal("• Send a reminder when an invoice is late, added", row.MineLines.Single(l => l.IsAdded).AutomationName);
    }

    [Theory]
    [InlineData(SameFileChoice.Join)]
    [InlineData(SameFileChoice.KeepMine)]
    [InlineData(SameFileChoice.KeepAi)]
    public async Task OneChoiceForAll_SavesTheAnswerForTheQuestionShown_ThenStartsTheRun_M3_39(SameFileChoice choice)
    {
        using var repo = AppFixtures.FinalMet();
        var q = SameFileScene.Ask(repo.Root, "012", SameFileScene.ThreeFiles);
        using var ui = new QueuedDispatcher();
        var h = new Harness();
        using var vm = await Shown(h, ui, repo);
        var started = new List<string>();
        vm.CheckFinalAgain = spec =>
        {
            started.Add(spec);
            return null;
        };

        var command = choice switch
        {
            SameFileChoice.Join => vm.JoinAllCommand,
            SameFileChoice.KeepMine => vm.KeepMineAllCommand,
            _ => vm.KeepAiAllCommand,
        };
        await ui.DrainUntil(command.ExecuteAsync(null), "the answer");

        var (choices, shown) = Assert.Single(h.Answers);
        Assert.Equal(q.Id, shown);
        Assert.Equal(SameFileScene.ThreeFiles.Order(StringComparer.Ordinal), choices.Keys.Order(StringComparer.Ordinal));
        Assert.All(choices.Values, c => Assert.Equal(choice, c));
        Assert.Equal(["012"], started);
        Assert.Equal(string.Empty, vm.SameFileOutcome);
    }

    [Fact]
    public async Task SeveralFiles_ChooseForEachFile_UsesThoseChoices_M3_39()
    {
        using var repo = AppFixtures.FinalMet();
        SameFileScene.Ask(repo.Root, "012", SameFileScene.ThreeFiles);
        using var ui = new QueuedDispatcher();
        var h = new Harness();
        using var vm = await Shown(h, ui, repo);
        vm.CheckFinalAgain = _ => null;
        var card = vm.Delivery!.SameFile!;

        Assert.Equal("You changed 3 files while I was working, and I changed them too.", card.Question);
        Assert.Equal("Which versions should go into your project? Nothing is lost: every version you don't keep is saved in a backup you can restore.", card.Which);
        Assert.Equal("Join both: I combine your change and mine in all 3 files, then check every goal again.", card.JoinHint);
        Assert.False(card.CanSeeDifferences); // per file, behind Show details
        Assert.Equal("Show details · choose for each file", vm.PerFileText);

        vm.TogglePerFileCommand.Execute(null);
        Assert.Equal("Hide details · choose for each file", vm.PerFileText);
        Assert.Equal("delivery:same-file-per-file", vm.DeliveryWord);
        Assert.Equal(3, vm.SameFileRows.Count);
        Assert.All(vm.SameFileRows, r => Assert.True(r.IsJoin)); // recommended, already chosen
        vm.SameFileRows[1].ChooseMineCommand.Execute(null);
        vm.SameFileRows[2].ChooseAiCommand.Execute(null);
        Assert.Equal("web/src/InvoiceList.tsx, Keep mine", vm.SameFileRows[1].AutomationName);
        await ui.DrainUntil(vm.UseChoicesCommand.ExecuteAsync(null), "the answer");

        var (choices, _) = Assert.Single(h.Answers);
        Assert.Equal(SameFileChoice.Join, choices["README.md"]);
        Assert.Equal(SameFileChoice.KeepMine, choices["web/src/InvoiceList.tsx"]);
        Assert.Equal(SameFileChoice.KeepAi, choices["web/src/invoices.css"]);
    }

    [Theory]
    [InlineData(SameFileCodes.Changed, "Your files changed while you were choosing. Look at the question again.")]
    [InlineData(DeliveryCodes.LockHeld, "Your answer was not saved. Nothing was changed.")]
    public async Task AnswerRefused_SaysSoWithItsCode_AndStartsNothing_M3_39(string code, string words)
    {
        using var repo = AppFixtures.FinalMet();
        SameFileScene.Ask(repo.Root, "012");
        using var ui = new QueuedDispatcher();
        var h = new Harness { AnswerResult = new PresentationError(code, "refused") };
        using var vm = await Shown(h, ui, repo);
        var started = new List<string>();
        vm.CheckFinalAgain = spec =>
        {
            started.Add(spec);
            return null;
        };

        await ui.DrainUntil(vm.KeepMineAllCommand.ExecuteAsync(null), "the answer");

        Assert.Empty(started);
        Assert.Equal(words, vm.SameFileOutcome);
        Assert.Equal(FinishText.Code(code), vm.SameFileCode);
    }

    [Fact]
    public async Task RunNotStarted_TheAnswerWaits_AndSaysSo_M3_39()
    {
        using var repo = AppFixtures.FinalMet();
        SameFileScene.Ask(repo.Root, "012");
        using var ui = new QueuedDispatcher();
        using var vm = await Shown(new Harness(), ui, repo);
        vm.CheckFinalAgain = _ => new PresentationError("run_busy", "a run is live");

        await ui.DrainUntil(vm.JoinAllCommand.ExecuteAsync(null), "the answer");

        Assert.Equal("Your answer is saved. It is used as soon as the feature can run again.", vm.SameFileOutcome);
        Assert.Equal(FinishText.Code("run_busy"), vm.SameFileCode);
        Assert.Equal(string.Empty, vm.CheckOutcome); // never Check again's words
    }

    [Fact]
    public async Task Applying_ShowsFrameFivesWordsAndSteps_AndGoOnWhenNoRunHoldsIt_M3_39()
    {
        using var repo = AppFixtures.FinalMet();
        SameFileScene.Ask(repo.Root, "012", moment: SameFileScene.Moment.Applying);
        using var ui = new QueuedDispatcher();
        using var vm = await Shown(new Harness(), ui, repo);
        var started = new List<string>();
        vm.CheckFinalAgain = spec =>
        {
            started.Add(spec);
            return null;
        };

        var page = vm.Delivery!;
        Assert.Equal("Delivering", page.SameFileBadge);
        Assert.Equal("Every goal is met. It goes into your project once the joined file passes every check.", page.Lede);
        Assert.Equal("Joining your change with mine… then checking every goal again", page.SameFile!.Applying);
        Assert.Equal("You chose Join both for README.md. You can keep working; nothing else in your project is touched.", page.SameFile.YouChose);
        Assert.Equal(
            [
                new SameFileStep("Your version of README.md is saved in a backup", StepState.Done),
                new SameFileStep("Joining both changes in README.md", StepState.Now),
                new SameFileStep("Checking every goal again", StepState.Todo),
                new SameFileStep("Putting it into your project", StepState.Todo),
            ], page.SameFile.Steps);
        Assert.Equal("delivery:same-file-applying", vm.DeliveryWord);
        Assert.False(vm.JoinAllCommand.CanExecute(null)); // answered: nothing to choose
        Assert.True(page.CanGoOn);

        vm.GoOnCommand.Execute(null);
        Assert.Equal(["012"], started);
    }

    [Fact]
    public async Task Delivered_SaysWhatWasDone_AndRestorePutsYourVersionBack_M3_39()
    {
        using var repo = AppFixtures.FinalMet();
        SameFileScene.Ask(repo.Root, "012", moment: SameFileScene.Moment.Delivered);
        using var ui = new QueuedDispatcher();
        var h = new Harness();
        using var vm = await Shown(h, ui, repo);

        var page = vm.Delivery!;
        Assert.Equal(DeliveryStage.Delivered, page.Stage);
        Assert.Equal("Export invoices as CSV is in your project", page.Headline);
        Assert.Equal("I joined your change and mine in README.md and checked every goal again. Nothing was pushed to GitHub or any other server.", page.Lede);
        var line = Assert.Single(page.Restores);
        Assert.Equal("Your version of README.md is saved in a backup — ", line.Text);
        Assert.Equal("Restore your version of README.md", line.RestoreName);
        h.RestoreResult = id => line.Backup with { RestoredAt = DateTimeOffset.UnixEpoch };

        await ui.DrainUntil(vm.RestoreCommand.ExecuteAsync(line), "the restore");

        Assert.Equal([line.Id], h.Restores);
        Assert.Equal("Your version of README.md is back in your project.", vm.SameFileOutcome);
    }

    [Fact]
    public async Task RestoreRefused_DamagedBackup_SaysNothingChanged_M3_39()
    {
        using var repo = AppFixtures.FinalMet();
        SameFileScene.Ask(repo.Root, "012", moment: SameFileScene.Moment.Delivered, choice: SameFileChoice.KeepMine);
        using var ui = new QueuedDispatcher();
        var h = new Harness { RestoreResult = _ => new PresentationError(BackupCodes.Damaged, "sha differs") };
        using var vm = await Shown(h, ui, repo);

        var line = Assert.Single(vm.Delivery!.Restores);
        Assert.Equal("My version of README.md is saved in a backup — ", line.Text); // Keep mine: the AI's version is the one not kept
        Assert.Equal("I used your version of README.md and checked every goal again. Nothing was pushed to GitHub or any other server.", vm.Delivery.Lede);
        await ui.DrainUntil(vm.RestoreCommand.ExecuteAsync(line), "the restore");

        Assert.Equal("This backup no longer reads back exactly, so it was not put back. Nothing was changed.", vm.SameFileOutcome);
        Assert.Equal(FinishText.Code(BackupCodes.Damaged), vm.SameFileCode);
    }
}
