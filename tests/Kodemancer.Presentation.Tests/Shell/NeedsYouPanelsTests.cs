using Kodemancer.Core.Delivery;
using Kodemancer.Core.Permissions;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Finish;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;
using Kodemancer.Testing.Fakes;
using static Kodemancer.Presentation.Tests.Shell.NeedsYouListTests;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>
/// M3-10: the panels (gap1/ApprovalComposite, BlockedRetry, Escalations) and the page's view model. Answers go to fakes of the
/// broker and of the runner's <c>unblock</c>; what the broker applied is said, never the button pressed (LTP-078/079).
/// </summary>
public sealed class NeedsYouPanelsTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 10, 14, 0, 0, TimeSpan.Zero);
    private readonly FakeClipboard _clipboard = new();
    private readonly FakeLauncher _launcher = new();
    private readonly List<(string Spec, string Task, string Option, string? Note)> _answers = [];
    private readonly List<IReadOnlyList<string>?> _shown = [];

    private ApprovalPanelViewModel Panel(LiveApproval approval, ResolveResult result, List<ApprovalDecision>? asked = null) =>
        new(approval, "Stream large exports in pages of 1,000", (_, d) =>
        {
            asked?.Add(d);
            return Task.FromResult(result);
        }, _clipboard, At.AddSeconds(42));

    private DeliveryError? Answer(string root, string spec, string task, string option, string? note, IReadOnlyList<string>? shown = null)
    {
        _shown.Add(shown);
        _answers.Add((spec, task, option, note));
        return null;
    }

    private DecisionPanelViewModel Decision(Func<Testing.Repos.FixtureRepo> fixture, Func<string, string, string, string, string?, IReadOnlyList<string>?, DeliveryError?>? answer = null)
    {
        using var repo = fixture();
        var snap = AppFixtures.Read(repo, AppFixtures.Options(lockAlive: false));
        var item = Assert.Single(NeedsYouList.Build(snap, []));
        return new DecisionPanelViewModel(item, repo.Root, (r, s, t, o, n, p) => (answer ?? Answer)(r, s, t, o, n, p), _launcher);
    }

    [Fact]
    public async Task Approval_Allow_SaysWhatTheBrokerApplied_AndLocksTheButtons()
    {
        var asked = new List<ApprovalDecision>();
        var panel = Panel(Approval("r1", At), new ResolveResult(ResolveStatus.Resolved, ApprovalDecision.Once), asked);
        Assert.Equal(("waiting 0:42", NeedsYouText.Allow, true), (panel.Waited, panel.AllowText, panel.OffersMore));
        Assert.False(panel.AlwaysEnabled); // scripts: Always is not offered, so its choice is disabled
        Assert.False(panel.AlwaysAllowCommand.CanExecute(null));
        Assert.True(panel.AllowForTryCommand.CanExecute(null));
        Assert.Equal(NeedsYouText.NotAlways("arbitrary"), panel.AlwaysNote);

        await panel.AllowCommand.ExecuteAsync(null);

        Assert.Equal([ApprovalDecision.Once], asked);
        Assert.Equal((NeedsYouText.AllowedOnce, true, true), (panel.Outcome, panel.Allowed, panel.IsResolved));
        Assert.False(panel.DontAllowCommand.CanExecute(null));
    }

    [Fact]
    public async Task Approval_AlwaysNotSaved_ReadsAsTheRunGrant_LTP_079()
    {
        var panel = Panel(Approval("r1", At, always: true), new ResolveResult(ResolveStatus.Resolved, ApprovalDecision.Run));
        Assert.True(panel.AlwaysEnabled);

        await panel.AlwaysAllowCommand.ExecuteAsync(null);

        Assert.Equal(NeedsYouText.AlwaysNotSaved, panel.Outcome);
    }

    [Fact]
    public async Task Approval_AlreadyGone_SaysSo_DenyStaysNeutral()
    {
        var gone = Panel(Approval("r1", At), new ResolveResult(ResolveStatus.NotPending));
        var denied = Panel(Approval("r2", At), new ResolveResult(ResolveStatus.Resolved, ApprovalDecision.Deny));

        await gone.AllowCommand.ExecuteAsync(null);
        await denied.DontAllowCommand.ExecuteAsync(null);

        Assert.Equal((NeedsYouText.NoLongerWaiting, false), (gone.Outcome, gone.Allowed)); // a run that stopped says the same
        Assert.Equal((NeedsYouText.NotAllowed, false), (denied.Outcome, denied.Allowed));
    }

    /// <summary>Review F-02: the words follow what the broker applied and saved (M1-18b pins (Run, true) and (Once, true)).</summary>
    [Theory]
    [InlineData(ApprovalDecision.Always, ApprovalDecision.Always, true, NeedsYouText.AllowedAlways)]
    [InlineData(ApprovalDecision.Always, ApprovalDecision.Run, true, NeedsYouText.PartsSavedForTry)]
    [InlineData(ApprovalDecision.Always, ApprovalDecision.Once, true, NeedsYouText.PartsSavedOnce)]
    [InlineData(ApprovalDecision.Always, ApprovalDecision.Run, false, NeedsYouText.AlwaysNotSaved)]
    [InlineData(ApprovalDecision.Always, ApprovalDecision.Once, false, NeedsYouText.AlwaysNotSavedOnce)]
    [InlineData(ApprovalDecision.Run, ApprovalDecision.Run, false, NeedsYouText.AllowedForTry)]
    [InlineData(ApprovalDecision.Run, ApprovalDecision.Once, false, NeedsYouText.AllowedOnce)]
    [InlineData(ApprovalDecision.Once, ApprovalDecision.Once, false, NeedsYouText.AllowedOnce)]
    [InlineData(ApprovalDecision.Always, ApprovalDecision.Deny, false, NeedsYouText.NotAllowed)]
    public void OutcomeText_FollowsAppliedAndPersisted_LTP_078(ApprovalDecision asked, ApprovalDecision applied, bool persisted, string expected)
    {
        Assert.Equal(expected, ApprovalPanelViewModel.OutcomeText(new ResolveResult(ResolveStatus.Resolved, applied, persisted), asked));
    }

    [Fact]
    public async Task Approval_CompositeAlways_SomePartsSaved_SaysSoBeforeAndAfter()
    {
        var parts = new PendingPart[]
        {
            new("npm test", "not on the allowed list", false, true, null, false),
            new("node scripts/seed-invoices.mjs", "not on the allowed list", false, false, "arbitrary", false),
        };
        var panel = Panel(Approval("r1", At, command: "npm test && node scripts/seed-invoices.mjs", always: true, parts: parts),
            new ResolveResult(ResolveStatus.Resolved, ApprovalDecision.Run, Persisted: true));
        Assert.Equal(NeedsYouText.AlwaysSomeParts, panel.AlwaysNote);

        await panel.AlwaysAllowCommand.ExecuteAsync(null);

        Assert.Equal((NeedsYouText.PartsSavedForTry, true), (panel.Outcome, panel.Allowed));
    }

    /// <summary>
    /// M3-36 (M3-35 follow-up, audit B6): the engine's own reason (rule ids, PATH, the script it found) may sit behind Show details,
    /// but never on the main path: the title, the body, the buttons and the Always note are dictionary words only.
    /// </summary>
    [Fact]
    public void Approval_EngineReason_OnlyBehindDetails_NeverOnTheMainPath()
    {
        var engine = "`npx` runs the PowerShell script `C:\\Program Files\\nodejs\\npx.ps1` next to the program on PATH; not on the allowlist (LTP-070)";
        var approval = NeedsYouListTests.Approval("r9", At, "npx eslint .", parts: [new PendingPart("npx eslint .", engine, false, false, "arbitrary", false)]);
        approval = approval with { Request = approval.Request with { Reason = engine } };

        var panel = new ApprovalPanelViewModel(approval, "Add an Export button", (_, d) => Task.FromResult(new ResolveResult(ResolveStatus.Resolved, d)), _clipboard, At);

        var main = string.Join(' ', panel.Title, panel.Body, panel.AllowText, panel.AlwaysNote);
        foreach (var engineWord in new[] { "LTP-", "PATH", "allowlist", "npx.ps1" })
            Assert.DoesNotContain(engineWord, main, StringComparison.Ordinal);
        Assert.Equal(engine, panel.Reason); // behind Show details, as the engine said it
    }

    [Fact]
    public async Task Approval_ResolveThrows_NotBusy_SaysSo_CodeBehindDetails_CanAnswerAgain()
    {
        var calls = 0;
        var failed = 0;
        var panel = new ApprovalPanelViewModel(Approval("r1", At), null, (_, d) =>
        {
            if (calls++ == 0)
                throw new InvalidOperationException("the session is gone");
            return Task.FromResult(new ResolveResult(ResolveStatus.Resolved, d));
        }, _clipboard, At);
        panel.AnswerFailed += _ => failed++;

        await panel.AllowCommand.ExecuteAsync(null);

        Assert.Equal((false, (string?)null, NeedsYouText.ApprovalFailed, 1), (panel.IsBusy, panel.Outcome, panel.ProblemText, failed));
        Assert.Equal(NeedsYouText.CodeLine(ApprovalPanelViewModel.ResolveFailed), panel.ProblemCode);
        Assert.Contains("the session is gone", panel.Problem!.Detail, StringComparison.Ordinal);
        Assert.True(panel.AllowCommand.CanExecute(null));

        await panel.AllowCommand.ExecuteAsync(null);

        Assert.Equal((NeedsYouText.AllowedOnce, string.Empty, string.Empty), (panel.Outcome, panel.ProblemText, panel.ProblemCode));
    }

    [Fact]
    public async Task Decision_AnswerThrows_NotBusy_SaysSo_WithItsCode()
    {
        var panel = Decision(AppFixtures.Blocked, (_, _, _, _, _, _) => throw new IOException("disk full"));
        panel.PrimaryActionCommand.Execute(null); // opens the note card
        panel.Note = "Use the server's export endpoint.";

        await panel.SendCommand.ExecuteAsync(null);

        Assert.Equal((false, (string?)null, NeedsYouText.NotAnswered), (panel.IsBusy, panel.Outcome, panel.ProblemText));
        Assert.Equal(NeedsYouText.CodeLine(DecisionPanelViewModel.AnswerFailedCode), panel.ProblemCode);
        Assert.True(panel.SendCommand.CanExecute(null));
    }

    [Fact]
    public async Task FinalFix_OffersItsOwnOptions_AnsweredWithTheFixTask_DLV_095()
    {
        using var repo = AppFixtures.Blocked();
        FinalFixFixture.Propose(repo.Root, "012", "T06");
        var snap = AppFixtures.Read(repo, AppFixtures.Options(lockAlive: false));
        var item = Assert.Single(NeedsYouList.Build(snap, []), i => i.Item?.Code == Core.Delivery.Runner.RunnerCodes.FinalFixProposed);
        var panel = new DecisionPanelViewModel(item, repo.Root, (r, s, t, o, n, p) => Answer(r, s, t, o, n, p), _launcher);

        Assert.Equal((NeedsYouText.RunFinalFix, NeedsYouText.FinishWithFailure), (panel.PrimaryText, panel.SecondaryText));
        await panel.PrimaryActionCommand.ExecuteAsync(null);

        Assert.Equal([("012", "T06", "confirm_final_fix", (string?)null)], _answers);
        Assert.Equal(NeedsYouText.Answered, panel.Outcome);
    }

    [Fact]
    public void Approval_ProtectedFile_OnceOrNotAtAll()
    {
        var panel = Panel(Approval("r1", At, command: "write_file .github/workflows/build.yml", file: true), new ResolveResult(ResolveStatus.Resolved));

        Assert.Equal((WaitKind.ProtectedFile, NeedsYouText.ChangeProtectedFile, NeedsYouText.AllowOnce), (panel.Kind, panel.Title, panel.AllowText));
        Assert.False(panel.OffersMore);
        Assert.False(panel.AllowForTryCommand.CanExecute(null));
        Assert.False(panel.AlwaysAllowCommand.CanExecute(null));
        Assert.Equal(NeedsYouText.ProtectedAsksEveryTime, panel.Body);
    }

    [Fact]
    public void Approval_Composite_ListsItsParts_AndCopiesTheLine()
    {
        var parts = new PendingPart[]
        {
            new("npx tsx scripts/reset-test-db.ts", "not on the allowed list", false, false, "arbitrary", false),
            new("node scripts/seed-invoices.mjs --count 80000", "not on the allowed list", false, false, "arbitrary", false),
        };
        var panel = Panel(Approval("r1", At, command: "npx tsx scripts/reset-test-db.ts && node scripts/seed-invoices.mjs --count 80000", parts: parts),
            new ResolveResult(ResolveStatus.Resolved));

        Assert.Equal(NeedsYouText.Composite(2), panel.Body);
        Assert.Equal(["1.", "2."], panel.Parts.Select(p => p.Number));
        Assert.Equal("Not on the allowed list. Not offered: it runs scripts, which can change into anything.", panel.Parts[0].Note);
        Assert.False(panel.DetailsOpen);
        panel.CopyCommand.Execute(null);
        Assert.Equal([panel.Command], _clipboard.Texts);
        Assert.True(panel.Copied);
    }

    [Fact]
    public async Task Stuck_TryAgainOpensTheNote_SendRetriesWithIt_NoStrongerTryAfterDeep()
    {
        var panel = Decision(AppFixtures.Blocked);
        Assert.Equal(("retry", "revise_task"), (panel.Primary!.Option, panel.Secondary!.Option));
        Assert.Null(panel.Third);
        Assert.Equal("A task is stuck: the reviewer turned it down 3 times", panel.Title);
        Assert.Contains(panel.Details, l => l.StartsWith("F-", StringComparison.Ordinal));

        await panel.PrimaryActionCommand.ExecuteAsync(null);
        Assert.True(panel.NoteOpen);
        Assert.False(panel.SendCommand.CanExecute(null)); // nothing written yet
        panel.Note = "  Ask the server for the export.  ";
        await panel.SendCommand.ExecuteAsync(null);

        Assert.Equal([("012", "T04", "retry", (string?)"Ask the server for the export.")], _answers);
        Assert.Equal(NeedsYouText.Answered, panel.Outcome);
    }

    /// <summary>M3-36: the app already tried once more on a stronger model, so the stuck panel offers no "stronger AI" choice.</summary>
    [Fact]
    public void Stuck_StrongerTryOffered_NotShown_TheAppAlreadyTriedIt()
    {
        List<Core.Delivery.Runner.UnblockOption> options = [new("retry", default, "retry"), new("retry_higher_tier", default, "up"), new("revise_task", default, "revise")];
        var facts = new WaitFacts("Add an Export button", null, null, TaskTier.Normal) { Options = options, Rejections = 3, BlockCode = "rejections" };
        var item = new WaitItem("wait:012/T04/rejections", WaitKind.Stuck, "012", "Export invoices as CSV", "T04", "stuck", "nav", null, false)
        {
            Item = new NeedsYouItem("012", "T04", null, "rejections") { Facts = facts },
        };
        var panel = new DecisionPanelViewModel(item, Path.GetTempPath(), Answer, _launcher);

        Assert.Equal(("retry", "revise_task"), (panel.Primary!.Option, panel.Secondary!.Option));
        Assert.Null(panel.Third);
    }

    /// <summary>M3-13 review round 2: a held feature's panel answers nothing; its two buttons open the report and the final check.</summary>
    [Fact]
    public async Task Held_PlainWords_ButtonsOpenTheReportAndTheFinalCheck_AnswerNothing()
    {
        var facts = new WaitFacts("Export invoices as CSV", "d", At, null) { BaseBranch = "trunk" };
        var item = new WaitItem("wait:012//held_not_proven", WaitKind.Held, "012", "Export invoices as CSV", null, NeedsYouText.Held("trunk"), "nav", At, false)
        {
            Item = new NeedsYouItem("012", null, null, Core.Delivery.Runner.HandoffCodes.HeldNotProven) { Facts = facts },
        };
        var panel = new DecisionPanelViewModel(item, Path.GetTempPath(), Answer, _launcher);
        var opened = new List<(string, string)>();
        panel.OpenPage += (spec, option) => opened.Add((spec, option));

        Assert.Equal("Your trunk branch was not changed", panel.Title);
        Assert.StartsWith("The final check did not prove this feature, so it was kept off your trunk branch.", panel.Body, StringComparison.Ordinal);
        Assert.Equal(("Open the report", "See the final check"), (panel.PrimaryText, panel.SecondaryText));
        await panel.PrimaryActionCommand.ExecuteAsync(null);
        await panel.SecondaryActionCommand.ExecuteAsync(null);

        Assert.Equal([("012", DecisionPanelViewModel.OpenReportOption), ("012", DecisionPanelViewModel.SeeCheckOption)], opened);
        Assert.Empty(_answers);
        Assert.False(panel.IsResolved);
    }

    /// <summary>M3-33 (gap3/HeldPlanFix 4): the goal verbatim, what the reviewer saw, Plan the fix (primary) and Open the report.</summary>
    [Fact]
    public async Task Held_Frame4_GoalAndReviewerWords_PlanTheFixThenOpenTheReport()
    {
        var panel = Decision(AppFixtures.FinalFailed);
        var opened = new List<(string, string)>();
        panel.OpenPage += (spec, option) => opened.Add((spec, option));

        Assert.Equal("A feature is on hold: one goal was not met", panel.Item.Title);
        Assert.Equal("A goal was not met · Export invoices as CSV", panel.Item.Nav);
        Assert.Equal("Export invoices as CSV is on hold: one goal was not met", panel.Title);
        Assert.Equal("All 6 tasks are finished, but the final check found that one thing you asked for does not work yet. Kodemancer did not add the feature "
            + "to your main code. Plan the fix opens a conversation where the AI explains what went wrong and proposes a fix for you to approve.", panel.Body);
        var hold = panel.Hold!;
        Assert.Equal("Export invoices as CSV › Final check", hold.Crumb);
        Assert.Equal("The goal that was not met", hold.GoalsHeading);
        Assert.Equal("What the reviewer saw: the button opens the file in a new tab; it is never downloaded.", Assert.Single(hold.Goals).Saw);
        Assert.Equal(("Plan the fix", "Open the report", false), (panel.PrimaryText, panel.SecondaryText, panel.SecondaryIsLink));
        await panel.PrimaryActionCommand.ExecuteAsync(null);
        await panel.SecondaryActionCommand.ExecuteAsync(null);

        Assert.Equal([("012", DecisionPanelViewModel.PlanFixOption), ("012", DecisionPanelViewModel.OpenReportOption)], opened);
        Assert.Empty(_answers);
        Assert.DoesNotContain("git", panel.Body, StringComparison.Ordinal);
    }

    /// <summary>M3-33: the final check did not run: Check again (primary), the quiet "Use another AI service" link, no Plan the fix.</summary>
    [Fact]
    public async Task Held_NotChecked_CheckAgainAndAnotherService_NoPlanTheFix()
    {
        var panel = Decision(AppFixtures.FinalNotRun);
        var opened = new List<(string, string)>();
        panel.OpenPage += (spec, option) => opened.Add((spec, option));

        Assert.Equal("The final check did not run · Export invoices as CSV", panel.Item.Nav);
        Assert.Equal("Export invoices as CSV is on hold: the final check did not run", panel.Title);
        Assert.Equal(FinishText.NothingToFixYet, panel.Hold!.Info);
        Assert.Equal(("Check again", "Use another AI service", true), (panel.PrimaryText, panel.SecondaryText, panel.SecondaryIsLink));
        await panel.PrimaryActionCommand.ExecuteAsync(null);
        await panel.SecondaryActionCommand.ExecuteAsync(null);

        Assert.Equal([("012", DecisionPanelViewModel.CheckFinalOption), ("012", DecisionPanelViewModel.SettingsOption)], opened);
    }

    [Fact]
    public async Task ChangeTheTask_OpensTheTaskFile_AnswersNothing()
    {
        var panel = Decision(AppFixtures.Blocked);

        await panel.SecondaryActionCommand.ExecuteAsync(null);

        var file = Assert.Single(_launcher.Files);
        Assert.EndsWith("T04.md", file, StringComparison.Ordinal);
        Assert.Equal(NeedsYouText.TaskFileOpened, panel.Opened);
        Assert.Empty(_answers);
        Assert.Null(panel.Outcome);
    }

    [Fact]
    public async Task Scope_AllowTheseFiles_GrantsThemForThisTask_M3_34()
    {
        var panel = Decision(AppFixtures.NeedsScope);
        Assert.Equal(["docs/api.md", "CHANGELOG.md"], panel.Files);
        Assert.Equal("Allow these 2 files", panel.PrimaryText);
        Assert.Equal(NeedsYouText.DontAllow, panel.SecondaryText);
        Assert.Equal(NeedsYouText.ChangeTheTask, panel.ThirdText); // behind More choices
        Assert.False(panel.SecondaryEdits);

        await panel.PrimaryActionCommand.ExecuteAsync(null);

        Assert.Equal([("012", "T03", "allow_files", (string?)null)], _answers);
        Assert.Equal(NeedsYouText.AllowedForTask, panel.Outcome);
    }

    [Fact]
    public async Task Scope_DontAllow_ContinuesWithANoteNamingTheFiles()
    {
        var panel = Decision(AppFixtures.NeedsScope);

        await panel.SecondaryActionCommand.ExecuteAsync(null);

        Assert.Equal([("012", "T03", "continue", (string?)NeedsYouText.WithoutFilesNote("docs/api.md, CHANGELOG.md"))], _answers);
        Assert.Equal(NeedsYouText.FilesNotAllowed, panel.Outcome);
    }

    [Fact]
    public async Task Scope_ChangeTheTask_OpensTheTaskFileAnswersNothing()
    {
        var panel = Decision(AppFixtures.NeedsScope);

        await panel.ThirdActionCommand.ExecuteAsync(null);

        Assert.EndsWith("T03.md", Assert.Single(_launcher.Files), StringComparison.Ordinal);
        Assert.Empty(_answers);
    }

    [Fact]
    public async Task Question_SendAnswer_NeedsTheAnswerFirst()
    {
        var panel = Decision(AppFixtures.Question);
        Assert.True(panel.NoteOpen); // the answer box shows at once
        Assert.True(panel.HasQuote);

        await panel.PrimaryActionCommand.ExecuteAsync(null);
        Assert.Empty(_answers);
        Assert.Contains(NeedsYouText.WriteFirst, panel.ProblemText, StringComparison.Ordinal);

        panel.Note = "Inside the Export menu.";
        await panel.PrimaryActionCommand.ExecuteAsync(null);
        Assert.Equal([("012", "T03", "continue", (string?)"Inside the Export menu.")], _answers);
    }

    /// <summary>M3-36: weakened checks are never accepted; a wait saved by an earlier version only sends the work back.</summary>
    [Fact]
    public async Task Weakened_OldWait_NoAcceptAnyway_OnlySendsBack()
    {
        var panel = Decision(AppFixtures.Weakened);
        Assert.Equal(NeedsYouText.SendBackWithNote, panel.PrimaryText);
        Assert.Null(panel.Secondary);

        panel.Note = "Keep the old test.";
        await panel.PrimaryActionCommand.ExecuteAsync(null);

        Assert.Equal([("012", "T03", "retry", (string?)"Keep the old test.")], _answers);
    }

    [Fact]
    public void Budget_RaisesInPlace_OrSaysWhereTheLimitIsSet()
    {
        using var repo = AppFixtures.Parked();
        var snap = AppFixtures.Read(repo, AppFixtures.Options(lockAlive: false));
        var item = Assert.Single(NeedsYouList.Build(snap, []));

        var panel = new BudgetPanelViewModel(item, repo.Root, new RaiseLimitViewModel(new ManualTimeProvider(), (_, _, _, _) => null));

        Assert.Equal(("This feature was stopped by its $15.00 spending limit", "$15.02"), (panel.Title, panel.Spent)); // M3-35: what is true, not a forecast
        Assert.Equal(panel.CanRaise, panel.NoRaise.Length == 0);
        // M3-09: a later read of the lane (the live spend) moves the figures; the limit stays as opened.
        panel.Follow(item.Lane! with { Spend = item.Lane!.Spend with { Usd = 15.30m, Fraction = 1.02 } });
        Assert.Equal(("$15.30", 1.0), (panel.Spent, panel.Fraction));
        panel.NotNowCommand.Execute(null);
        Assert.True(panel.Deferred);
        Assert.Null(panel.Outcome);
    }

    /// <summary>M3-35 review F1: the engine also parks when it refuses the next call below the limit; the words stay true.</summary>
    [Fact]
    public void Budget_ParkedBelowTheLimit_SaysStoppedByTheLimit_NeverReached_M3_35()
    {
        using var repo = AppFixtures.Parked();
        var snap = AppFixtures.Read(repo, AppFixtures.Options(lockAlive: false));
        var item = Assert.Single(NeedsYouList.Build(snap, []));
        var below = item with { Lane = item.Lane! with { Spend = item.Lane!.Spend with { Usd = 14.62m, Fraction = 0.97 } } };

        var panel = new BudgetPanelViewModel(below, repo.Root, new RaiseLimitViewModel(new ManualTimeProvider(), (_, _, _, _) => null));

        Assert.Equal(("This feature was stopped by its $15.00 spending limit", "$14.62"), (panel.Title, panel.Spent));
        Assert.Equal("Nothing more is spent until you decide.", panel.Body);
        Assert.DoesNotContain("reached", panel.Title + " " + panel.Body, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>M3-09 review F-02: the budget panel shows spend, so a model with no price is said there too (M3-27).</summary>
    [Fact]
    public void Budget_ModelWithNoPrice_IsSaidUnderTheAmountAndFollowsTheLane()
    {
        using var repo = AppFixtures.Parked();
        var snap = AppFixtures.Read(repo, AppFixtures.Options(lockAlive: false));
        var item = Assert.Single(NeedsYouList.Build(snap, []));
        var unpriced = new Presentation.Board.UnpricedModel("local", "qwen3-coder");
        item = item with { Lane = item.Lane! with { Unpriced = [unpriced] } };

        var panel = new BudgetPanelViewModel(item, repo.Root, new RaiseLimitViewModel(new ManualTimeProvider(), (_, _, _, _) => null));
        Assert.Equal(["One AI model has no price list, so its spend shows as $0"], panel.NoPrice); // M3-35: plain, no model name
        Assert.True(panel.HasNoPrice);
        Assert.Contains("No price found for qwen3-coder on local; spend shows as $0", panel.Details); // review F2: named in details

        panel.Follow(item.Lane! with { Unpriced = [] }); // priced later (a price record says so)
        Assert.Empty(panel.NoPrice);
        Assert.False(panel.HasNoPrice);
        panel.Follow(item.Lane! with { Unpriced = [unpriced, new Presentation.Board.UnpricedModel("proxy", "gpt-5")] });
        Assert.Equal(["2 AI models have no price list, so their spend shows as $0"], panel.NoPrice);
    }

    [Fact]
    public void TierWord_NamesTheTiersAsSettingsDoes()
    {
        Assert.Equal(["Fast", "Standard", "Deep"], new[] { TaskTier.Simple, TaskTier.Normal, TaskTier.Complex }.Select(DecisionPanelViewModel.TierWord));
    }
}
