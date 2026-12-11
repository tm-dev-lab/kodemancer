using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Presentation.Finish;
using Kodemancer.Presentation.Intake;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;
using Kodemancer.Presentation.Tests.Session;
using Kodemancer.Presentation.Tests.Shell;
using Kodemancer.Testing.Fakes;
using Kodemancer.Testing.Repos;

namespace Kodemancer.Presentation.Tests.Finish;

/// <summary>
/// M3-39 (gap3/SameFile 1-7): the pure projections of the same-file question (Autonomous says it never answers it, a file that
/// cannot be joined, asked again, the steps) and Needs you (frame 7's row, navigation line, breadcrumb and panel).
/// </summary>
public sealed class SameFileDisplayTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 10, 16, 42, 0, TimeSpan.Zero);

    private static SameFileEntry Entry(string path, bool binary = false, bool removed = false, SameFileChoice? choice = null) =>
        new(path, removed ? null : new FileVersion("m", 1), new FileVersion("a", 1), new FileVersion("b", 1)) { Binary = binary, Choice = choice };

    private static SameFileQuestion Question(SameFileStage stage, params SameFileEntry[] files) =>
        new(new SameFileState("q1", SameFileSource.Uncommitted, "t", "b", files, stage, At) { AnsweredAt = At.AddMinutes(1) },
            new Dictionary<string, SameFileDiff>());

    [Fact]
    public void Card_Autonomous_SaysItNeverChoosesThis_M3_39()
    {
        var card = SameFileDisplay.Card(Question(SameFileStage.Asked, Entry("README.md")), [], null, autonomous: true)!;

        Assert.Equal("Which version should go into your project? Nothing is lost: the version you don't keep is saved in a backup you can restore. "
            + "Autonomous never chooses this for you, because it is your work.", card.Which);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Card_FileThatCannotBeJoined_OffersOnlyTheTwoVersions_M3_39(bool binary, bool removed)
    {
        var card = SameFileDisplay.Card(Question(SameFileStage.Asked, Entry("logo.png", binary, removed)), [], null, autonomous: false)!;

        Assert.False(card.CanJoinAll);
        Assert.Equal("This file can't be joined. Keep one of the two versions.", card.JoinHint);
        Assert.Equal(string.Empty, card.Files[0].JoinKeeps);
        Assert.Null(new SameFileChoiceRow(card.Files[0]).Choice); // nothing chosen for the person
    }

    [Theory]
    [InlineData(SameFileCodes.Changed, "Your files changed after you answered, so nothing was changed. Choose again.")]
    [InlineData(SameFileCodes.JoinFailed, "I could not join the two changes, so nothing was changed. Choose again.")]
    [InlineData(SameFileCodes.JoinUnavailable, "No AI service is ready to join the two changes, so nothing was changed. Choose again.")]
    [InlineData(SameFileCodes.JoinWithheld, "A version seems to hold a password or key, so I did not send it to the AI and nothing was changed. Keep one version.")]
    [InlineData(SameFileCodes.JoinTooLarge, "This file is too large to join, so nothing was changed. Keep one version.")]
    [InlineData(SameFileCodes.JoinNotText, "This file is not plain text I can join, so nothing was changed. Keep one version.")]
    public void Card_AskedAgain_SaysWhyInPlainWords_CodeApart_M3_39(string code, string words)
    {
        var q = Question(SameFileStage.Asked, Entry("README.md"));
        var card = SameFileDisplay.Card(q with { State = q.State with { AskedAgain = code } }, [], null, autonomous: false)!;

        Assert.Equal(words, card.AskedAgain);
        Assert.Equal(FinishText.Code(code), card.Code);
        Assert.DoesNotContain(code, card.AskedAgain, StringComparison.Ordinal);
    }

    [Fact]
    public void Card_FeatureWithoutFinalCheck_NeverSaysEveryGoalIsCheckedAgain_M3_39()
    {
        var asked = SameFileDisplay.Card(Question(SameFileStage.Asked, Entry("README.md")), [], final: null, autonomous: false)!;
        var q = Question(SameFileStage.Answered, Entry("README.md", choice: SameFileChoice.KeepMine));
        var applying = SameFileDisplay.Card(q, [], final: null, autonomous: false)!;
        var delivered = q.State with { Stage = SameFileStage.Delivered };

        Assert.Equal("Join both: I combine your change and mine.", asked.JoinHint);
        Assert.Equal(string.Empty, asked.ThenCheck);
        Assert.Equal("Putting your version in…", applying.Applying);
        Assert.DoesNotContain(applying.Steps, step => step.Text == SameFileText.StepChecking);
        Assert.Equal("The work is finished. It goes into your project with your choice.", SameFileText.DeliveringBody(q.State, checks: false));
        Assert.Equal("The work is finished. It goes into your project as soon as you answer the question on the right.", SameFileText.Waiting(checks: false));
        Assert.DoesNotContain("check", SameFileText.DeliveredLede(delivered, checks: false), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Restores_FileReplacedWithoutAQuestion_OfferedForThatDelivery_AppFilesNever_M3_39()
    {
        var key = FileBackups.DeliveryKey("0123456789abcdef0123456789abcdef01234567");
        FileBackup[] backups =
        [
            new(key + "-1", "build.log", BackupKind.Replaced, "s1", 3, At, key, Shown: true),
            new(key + "-2", ".kodemancer/state/x.json", BackupKind.Replaced, "s2", 3, At, key, Shown: false),
            new("delivery-other-1", "old.log", BackupKind.Replaced, "s3", 3, At, "delivery-other", Shown: true),
        ];

        var line = Assert.Single(SameFileDisplay.Restores(null, backups, "0123456789abcdef0123456789abcdef01234567"));

        Assert.Equal("Your version of build.log is saved in a backup — ", line.Text);
        Assert.Equal("Restore your version of build.log", line.RestoreName);
    }

    [Fact]
    public void Restores_StagedCopyAndWorkingVersion_EachSaysWhichItIs_M3_39()
    {
        var key = FileBackups.DeliveryKey("0123456789abcdef0123456789abcdef01234567");
        FileBackup[] backups =
        [
            new(key + "-1", "README.md", BackupKind.Replaced, "s1", 3, At, key, Shown: true),
            new(key + "-2", "README.md", BackupKind.Staged, "s2", 3, At, key, Shown: true),
        ];

        var lines = SameFileDisplay.Restores(null, backups, "0123456789abcdef0123456789abcdef01234567");

        Assert.Equal(["Your version of README.md is saved in a backup — ", "Your staged version of README.md is saved in a backup — "], lines.Select(l => l.Text));
        Assert.Equal("Restore your staged version of README.md", lines[1].RestoreName);
    }

    [Fact]
    public void Steps_KeepTheAisWithNothingToCheck_SavesThenPuts_M3_39()
    {
        var q = Question(SameFileStage.Answered, Entry("README.md", choice: SameFileChoice.KeepAi)).State;

        Assert.False(q.ChecksAgain);
        Assert.Equal("Putting my version into your project…", SameFileText.Applying(q));
        Assert.Equal("Every goal is met. It goes into your project now, as it was proven.", SameFileText.DeliveringBody(q));
        Assert.Equal(
            [new SameFileStep("Your version of README.md is saved in a backup", StepState.Now), new SameFileStep("Putting it into your project", StepState.Todo)],
            SameFileDisplay.Steps(q, [], null));
    }

    [Fact]
    public void Steps_AppliedAndCheckedAfterTheAnswer_OnlyPuttingIsLeft_M3_39()
    {
        var q = Question(SameFileStage.Applied, Entry("README.md", choice: SameFileChoice.KeepMine)).State;
        var final = new FinalVerificationState(FinalVerificationStatus.Passed, "met", [], [], At.AddMinutes(3));

        Assert.Equal([StepState.Done, StepState.Done, StepState.Now], SameFileDisplay.Steps(q, [], final).Select(s => s.State));
        Assert.Equal("My version of README.md is saved in a backup", SameFileDisplay.Steps(q, [], final)[0].Text);
    }

    [Fact]
    public void Choices_Mixed_SayYouChoseForEachFile_M3_39()
    {
        var q = Question(SameFileStage.Answered, Entry("a.md", choice: SameFileChoice.Join), Entry("b.md", choice: SameFileChoice.KeepAi)).State;

        Assert.Equal("Using your choices… then checking every goal again", SameFileText.Applying(q));
        Assert.Equal("You chose for each file. You can keep working; nothing else in your project is touched.", SameFileText.YouChose(q));
        Assert.Equal("Every version you don't keep is saved in a backup", SameFileText.StepSaved(q));
        Assert.Equal("Joining both changes in a.md", SameFileText.StepJoining(q));
    }

    [Fact]
    public void LineDiff_CrlfAndLf_SameLines_NoChange_M3_39()
    {
        Assert.Equal(new SideChange([], 0, 0), LineDiff.Side("a\r\nb\r\n", "a\nb\n"));
        var removed = LineDiff.Side("a\nb\nc\n", "a\nc\n")!;
        Assert.Equal((0, 1), (removed.Added, removed.Removed));
        Assert.Contains(new DiffLine("b", DiffMark.Removed), removed.Lines);
    }

    [Fact]
    public void NeedsYou_SameFile_RowNavAndPanel_AreFrameSeven_M3_39()
    {
        using var repo = AppFixtures.FinalMet();
        SameFileScene.Ask(repo.Root, "012");
        var snapshot = AppFixtures.Read(repo, AppFixtures.Options(lockAlive: false));

        var item = Assert.Single(NeedsYouList.Build(snapshot, []), i => i.Kind == WaitKind.SameFile);
        Assert.Equal("You and the AI changed the same file", item.Title);
        Assert.Equal("Same file changed · README.md", item.Nav);
        Assert.Equal("Export invoices as CSV", item.Feature);
        Assert.False(item.PausedHere);
        var panel = new DecisionPanelViewModel(item, repo.Root, (_, _, _, _, _, _) => null, new FakeLauncher());
        Assert.Equal("You changed README.md while I was working, and I changed it too.", panel.Title);
        Assert.Equal(SameFileText.WhichOne, panel.Body); // Guided: no Autonomous sentence
        Assert.Equal(["Join both", "Keep mine", "Keep the AI's"], new[] { panel.PrimaryText, panel.SecondaryText, panel.ThirdText });
        Assert.True(panel.SameFileCanJoin);
        Assert.Equal("Join both: I combine your change and mine, then check every goal again.", panel.Aside);

        var opened = new List<(string, string)>();
        panel.OpenPage += (spec, option) => opened.Add((spec, option));
        panel.PrimaryActionCommand.Execute(null);
        panel.SeeDifferencesCommand.Execute(null);
        Assert.Equal([("012", DecisionPanelViewModel.SameFileJoinOption), ("012", DecisionPanelViewModel.SameFileDifferencesOption)], opened);
    }

    [Fact]
    public void NeedsYou_SeveralFiles_NavCountsThem_M3_39()
    {
        using var repo = AppFixtures.FinalMet();
        SameFileScene.Ask(repo.Root, "012", SameFileScene.ThreeFiles);
        var item = Assert.Single(NeedsYouList.Build(AppFixtures.Read(repo, AppFixtures.Options(lockAlive: false)), []), i => i.Kind == WaitKind.SameFile);

        Assert.Equal("Same files changed · 3 files", item.Nav);
        Assert.Equal("You changed 3 files while I was working, and I changed them too.",
            new DecisionPanelViewModel(item, repo.Root, (_, _, _, _, _, _) => null, new FakeLauncher()).Title);
    }

    [Fact]
    public void NeedsYou_Answered_IsNoLongerListed_M3_39()
    {
        using var repo = AppFixtures.FinalMet();
        SameFileScene.Ask(repo.Root, "012", moment: SameFileScene.Moment.Applying);

        Assert.DoesNotContain(NeedsYouList.Build(AppFixtures.Read(repo, AppFixtures.Options(lockAlive: false)), []), i => i.Kind == WaitKind.SameFile);
    }

    [Fact]
    public async Task NeedsYou_RowMetaAndBreadcrumb_AreFrameSeven_M3_39()
    {
        using var repo = AppFixtures.FinalMet();
        SameFileScene.Ask(repo.Root, "012");
        var time = new ManualTimeProvider(SameFileScene.WaitingSince.AddMinutes(6));
        var vm = new NeedsYouViewModel(new NeedsYouServices(time, new InlineDispatcher(), new FakeClipboard(), new FakeLauncher(),
            (_, d) => Task.FromResult(new Kodemancer.Core.Permissions.ResolveResult(Kodemancer.Core.Permissions.ResolveStatus.Resolved, d)),
            (_, _, _, _, _, _) => null, (_, _, _, _) => null));

        vm.Apply(new ProjectView("invoicer", repo.Root, ProjectPhase.Ready, AppFixtures.Read(repo, AppFixtures.Options(lockAlive: false)), null), []);
        await Task.CompletedTask;

        var row = Assert.Single(vm.Rows, r => r.Kind == WaitKind.SameFile);
        Assert.Equal("ready, waits for you · Export invoices as CSV · waiting 6 min", row.Meta);
        vm.Select(row.Key);
        Assert.Equal("Export invoices as CSV › Delivery", vm.Page.Breadcrumb);
        Assert.Equal("samefile", vm.Page.Word);
    }
}
