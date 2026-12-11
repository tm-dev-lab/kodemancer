using Kodemancer.Core.Delivery;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Session;
using Kodemancer.Presentation.Shell;

namespace Kodemancer.Presentation.Tests.Eval;

/// <summary>What the person saw and did during one scripted run of the app (the uninterrupted run asserts all of it).</summary>
internal sealed class AppEvalJournal
{
    public int QuestionsShown { get; set; }

    public bool StartedOnApprove { get; set; }

    public List<string> CommandOutcomes { get; } = [];

    /// <summary>The words on the button pressed: "Allow" (a command that offers more) or "Allow once"; either applies once.</summary>
    public string? AllowButton { get; set; }

    public string? SecondQueued { get; set; }

    public (string Shown, string InFile)? SpendWhileAsking { get; set; }

    public (string Shown, string InFile)? SpendAtSetup { get; set; }

    public string? SetupScene { get; set; }

    public int ContinueClicks { get; set; }

    public int Kills { get; set; }

    /// <summary>The run moved from the first feature to the second with no click in between.</summary>
    public bool SecondStartedByItself { get; set; }
}

/// <summary>
/// M3-18: drives the shell as a person at the window does, through its commands and panels only (never the session or the
/// broker directly): New feature, the planner's questions, Approve plan, then a pump that answers whatever waits (a command:
/// "Allow once" in its panel under the lane; a host setup: "Set up your computer", the setup, then Setup done) until both
/// features are delivered. A run killed at a crash point is a closed window: the pump opens a new one and clicks Continue.
/// </summary>
internal sealed class AppEvalDriver(AppExitEval eval)
{
    private readonly HashSet<string> _answered = new(StringComparer.Ordinal);

    public AppEvalJournal Journal { get; } = new();

    private ShellViewModel Shell => eval.Shell;

    /// <summary>Opens the project in a new window and waits for the first read; opening never starts a run (owner, M3-28).</summary>
    public async Task OpenAsync()
    {
        var shell = eval.NewShell();
        await shell.OpenPathAsync(eval.Root);
        await eval.Settle(() => shell.Project?.Snapshot is not null && shell.Runs.Session is not null, "the project read");
    }

    /// <summary>New feature, Start planning, both questions answered (Q1 with a note), the checked plan approved.</summary>
    public async Task PlanAndApproveAsync()
    {
        var shell = Shell;
        shell.Board.NewFeatureCommand.Execute(null);
        Assert.True(shell.NewFeature.IsOpen);
        shell.NewFeature.Text = AppEvalScript.Request;
        var starting = shell.NewFeature.StartPlanningCommand.ExecuteAsync(null);
        await eval.Await(starting, "the planner's questions");
        var conversation = shell.Conversation;
        await eval.Settle(() => conversation.AwaitsAnswers && conversation.Questions.Count == 2, () => conversation.Scene, "the planner's questions shown");
        Assert.Equal((ShellPage.Conversation, eval.First), (shell.Page, conversation.SpecId));
        Journal.QuestionsShown = conversation.Questions.Count;

        conversation.Questions[0].Options[1].IsChosen = true; // not the recommended one, with a note
        conversation.Questions[0].Note = AppEvalScript.AnswerNote;
        conversation.Questions[1].Options[0].IsChosen = true;
        var sending = conversation.SendAnswersCommand.ExecuteAsync(null);
        await eval.Await(sending, "the plan written");
        await eval.Settle(() => conversation.ApproveCommand.CanExecute(null), () => conversation.Scene + " " + conversation.ApproveReason, "Approve plan offered");

        var approving = conversation.ApproveCommand.ExecuteAsync(null);
        await eval.Await(approving, "the plan approved");
        await eval.Settle(() => shell.Runs.Session?.Status.SpecId == eval.First, "the first feature building");
        Journal.StartedOnApprove = shell.Page == ShellPage.Board && Journal.ContinueClicks == 0;
    }

    /// <summary>Answers what waits until both features are delivered; a killed run is opened again (at most <paramref name="kills"/>).</summary>
    public async Task DeliverAsync(int kills = 0)
    {
        var firstDone = false;
        var clicksAtFirstDone = 0;
        while (true)
        {
            await eval.Settle(() => Done() || Faulted() || Waiting() is not null || CanGoOn(), Seen, "the next thing to do");
            if (!firstDone && eval.Completed(eval.First))
                (firstDone, clicksAtFirstDone) = (true, Journal.ContinueClicks);
            if (Done())
                break;
            if (Faulted())
            {
                Assert.True(Journal.Kills < kills, "the run failed: " + Shell.Runs.Session?.Status.Error);
                Journal.Kills++;
                await ReopenAsync();
                continue;
            }
            if (Waiting() is { } item)
            {
                _answered.Add(item.Key);
                await (item.Kind == WaitKind.Command ? AllowOnceAsync(item) : SetUpAsync(item));
                continue;
            }
            Assert.True(Journal.Kills > 0, "Continue was offered in a run that was never killed: " + Seen());
            var report = Shell.Runs.Session?.Status.LastReport;
            Shell.Board.ContinueCommand.Execute(null);
            Journal.ContinueClicks++;
            // One click: a reload may offer Continue again before the run's first status is drawn.
            await eval.Settle(() => Shell.Runs.Session?.Status is { Phase: not (SessionPhase.Idle or SessionPhase.NotOpened) }
                || Shell.Runs.Session?.Status.LastReport != report || Done() || Faulted(), Seen, "the run going on after Continue");
        }
        Journal.SecondStartedByItself = firstDone && Journal.ContinueClicks == clicksAtFirstDone;
    }

    /// <summary>The app is killed and started again: the window goes, a new one opens the project and Continue is clicked.</summary>
    private async Task ReopenAsync()
    {
        await eval.CloseShellAsync();
        await OpenAsync();
        await eval.Settle(() => Shell.Board.ShowContinue, Seen, "Continue offered after the reopen");
    }

    private bool Done() => eval.Completed(eval.First) && eval.Completed(AppExitEval.Second)
        && Shell.Runs.Session?.Status.Phase is SessionPhase.Idle && Shell.Runs.View.Activity == RunActivity.None
        // M3-38 CI (Windows): both state files can read Completed before the Board's feed reloads; the Board compared at the
        // end must be the one drawn after the second delivery, not a read taken between the two features.
        && Shell.Project?.Snapshot is { Active: null, LastDelivered.SpecId: AppExitEval.Second };

    private bool Faulted() => Shell.Runs.Session?.Status is { Phase: SessionPhase.Idle, Error.Code: SessionCodes.Faulted };

    /// <summary>
    /// Nothing runs, nothing waits, Continue is offered: only after a kill (the pump checks). A read of the Board taken just
    /// before the last run ended can still offer it for a moment, until the next read lands; the pump waits for that read
    /// rather than click on a feature that is delivered.
    /// </summary>
    private bool CanGoOn() => Shell.Board.ShowContinue && Shell.Runs.Session?.Status.Phase is SessionPhase.Idle or SessionPhase.NotOpened
        && Shell.Project?.Snapshot?.Active is { } active && !eval.Completed(active.SpecId);

    /// <summary>
    /// The first item not yet answered whose panel is drawn under the Board's lane (a command; a host setup once the run has
    /// stopped, as the chip then says).
    /// </summary>
    private WaitItem? Waiting() =>
        Shell.Waits.Lane.Item is { Kind: WaitKind.Command or WaitKind.HostSetup } item && !_answered.Contains(item.Key)
        && (item.Kind != WaitKind.Command || Shell.Waits.Lane.Approval is { IsResolved: false })
        && (item.Kind != WaitKind.HostSetup || (Shell.Waits.Lane.Decision is not null && Shell.Runs.Session?.Status.Phase is SessionPhase.Idle))
            ? item : null;

    /// <summary>
    /// The command panel under the lane: the live spend first (the run is held at the command, so nothing is appended), then the
    /// second feature's plan approved while this one builds (it waits for its turn), then "Allow once".
    /// </summary>
    private async Task AllowOnceAsync(WaitItem item)
    {
        Assert.Equal(AppEvalScript.Command, item.Approval?.Request.Command);
        if (Journal.SpendWhileAsking is null)
            Journal.SpendWhileAsking = await LiveSpendAsync(chip: true);
        if (Journal.SecondQueued is null && eval.State(AppExitEval.Second) is null)
            await ApproveSecondAsync();
        var panel = Shell.Waits.Lane.Approval!;
        Journal.AllowButton = panel.AllowText;
        var allowing = panel.AllowCommand.ExecuteAsync(null);
        await eval.Await(allowing, "the command allowed");
        Journal.CommandOutcomes.Add(panel.Outcome ?? "none");
    }

    private async Task ApproveSecondAsync()
    {
        var conversation = Shell.Conversation;
        var opened = conversation.OpenAsync(eval.Root, AppExitEval.Second);
        await eval.Await(opened, "the second feature's plan");
        Assert.True(conversation.ApproveCommand.CanExecute(null), "Approve plan is off: " + conversation.ApproveReason);
        var approving = conversation.ApproveCommand.ExecuteAsync(null);
        await eval.Await(approving, "the second plan approved");
        eval.Changed(eval.Paths.StateFile(AppExitEval.Second)); // the approval wrote it; the held run posts nothing meanwhile
        await eval.Settle(() => Shell.Project?.Snapshot?.Queue.Any(q => q.SpecId == AppExitEval.Second && q.Status == QueueStatus.Approved) == true,
            () => string.Join(", ", Shell.Project?.Snapshot?.Queue.Select(q => q.SpecId + ":" + q.Status) ?? []), "the second feature in line");
        var queued = Shell.Project!.Snapshot!.Queue.Single(q => q.SpecId == AppExitEval.Second);
        Journal.SecondQueued = $"{queued.Status} while {Shell.Runs.Session?.Status.SpecId} builds";
    }

    /// <summary>"Set up your computer" in the panel opens the page; the person installs the tool; Setup done resumes the attempt.</summary>
    private async Task SetUpAsync(WaitItem item)
    {
        if (Journal.SpendAtSetup is null)
            Journal.SpendAtSetup = await LiveSpendAsync();
        var choosing = Shell.Waits.Lane.Decision!.PrimaryActionCommand.ExecuteAsync(null);
        await eval.Await(choosing, "the host-setup page");
        Assert.Equal((ShellPage.HostSetup, item.Key), (Shell.Page, Shell.HostSetup?.Key));
        eval.Install();
        var page = Shell.HostSetup!;
        var checking = page.SetupDoneCommand.ExecuteAsync(null);
        await eval.Await(checking, "Setup done checked");
        Journal.SetupScene = Shell.SceneState;
        Assert.True(page.CheckState == SetupCheckState.Done, $"Setup done did not pass: {page.Word} {page.Problem?.Code} {eval.State(item.SpecId)?.Tasks.Single(t => t.TaskId == item.TaskId).NeedsYou[^1].Detail}");
        page.GoBackCommand.Execute(null);
    }

    /// <summary>Waits until the lane draws the feature's spend as its log holds it (the tail is fed by the run's events).</summary>
    private async Task<(string Shown, string InFile)> LiveSpendAsync(bool chip = false)
    {
        var spec = Shell.Project?.Snapshot?.Active?.SpecId ?? eval.First;
        string InFile() => ShellText.Usd(eval.SpendInFile(spec));
        await eval.Settle(() => Shell.Board.Lane.Display.Spent == InFile(), () => $"shown {Shell.Board.Lane.Display.Spent}, file {InFile()}",
            "the live spend to reach the log's");
        Assert.True(eval.SpendInFile(spec) > 0.05m, "the spend is too small to compare: " + InFile());
        if (chip) // while the run waits on a command the title-bar chip shows the live spend too
            Assert.StartsWith(InFile(), Shell.Chip.Spend ?? "(no spend on the chip)", StringComparison.Ordinal);
        return (Shell.Board.Lane.Display.Spent, InFile());
    }

    private string Seen() =>
        $"page {Shell.Page}, scene {Shell.SceneState}, run {Shell.Runs.Session?.Status.Phase}/{Shell.Runs.Session?.Status.SpecId}/"
        + $"{Shell.Runs.Session?.Status.Error?.Code}/{Shell.Runs.Session?.Status.LastReport?.End}, view {Shell.Runs.View.Activity}, "
        + $"continue {Shell.Board.ShowContinue}, waits [{string.Join(", ", Shell.Waits.Items.Select(i => i.Key))}], "
        + $"lane {Shell.Waits.Lane.Key}, {eval.First} {eval.State(eval.First)?.Status}, {AppExitEval.Second} {eval.State(AppExitEval.Second)?.Status}"
        + $"; report {Shell.Runs.Session?.Status.LastReport}; board {Board()}; tasks {Tasks(eval.First)} / {Tasks(AppExitEval.Second)}";

    /// <summary>The Board the pump read: the active lane, its running line and the Needs-you items (what Continue was decided on).</summary>
    private string Board() => Shell.Project?.Snapshot is not { } s ? "none"
        : $"active {s.Active?.SpecId}:{s.Active?.Status}:{s.Active?.Running?.Kind}:{s.Active?.Running?.TaskId}:elsewhere={s.Active?.RunElsewhere}, "
        + $"needs-you [{string.Join(", ", s.NeedsYou.Select(n => $"{n.SpecId}/{n.TaskId}/{n.Kind}/{n.Code}"))}], "
        + $"queue [{string.Join(", ", s.Queue.Select(q => q.SpecId + ":" + q.Status))}]";

    /// <summary>Each task as its state file holds it, with what it waits for: "T3:NeedsYou(HostSetup)".</summary>
    private string Tasks(string specId) => eval.State(specId) is not { } state ? "none"
        : string.Join(" ", state.Tasks.Select(t => $"{t.TaskId}:{t.Status}" + (t.NeedsYou.Count == 0 ? string.Empty
            : "(" + string.Join(",", t.NeedsYou.Select(n => n.Kind.ToString())) + ")")));
}
