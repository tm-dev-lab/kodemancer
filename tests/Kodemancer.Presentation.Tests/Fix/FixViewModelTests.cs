using System.Text.Json.Nodes;
using Kodemancer.Core.Delivery.Planner;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Presentation.Fix;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;
using Kodemancer.Presentation.Tests.Shell;
using Kodemancer.Testing.Repos;

namespace Kodemancer.Presentation.Tests.Fix;

/// <summary>
/// M3-33 (gap3/HeldPlanFix 3): Plan the fix. The conversation opens on the held feature with its context card; a saved proposal
/// is shown without calling the planner; the proposal uses the plan-approval layout with no estimate (owner); Approve fix hands
/// the feature back to the run; Ask for changes sends a change. The planner is a fake: no model is ever called.
/// </summary>
public sealed class FixViewModelTests
{
    private sealed class FakeFixPlanner : IFixPlanner
    {
        public List<FixCall> Calls { get; } = [];

        public List<string> Approvals { get; } = [];

        public List<string?> Shown { get; } = [];

        /// <summary>What the planner does on disk before it answers (a new proposal, for a test).</summary>
        public Action<FixCall>? OnPlan { get; set; }

        public PlanCallResult Result { get; set; } = new(PlannerEnd.Planned, "planned", null);

        public PresentationError? ApproveError { get; set; }

        public Task<PlanCallResult> PlanAsync(FixCall request, CancellationToken ct)
        {
            Calls.Add(request);
            OnPlan?.Invoke(request);
            return Task.FromResult(Result);
        }

        public Task<ApproveOutcome> ApproveAsync(string root, string specId, string? shownDraft)
        {
            Approvals.Add(specId);
            Shown.Add(shownDraft);
            return Task.FromResult(new ApproveOutcome(ApproveError));
        }
    }

    private readonly FakeFixPlanner _planner = new();

    private FixViewModel Vm(decimal? cap = 15.00m) =>
        new(new FixDeps(_planner, new InlineDispatcher(), _ => cap, new AutonomyConsentViewModel(new RecordingRunner(), TimeProvider.System)));

    [Fact]
    public async Task OpenAsync_SavedProposal_Frame3_WordForWord_NoModelCall()
    {
        using var repo = AppFixtures.HeldFix();
        var vm = Vm();

        await vm.OpenAsync(repo.Root, "012");

        Assert.Equal(FixState.Proposed, vm.State);
        Assert.Empty(_planner.Calls);
        var page = vm.Page!;
        Assert.Equal(("Export invoices as CSV", FixText.Eyebrow), (page.Title, "Fixing a feature on hold"));
        Assert.Equal("Fixing: Export invoices as CSV — 1 goal not met: The invoice list's Export button downloads the file from the endpoint.", page.Context.Line);
        Assert.Equal("The reviewer saw: the button opens the file in a new tab; it is never downloaded.", page.Context.Saw);
        Assert.Equal("Read the Export button, the export on the server and the first fix", page.LookedAt);
        Assert.Equal("Here is what went wrong, in plain words.", page.Explanation[0]);
        Assert.Equal("The fix is on the right: one task. Nothing changes until you approve it.", page.Explanation[^1]);
        Assert.Equal(5, page.Explanation.Count);
        Assert.Equal("Planning the fix has cost $0.21 so far", page.Cost);
        var pane = page.Pane!;
        Assert.Equal("Make the Export button download the file", pane.Title);
        Assert.Equal(["The invoice list's Export button downloads the file from the endpoint.", "Everything that worked before still works: every earlier test passes."],
            pane.DoneWhen.Select(d => d.Text));
        Assert.Equal(("Task", "proven by its own test"), (pane.TasksHeading, pane.TasksCaption));
        var task = Assert.Single(pane.Tasks);
        Assert.Equal(("Save the file when the Export button is clicked", "Builds on the finished work; nothing else is redone"), (task.Title, task.Note));
        Assert.Equal(["It is built and tested on its own, like the other tasks.", "The final check runs again on all 3 goals.",
            "If every goal is proven, it is added to your main code. If not, it stays on hold and you are told why."], pane.After);
        // Owner: never an estimate. What was spent (the feature's $4.87 and this planning's $0.21) and the limit.
        Assert.Equal([("Spent on this feature", "$5.08"), ("Spending limit", "$15.00"), ("Extra know-how", "None needed")], pane.Tiles.Select(t => (t.Caption, t.Value)));
        Assert.DoesNotContain(pane.Tiles, t => t.Caption.Contains("estimate", StringComparison.OrdinalIgnoreCase));
        Assert.True(vm.ApproveCommand.CanExecute(null));
    }

    [Fact]
    public async Task Tiles_NoLimitSet_OnlySpentAndKnowHow()
    {
        using var repo = AppFixtures.HeldFix();
        var vm = Vm(cap: null);

        await vm.OpenAsync(repo.Root, "012");

        Assert.Equal(["Spent on this feature", "Extra know-how"], vm.Page!.Pane!.Tiles.Select(t => t.Caption));
    }

    [Fact]
    public async Task OpenAsync_NoProposalYet_ThePlannerStarts_ItsFailureIsSaid()
    {
        using var repo = AppFixtures.FinalFailed();
        _planner.Result = new PlanCallResult(PlannerEnd.Failed, PlannerCodes.PlannerUnavailable, "no service");
        var vm = Vm();

        await vm.OpenAsync(repo.Root, "012");

        var call = Assert.Single(_planner.Calls);
        Assert.Equal(("012", (string?)null, (decimal?)15.00m), (call.SpecId, call.Change, call.CapUsd));
        Assert.Equal(FixState.Problem, vm.State);
        Assert.Equal((FixText.NoService, "Code: planner_unavailable", true), (vm.Message, vm.MessageCode, vm.NeedsService));
        Assert.Equal("Fixing: Export invoices as CSV — 1 goal not met: The invoice list's Export button downloads the file from the endpoint.", vm.Page!.Context.Line);
    }

    [Fact]
    public async Task OpenAsync_PlannedButNothingProposed_NoFix_Coded()
    {
        using var repo = AppFixtures.FinalFailed();
        _planner.Result = new PlanCallResult(PlannerEnd.PlanHasErrors, "fix_missing", null);
        var vm = Vm();

        await vm.OpenAsync(repo.Root, "012");

        Assert.Equal((FixState.Problem, FixText.NoFix, "Code: fix_missing"), (vm.State, vm.Message, vm.MessageCode));
    }

    [Fact]
    public async Task Approve_TheFixJoinsTheFeature_TheShellStartsTheRun()
    {
        using var repo = AppFixtures.HeldFix();
        var vm = Vm();
        var started = new List<string>();
        vm.Approved = started.Add;
        await vm.OpenAsync(repo.Root, "012");

        await vm.ApproveCommand.ExecuteAsync(null);

        Assert.Equal(["012"], _planner.Approvals);
        Assert.Equal(["012"], started);
        Assert.Equal((FixState.Approved, FixText.Approved), (vm.State, vm.Message));
        Assert.Equal(FixText.Approved, vm.Announcement);
    }

    [Fact]
    public async Task Approve_AnotherFeatureActive_SaysWhy_ProposalStays()
    {
        using var repo = AppFixtures.HeldFix();
        _planner.ApproveError = new PresentationError(RunnerCodes.AnotherFeatureActive, "spec '011' is active");
        var vm = Vm();
        var started = new List<string>();
        vm.Approved = started.Add;
        await vm.OpenAsync(repo.Root, "012");

        await vm.ApproveCommand.ExecuteAsync(null);

        Assert.Empty(started);
        Assert.Equal((FixState.Proposed, FixText.OtherFeatureActive, "Code: another_feature_active"), (vm.State, vm.Message, vm.MessageCode));
        Assert.True(vm.ApproveCommand.CanExecute(null));
    }

    [Fact]
    public async Task AskForChanges_FocusesTheReply_SendSendsTheChange()
    {
        using var repo = AppFixtures.HeldFix();
        var vm = Vm();
        var focused = 0;
        vm.ReplyRequested += () => focused++;
        await vm.OpenAsync(repo.Root, "012");

        vm.AskForChangesCommand.Execute(null);
        Assert.False(vm.SendCommand.CanExecute(null)); // nothing written yet
        vm.ReplyText = "name the file after today's date";
        await vm.SendCommand.ExecuteAsync(null);

        Assert.Equal(1, focused);
        Assert.Equal("name the file after today's date", Assert.Single(_planner.Calls).Change);
        Assert.Equal(string.Empty, vm.ReplyText);
        Assert.Equal(FixState.Proposed, vm.State); // the fake left the same proposal on disk
    }

    [Fact]
    public async Task OpenAsync_NotHeld_NothingToFix_NoModelCall()
    {
        using var repo = AppFixtures.FinalMet();
        var vm = Vm();

        await vm.OpenAsync(repo.Root, "012");

        Assert.Empty(_planner.Calls);
        Assert.Equal((FixState.Problem, FixText.NotHeld), (vm.State, vm.Message));
    }

    [Fact]
    public async Task OpenAsync_CheckCouldNotRun_NoPlanTheFix()
    {
        using var repo = AppFixtures.FinalNotRun();
        var vm = Vm();

        await vm.OpenAsync(repo.Root, "012");

        Assert.Empty(_planner.Calls);
        Assert.Equal(FixState.Problem, vm.State);
    }

    /// <summary>Review F-01: held again after an approved round, the spent plan is not "approved" any more; a new round is planned.</summary>
    [Fact]
    public async Task OpenAsync_HeldAgainAfterAnApprovedRound_PlansTheNextRound_ApproveNamesItsDraft()
    {
        using var repo = AppFixtures.HeldFix();
        var planFile = Path.Combine(repo.Root, ".kodemancer", "state", "012.fixplan.json");
        var round1 = JsonNode.Parse(File.ReadAllText(planFile))!;
        round1["approved"] = true;
        File.WriteAllText(planFile, round1.ToJsonString());
        var stateFile = Path.Combine(repo.Root, ".kodemancer", "state", "012.json");
        var state = JsonNode.Parse(File.ReadAllText(stateFile))!;
        state["fixes"] = new JsonArray(new JsonObject
        {
            ["round"] = 1, ["title"] = "Make the Export button download the file", ["task_ids"] = new JsonArray("T07"),
            ["approved_at"] = "2026-12-11T10:00:00+00:00", ["approved_by"] = "Ana",
        });
        File.WriteAllText(stateFile, state.ToJsonString());
        _planner.OnPlan = _ =>
        {
            var round2 = JsonNode.Parse(round1.ToJsonString())!;
            round2["round"] = 2;
            round2["approved"] = false;
            round2["draft"]!["title"] = "Name the downloaded file";
            File.WriteAllText(planFile, round2.ToJsonString());
        };
        var vm = Vm();

        await vm.OpenAsync(repo.Root, "012");

        Assert.Single(_planner.Calls); // not "Fix approved. It is being built now…"
        Assert.Equal(FixState.Proposed, vm.State);
        Assert.Equal((2, "Name the downloaded file"), (vm.Facts!.Plan!.Round, vm.Page!.Pane!.Title));
        await vm.ApproveCommand.ExecuteAsync(null);
        Assert.Equal(vm.Facts!.Plan!.Draft!.Fingerprint(), Assert.Single(_planner.Shown));
    }

    [Fact]
    public async Task OpenAsync_PlanningReachedTheLimit_SaysSo_NotAskAgain()
    {
        using var repo = AppFixtures.FinalFailed();
        _planner.Result = new PlanCallResult(PlannerEnd.BudgetExceeded, "budget_exceeded", null);
        var vm = Vm();

        await vm.OpenAsync(repo.Root, "012");

        Assert.Equal((FixState.Problem, FixText.OverLimit), (vm.State, vm.Message));
    }

    [Fact]
    public async Task Approve_DraftChangedSinceShown_SaysSo_Coded()
    {
        using var repo = AppFixtures.HeldFix();
        _planner.ApproveError = new PresentationError(Core.Delivery.Fix.FixCodes.DraftChanged, "changed");
        var vm = Vm();
        await vm.OpenAsync(repo.Root, "012");

        await vm.ApproveCommand.ExecuteAsync(null);

        Assert.Equal((FixState.Proposed, FixText.DraftChanged, "Code: fix_draft_changed"), (vm.State, vm.Message, vm.MessageCode));
        Assert.False(vm.CodeOpen); // the code waits behind Show details
    }

    [Fact]
    public void TitleChip_PlanningAFix_SpentOverLimit_OrSpentAlone()
    {
        using var repo = AppFixtures.FinalFailed();
        var snapshot = AppFixtures.Read(repo, AppFixtures.Options(lockAlive: false));
        var view = new ProjectView("invoicer", repo.Root, ProjectPhase.Ready, snapshot, null);

        var withLimit = TitleChip.For(view with { Fixing = new FixingChip(5.08m, 15.00m) });
        var noLimit = TitleChip.For(view with { Fixing = new FixingChip(5.08m, null) });

        Assert.Equal((ChipKind.Live, "Planning a fix", "$5.08 / $15.00"), (withLimit.Kind, withLimit.Text, withLimit.Spend));
        Assert.Equal(5.08 / 15.0, withLimit.Fraction!.Value, 3);
        Assert.Equal(("Planning a fix", "$5.08", (double?)null), (noLimit.Text, noLimit.Spend, noLimit.Fraction));
        Assert.Equal(ShellText.NoActiveFeature, TitleChip.For(view).Text);
    }
}
