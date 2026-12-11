using Kodemancer.Core.Delivery.Events;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Models;
using Kodemancer.Presentation.Finish;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;
using Kodemancer.Presentation.Tests.Session;
using Kodemancer.Presentation.Tests.Shell;
using Kodemancer.Testing.Fakes;
using Kodemancer.Testing.Repos;

namespace Kodemancer.Presentation.Tests.Finish;

/// <summary>M3-13: the pages' view model with a UI thread that queues work (not inline): reads, Check again, Copy, Save.</summary>
public sealed class FinishViewModelTests
{
    private sealed class Harness
    {
        public FakeClipboard Clipboard { get; } = new();

        /// <summary>A clipboard that refuses (another app holds it), in place of <see cref="Clipboard"/>.</summary>
        public IClipboard? Refusing { get; set; }

        public FakeLauncher Launcher { get; } = new();

        public ManualTimeProvider Time { get; } = new(new DateTimeOffset(2026, 12, 10, 17, 0, 0, TimeSpan.Zero));

        public Func<string, string, Result<HandoffState, PresentationError>> Check { get; set; } =
            (_, _) => new PresentationError("x", "no check in this test");

        public List<string> FixPanels { get; } = [];

        public FinishViewModel Create(Kodemancer.Presentation.Session.IUiDispatcher dispatcher) =>
            new(new FinishDeps(dispatcher, Time, Refusing ?? Clipboard, Launcher, _ => 15.00m, (root, spec) => Check(root, spec), spec =>
            {
                FixPanels.Add(spec);
                return null;
            }));
    }

    private static async Task<FinishViewModel> Shown(Harness h, QueuedDispatcher ui, FixtureRepo repo, FinishPageKind page)
    {
        var vm = h.Create(ui);
        vm.Shown = page;
        vm.Follow(repo.Root, AppFixtures.Read(repo));
        await ui.DrainUntil(() => vm.State == FinishState.Content, "the feature shown");
        return vm;
    }

    [Fact]
    public async Task Follow_FinalCheckDue_Rerunning_EventsMoveTheSteps_AnnouncedOnce()
    {
        using var repo = AppFixtures.Final();
        using var ui = new QueuedDispatcher();
        var h = new Harness();
        using var vm = await Shown(h, ui, repo, FinishPageKind.FinalCheck);
        Assert.Equal("final-check:rerunning", vm.FinalCheckWord);
        var announced = new List<string>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(FinishViewModel.Announcement))
                announced.Add(vm.Announcement);
        };

        vm.OnDelivery(new ProofEntryStarted("012", null, 0, false));
        vm.OnDelivery(new ProofEntryFinished("012", null, 0, false, "passed", 0));
        vm.OnDelivery(new ProofEntryFinished("011", null, 1, false, "passed", 0)); // another feature

        Assert.Equal(RowState.Passed, vm.FinalCheck!.Rerun[0].State);
        Assert.Empty(announced); // F-02: the step is said in the Final check's own live region, not the shared one
        Assert.Equal(vm.FinalCheck.Rerun[0].AutomationName, vm.RerunAnnouncement);
    }

    [Fact]
    public async Task Follow_FixWaiting_AsksForM3_10sPanel()
    {
        using var repo = AppFixtures.FinalFixWaiting();
        using var ui = new QueuedDispatcher();
        var h = new Harness();
        using var vm = await Shown(h, ui, repo, FinishPageKind.FinalCheck);

        Assert.Equal("final-check:fix-waiting", vm.FinalCheckWord);
        Assert.Equal(["012"], h.FixPanels);
    }

    [Fact]
    public async Task CheckAgain_StillInTheWay_SaysSo_NothingChangesOffTheUiThread()
    {
        using var repo = AppFixtures.FinalFallback();
        using var ui = new QueuedDispatcher();
        var h = new Harness { Check = (_, _) => new HandoffState(HandoffCodes.FilesInTheWay, "d", null, DateTimeOffset.UnixEpoch) };
        using var vm = await Shown(h, ui, repo, FinishPageKind.Delivery);
        Assert.True(vm.CheckAgainCommand.CanExecute(null));

        var check = vm.CheckAgainCommand.ExecuteAsync(null); // the click itself is on the UI thread
        Assert.Equal(FinishText.Checking, vm.CheckAgainText);
        var offUi = new List<string?>();
        vm.PropertyChanged += (_, e) =>
        {
            if (!ui.OnUiThread)
                offUi.Add(e.PropertyName);
        };
        await ui.DrainUntil(check, "the check");

        Assert.Empty(offUi);
        Assert.Equal((FinishText.StillInTheWay, "Code: checkout_files_in_the_way"), (vm.CheckOutcome, vm.CheckCode));
        Assert.False(vm.IsChecking);
    }

    [Fact]
    public async Task CheckAgain_Delivered_ThePageTurns_ProofMomentOnce()
    {
        using var repo = AppFixtures.FinalFallback();
        using var ui = new QueuedDispatcher();
        var state = Path.Combine(repo.Root, ".kodemancer", "state", "012.json");
        var h = new Harness
        {
            Check = (_, _) =>
            {
                File.WriteAllText(state, File.ReadAllText(state).Replace("checkout_files_in_the_way", "advanced_checkout", StringComparison.Ordinal));
                return new HandoffState(HandoffCodes.AdvancedCheckout, "d", null, DateTimeOffset.UnixEpoch);
            },
        };
        using var vm = await Shown(h, ui, repo, FinishPageKind.Delivery);
        var moments = 0;
        vm.ProofMoment += () => moments++;

        await ui.DrainUntil(vm.CheckAgainCommand.ExecuteAsync(null), "the check and its reread");
        await ui.DrainUntil(() => vm.DeliveryWord == "delivery:delivered", "the page turns");

        Assert.Equal(1, moments);
        Assert.Equal(string.Empty, vm.CheckOutcome);
        Assert.Equal("Export invoices as CSV is in your project", vm.Announcement);
    }

    [Fact]
    public async Task CheckAgain_ComingBackAfterAnotherFeatureOpened_IsDropped()
    {
        using var repo = AppFixtures.FinalFallback();
        using var ui = new QueuedDispatcher();
        using var gate = new ManualResetEventSlim();
        var h = new Harness
        {
            Check = (_, _) =>
            {
                gate.Wait();
                return new PresentationError("handoff_git_failed", "late");
            },
        };
        using var vm = await Shown(h, ui, repo, FinishPageKind.Delivery);

        var check = vm.CheckAgainCommand.ExecuteAsync(null);
        var other = vm.OpenAsync(repo.Root, "011");
        gate.Set();
        await ui.DrainUntil(check, "the late check");
        await ui.DrainUntil(other, "011 shown");

        Assert.Equal("011", vm.SpecId);
        Assert.Equal(string.Empty, vm.CheckOutcome);
        Assert.False(vm.IsChecking);
    }

    [Fact]
    public async Task CheckAgain_SeamThrows_IsCoded_NeverLeftBusy()
    {
        using var repo = AppFixtures.FinalFallback();
        using var ui = new QueuedDispatcher();
        var h = new Harness { Check = (_, _) => throw new IOException("disk") };
        using var vm = await Shown(h, ui, repo, FinishPageKind.Delivery);

        await ui.DrainUntil(vm.CheckAgainCommand.ExecuteAsync(null), "the check");

        Assert.Equal((FinishText.CheckFailed, FinishText.Code(FinishViewModel.CheckFailedCode)), (vm.CheckOutcome, vm.CheckCode));
        Assert.False(vm.IsChecking);
    }

    [Fact]
    public async Task Copy_CopiesTheCommandVerbatim_OpenFolder_OpensTheProject()
    {
        using var repo = AppFixtures.FinalFallback();
        using var ui = new QueuedDispatcher();
        var h = new Harness();
        using var vm = await Shown(h, ui, repo, FinishPageKind.Delivery);

        vm.CopyCommandCommand.Execute(null);
        vm.OpenFolderCommand.Execute(null);

        Assert.Equal(["git switch main; if ($?) { git merge --ff-only kodemancer/012 }"], h.Clipboard.Texts);
        Assert.Equal((FinishText.Copied, true), (vm.CopyText, vm.Copied));
        Assert.Equal([repo.Root], h.Launcher.Opened);
    }

    [Fact]
    public async Task SaveReport_WritesTheFile_SaysWhere()
    {
        using var repo = AppFixtures.FinalMet();
        using var ui = new QueuedDispatcher();
        var h = new Harness();
        using var vm = await Shown(h, ui, repo, FinishPageKind.Report);
        Assert.Equal("report:content", vm.ReportWord);

        await ui.DrainUntil(vm.SaveReportCommand.ExecuteAsync(null), "the save");

        Assert.Equal(FinishText.ReportSaved + ": " + Path.Combine(".kodemancer", "reports", "012.md"), vm.SaveOutcome);
        Assert.True(File.Exists(Path.Combine(repo.Root, ".kodemancer", "reports", "012.md")));
    }

    private sealed class RefusingClipboard : IClipboard
    {
#pragma warning disable CA2201 // the exception WinRT's clipboard raises when another app holds it
        public void SetText(string text) => throw new System.Runtime.InteropServices.COMException("clipboard held", unchecked((int)0x800401D0));
#pragma warning restore CA2201
    }

    [Fact]
    public async Task Copy_ClipboardRefuses_SaysSoCoded_NotCopied()
    {
        using var repo = AppFixtures.FinalFallback();
        using var ui = new QueuedDispatcher();
        var h = new Harness { Refusing = new RefusingClipboard() };
        using var vm = await Shown(h, ui, repo, FinishPageKind.Delivery);

        vm.CopyCommandCommand.Execute(null);

        Assert.False(vm.Copied);
        Assert.Equal(FinishText.CopyFailed, vm.CopyOutcome);
        Assert.StartsWith(FinishText.Code(FinishViewModel.ClipboardFailedCode), vm.CopyCode, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Copy_Twice_CopiedOutcomeOnce()
    {
        using var repo = AppFixtures.FinalFallback();
        using var ui = new QueuedDispatcher();
        var h = new Harness();
        using var vm = await Shown(h, ui, repo, FinishPageKind.Delivery);
        var said = 0;
        vm.PropertyChanged += (_, e) => said += e.PropertyName == nameof(FinishViewModel.CopyOutcome) ? 1 : 0;

        vm.CopyCommandCommand.Execute(null);
        vm.CopyCommandCommand.Execute(null);

        Assert.Equal((FinishText.Copied, 1), (vm.CopyOutcome, said));
    }

    [Fact]
    public async Task OpenFolder_FolderGone_SaysSo_OpensNothing()
    {
        using var repo = AppFixtures.FinalFallback();
        var state = Path.Combine(repo.Root, ".kodemancer", "state", "012.json");
        var gone = Path.Combine(repo.Root, "gone-worktree").Replace("\\", "/", StringComparison.Ordinal);
        File.WriteAllText(state, File.ReadAllText(state).Replace("\"command\": \"git switch", "\"run_in\": " + System.Text.Json.JsonSerializer.Serialize(gone) + ", \"command\": \"git switch", StringComparison.Ordinal));
        using var ui = new QueuedDispatcher();
        var h = new Harness();
        using var vm = await Shown(h, ui, repo, FinishPageKind.Delivery);
        Assert.Equal(gone, vm.Delivery!.RunIn);

        vm.OpenFolderCommand.Execute(null);

        Assert.Empty(h.Launcher.Opened);
        Assert.Equal((FinishText.FolderGone, FinishText.Code(FinishViewModel.FolderMissingCode)), (vm.CheckOutcome, vm.CheckCode));
    }

    [Fact]
    public async Task CheckAgain_NewReason_RereadOnTheUiThread_F04()
    {
        using var repo = AppFixtures.FinalFallback();
        using var ui = new QueuedDispatcher();
        var state = Path.Combine(repo.Root, ".kodemancer", "state", "012.json");
        var h = new Harness
        {
            Check = (_, _) =>
            {
                File.WriteAllText(state, File.ReadAllText(state).Replace("checkout_files_in_the_way", "base_moved", StringComparison.Ordinal));
                return new HandoffState(HandoffCodes.BaseMoved, "d", null, DateTimeOffset.UnixEpoch);
            },
        };
        using var vm = await Shown(h, ui, repo, FinishPageKind.Delivery);

        var check = vm.CheckAgainCommand.ExecuteAsync(null); // the click itself is on the UI thread
        var offUi = new List<string?>();
        vm.PropertyChanged += (_, e) =>
        {
            if (!ui.OnUiThread)
                offUi.Add(e.PropertyName);
        };
        await ui.DrainUntil(check, "the check and its reread");

        Assert.Empty(offUi);
        Assert.Equal("Code: base_moved", vm.Delivery!.Code); // the reread ran and its page is drawn
    }

    [Fact]
    public async Task Held_NoCheckAgain_NoCommand_PlanTheFixOpensTheFix()
    {
        using var repo = AppFixtures.FinalFailed();
        using var ui = new QueuedDispatcher();
        var h = new Harness();
        using var vm = await Shown(h, ui, repo, FinishPageKind.Delivery);
        var planned = new List<string>();
        vm.PlanFix = planned.Add;

        Assert.Equal("delivery:held", vm.DeliveryWord);
        Assert.False(vm.CheckAgainCommand.CanExecute(null));
        Assert.Null(vm.Delivery!.Command); // M3-33: the manual command is gone
        vm.GoToPlanFixCommand.Execute(null);
        Assert.Equal(["012"], planned);
    }

    [Fact]
    public async Task Held_NotChecked_NoPlanTheFix_UseAnotherServiceOpensSettings()
    {
        using var repo = AppFixtures.FinalFailed();
        var state = repo.PathOf(".kodemancer/state/012.json");
        repo.Write(".kodemancer/state/012.json", File.ReadAllText(state).Replace("\"held_not_proven\"", "\"held_not_checked\"", StringComparison.Ordinal));
        using var ui = new QueuedDispatcher();
        var h = new Harness();
        using var vm = await Shown(h, ui, repo, FinishPageKind.Delivery);
        var planned = new List<string>();
        var settings = 0;
        (vm.PlanFix, vm.OpenSettings) = (planned.Add, () => settings++);

        vm.GoToPlanFixCommand.Execute(null);
        vm.GoToSettingsCommand.Execute(null);

        Assert.Empty(planned);
        Assert.Equal(1, settings);
        Assert.Equal((false, FinishText.NothingToFixYet), (vm.Delivery!.Hold!.CanPlanFix, vm.Delivery.Hold.Info));
        Assert.True(vm.CheckAgainCommand.CanExecute(null));
    }

    /// <summary>Review round 2: held because the check could not run: Check again runs the final check once more (the shell's run).</summary>
    [Theory]
    [InlineData(null, "The final check is running again. The feature goes on your branch only if it passes.", "")]
    [InlineData("run_busy", "The final check could not start again. Nothing was changed.", "Code: run_busy")]
    public async Task CheckAgain_HeldNotChecked_StartsTheFinalCheckAgain_OrSaysWhyNot(string? refused, string outcome, string code)
    {
        using var repo = AppFixtures.FinalFailed();
        var state = repo.PathOf(".kodemancer/state/012.json");
        repo.Write(".kodemancer/state/012.json", File.ReadAllText(state).Replace("\"held_not_proven\"", "\"held_not_checked\"", StringComparison.Ordinal));
        using var ui = new QueuedDispatcher();
        var h = new Harness();
        using var vm = await Shown(h, ui, repo, FinishPageKind.Delivery);
        var started = new List<string>();
        vm.CheckFinalAgain = spec =>
        {
            started.Add(spec);
            return refused is null ? null : new PresentationError(refused, "a run is live");
        };

        Assert.Equal("delivery:held", vm.DeliveryWord);
        Assert.True(vm.CheckAgainCommand.CanExecute(null));
        await vm.CheckAgainCommand.ExecuteAsync(null);

        Assert.Equal(["012"], started);
        Assert.Equal((outcome, code), (vm.CheckOutcome, vm.CheckCode));
    }

    /// <summary>M3-36: the project moved on: Check again decides the hand-off again, then runs the feature to bring the new work in.</summary>
    [Theory]
    [InlineData("base_moved")]
    [InlineData("not_fast_forward")]
    public async Task CheckAgain_ProjectMovedOn_RunsTheFeatureAgainToBringItIn_M3_36(string code)
    {
        using var repo = AppFixtures.FinalFallback();
        var state = repo.PathOf(".kodemancer/state/012.json");
        repo.Write(".kodemancer/state/012.json", File.ReadAllText(state).Replace("checkout_files_in_the_way", code, StringComparison.Ordinal));
        using var ui = new QueuedDispatcher();
        var checks = 0;
        var h = new Harness
        {
            Check = (_, _) =>
            {
                checks++;
                return new HandoffState(code, "d", null, DateTimeOffset.UnixEpoch); // still moved on
            },
        };
        using var vm = await Shown(h, ui, repo, FinishPageKind.Delivery);
        var started = new List<string>();
        vm.CheckFinalAgain = spec =>
        {
            started.Add(spec);
            return null;
        };

        Assert.True(vm.Delivery!.CanCatchUp);
        Assert.Equal(HandoffText.Reason(new HandoffState(code, "d", null, DateTimeOffset.UnixEpoch), "main", catchUp: true).Action, vm.Delivery.Reason!.Action);
        await ui.DrainUntil(vm.CheckAgainCommand.ExecuteAsync(null), "the check and the run");

        Assert.Equal(["012"], started);
        Assert.Equal(1, checks);
        Assert.Equal((FinishText.CatchUpStarted, string.Empty), (vm.CheckOutcome, vm.CheckCode));
    }

    /// <summary>M3-36: Check again where the hand-off now goes through (or another stop): no run is started.</summary>
    [Fact]
    public async Task CheckAgain_ProjectMovedOnButNowDelivers_NoRunStarted_M3_36()
    {
        using var repo = AppFixtures.FinalFallback();
        var state = repo.PathOf(".kodemancer/state/012.json");
        repo.Write(".kodemancer/state/012.json", File.ReadAllText(state).Replace("checkout_files_in_the_way", "base_moved", StringComparison.Ordinal));
        using var ui = new QueuedDispatcher();
        var h = new Harness { Check = (_, _) => new HandoffState(HandoffCodes.CheckoutDirty, "d", null, DateTimeOffset.UnixEpoch) };
        using var vm = await Shown(h, ui, repo, FinishPageKind.Delivery);
        var started = new List<string>();
        vm.CheckFinalAgain = spec =>
        {
            started.Add(spec);
            return null;
        };

        await ui.DrainUntil(vm.CheckAgainCommand.ExecuteAsync(null), "the check");

        Assert.Empty(started);
        Assert.Equal(FinishText.StillInTheWay, vm.CheckOutcome);
    }

    /// <summary>M3-38 review F-04: Check again waiting for the name and email says nothing yet; a cancelled form says it did not start.</summary>
    [Fact]
    public async Task CheckAgain_WaitingForIdentity_NeverSaysRunning_CancelSaysNotStarted()
    {
        using var repo = AppFixtures.FinalFailed();
        var state = repo.PathOf(".kodemancer/state/012.json");
        repo.Write(".kodemancer/state/012.json", File.ReadAllText(state).Replace("\"held_not_proven\"", "\"held_not_checked\"", StringComparison.Ordinal));
        using var ui = new QueuedDispatcher();
        var h = new Harness();
        using var vm = await Shown(h, ui, repo, FinishPageKind.Delivery);
        var said = new List<string>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(FinishViewModel.CheckOutcome))
                said.Add(vm.CheckOutcome);
        };
        vm.CheckFinalAgain = _ => FinishViewModel.FinalAgainPending; // the shell's form is open

        await vm.CheckAgainCommand.ExecuteAsync(null);
        Assert.Equal(string.Empty, vm.CheckOutcome);
        vm.ReportFinalNotStarted(); // what the shell calls when the form is cancelled

        Assert.DoesNotContain(FinishText.FinalAgainStarted, said);
        Assert.Equal((FinishText.FinalAgainNotStarted, string.Empty), (vm.CheckOutcome, vm.CheckCode));
        Assert.Equal(FinishText.FinalAgainNotStarted, vm.Announcement);
    }

    [Fact]
    public async Task Reload_SameFacts_RedrawsNothing()
    {
        using var repo = AppFixtures.FinalMet();
        using var ui = new QueuedDispatcher();
        var h = new Harness();
        using var vm = await Shown(h, ui, repo, FinishPageKind.Delivery);
        var page = vm.Delivery;

        await ui.DrainUntil(vm.ReloadAsync(), "the reload");

        Assert.Same(page, vm.Delivery);
    }

    [Fact]
    public async Task Follow_UnreadableState_IsFailedWithItsCode()
    {
        using var repo = AppFixtures.Final();
        File.WriteAllText(Path.Combine(repo.Root, ".kodemancer", "state", "012.json"), "{ not json");
        using var ui = new QueuedDispatcher();
        var vm = new Harness().Create(ui);
        using (vm)
        {
            await ui.DrainUntil(vm.OpenAsync(repo.Root, "012"), "the read");

            Assert.Equal(("final-check:failed", FinishCodes.FeatureUnreadable), (vm.FinalCheckWord, vm.Problem!.Code));
        }
    }
}
