using System.Text.Json;
using Kodemancer.Core.Delivery;
using Kodemancer.Hosting;
using Kodemancer.Hosting.Delivery;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;
using Kodemancer.Testing.Repos;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>
/// M3-24 UI part B: the one Pause (writes and removes the pause file the runner and the CLI read) and raising the spending
/// limit (the consent saved again with the new limit and the date; a stopped feature's budget wait continued so it goes on next).
/// </summary>
public sealed class PauseAndRaiseTests : IDisposable
{
    private readonly ShellHarness _h = new();

    public void Dispose() => _h.Dispose();

    private static string PauseFile(string root) => ProjectPause.FilePath(new DeliveryPaths(root));

    [Fact]
    public async Task TogglePause_WhileARunIsLive_WritesThePauseFileAndShowsPausing()
    {
        using var repo = AppFixtures.Autonomous();
        using var shell = _h.Shell(LaunchOptions.Default with { Path = repo.Root });
        await shell.InitializeAsync();
        Assert.Equal(("pause", true), (shell.PauseWord, shell.TogglePauseCommand.CanExecute(null)));

        shell.TogglePauseCommand.Execute(null);

        Assert.True(File.Exists(PauseFile(repo.Root)));
        Assert.Equal(("pausing", "Pausing…"), (shell.PauseWord, shell.Chip.Text)); // the run lock is still live
        Assert.False(shell.TogglePauseCommand.CanExecute(null));
        Assert.Null(shell.Board.PauseProblem);
        Assert.Equal("board:content", shell.SceneState);
    }

    [Fact]
    public async Task TogglePause_Paused_ResumeRemovesTheFile()
    {
        using var repo = AppFixtures.DecidedAlone(); // nothing runs
        Assert.Null(ProjectPause.Pause(new DeliveryPaths(repo.Root), ShellHarness.Now));
        using var shell = _h.Shell(LaunchOptions.Default with { Path = repo.Root });
        await shell.InitializeAsync();
        Assert.Equal(("paused", "Paused"), (shell.PauseWord, shell.Chip.Text));
        Assert.True(shell.Board.ShowPaused);

        shell.Board.ResumeCommand.Execute(null); // the banner's Resume is the same act

        Assert.False(File.Exists(PauseFile(repo.Root)));
        Assert.Equal(string.Empty, shell.PauseWord); // nothing runs any more, nothing paused: hidden
        Assert.False(shell.Board.ShowPaused);
    }

    [Fact]
    public async Task TogglePause_FileCannotBeWritten_SaysSoOnTheBoardAndKeepsRunning()
    {
        using var repo = AppFixtures.Autonomous();
        var failing = _h.Services with { PauseWrite = (_, _, _) => new DeliveryError(DeliveryCodes.IoError, "disk full") };
        using var shell = _h.Shell(LaunchOptions.Default with { Path = repo.Root }, services: failing);
        await shell.InitializeAsync();

        shell.TogglePauseCommand.Execute(null);

        Assert.NotNull(shell.Board.PauseProblem);
        Assert.Equal("Pause could not be saved, so work goes on.", shell.Board.PauseProblemText);
        Assert.Equal("pause", shell.PauseWord);
        Assert.False(File.Exists(PauseFile(repo.Root)));
    }

    private static RaiseLimitViewModel Raise(List<(string Spec, string Task)>? continued = null) =>
        new(new ManualTimeProviderAt(ShellHarness.Now), (_, spec, task, _) =>
        {
            continued?.Add((spec, task));
            return null;
        });

    private sealed class ManualTimeProviderAt(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static JsonElement Consent(string root, string spec)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(AutonomyConsents.FilePath(new DeliveryPaths(root))));
        return doc.RootElement.GetProperty("consents").EnumerateArray().Single(c => c.GetProperty("spec_id").GetString() == spec).Clone();
    }

    [Fact]
    public void Raise_FeatureBeingBuilt_SavesTheConsentAgainWithTheNewLimitAndTheDate_Recommendation2()
    {
        using var repo = AppFixtures.Spend80();
        var raise = Raise();
        var raised = 0;
        raise.Raised += () => raised++;

        raise.Open(repo.Root, "012", "Export invoices as CSV", 12.04m, new RaiseFigures(15.00m, null), stopped: false, waitingTask: null);

        Assert.Equal(("Raise the limit for Export invoices as CSV", "$20.00", "Raise to $20.00"), (raise.Title, raise.LimitText, raise.RaiseText));
        Assert.Equal("$12.04 spent so far. Your yes to Autonomous is saved again with the new limit and the date. "
            + "The current run stops at its next safe point, and the next run uses the new limit.", raise.Note);
        raise.RaiseCommand.Execute(null);

        var consent = Consent(repo.Root, "012");
        Assert.Equal(("Kodemancer Test", 20.00m, ShellHarness.Now), (consent.GetProperty("accepted_by").GetString(),
            consent.GetProperty("spend_limit_usd").GetDecimal(), consent.GetProperty("accepted_at").GetDateTimeOffset()));
        Assert.Equal((1, false), (raised, raise.IsOpen));
    }

    [Theory]
    [InlineData("$15.00", "The new limit must be above $15.00.")]
    [InlineData("$12", "The limit must be above the $12.04 already spent.")]
    [InlineData("", "Enter an amount in dollars, like $15.00.")]
    public void Raise_NotARaise_IsAPlainErrorAndThePrimaryIsOff(string typed, string error)
    {
        using var repo = AppFixtures.Spend80();
        var raise = Raise();
        raise.Open(repo.Root, "012", "Export invoices as CSV", 12.04m, new RaiseFigures(15.00m, null), stopped: false, waitingTask: null);

        raise.LimitText = typed;

        Assert.Equal((error, false, "Raise the limit"), (raise.LimitError, raise.RaiseCommand.CanExecute(null), raise.RaiseText));
    }

    [Fact]
    public void Raise_PlusButtons_AddToTheField()
    {
        using var repo = AppFixtures.Spend80();
        var raise = Raise();
        raise.Open(repo.Root, "012", "Export invoices as CSV", 12.04m, new RaiseFigures(15.00m, null), stopped: false, waitingTask: null);

        raise.AddTenCommand.Execute(null);
        raise.AddFiveCommand.Execute(null);

        Assert.Equal("$35.00", raise.LimitText);
    }

    [Fact]
    public void Raise_StoppedFeature_AlsoContinuesItsBudgetWait_Recommendation7()
    {
        using var repo = AppFixtures.Parked();
        var continued = new List<(string Spec, string Task)>();
        var raise = Raise(continued);

        raise.Open(repo.Root, "012", "Export invoices as CSV", 15.02m, new RaiseFigures(15.00m, null), stopped: true, waitingTask: "T03");

        Assert.Equal(("$20.00", "Raise to $20.00 and continue"), (raise.LimitText, raise.RaiseText));
        Assert.EndsWith("It goes on next, once the feature being built is done.", raise.Note, StringComparison.Ordinal);
        raise.RaiseCommand.Execute(null);
        Assert.Equal([("012", "T03")], continued);
        Assert.Equal(20.00m, Consent(repo.Root, "012").GetProperty("spend_limit_usd").GetDecimal());
        Assert.Equal(10.00m, Consent(repo.Root, "011").GetProperty("spend_limit_usd").GetDecimal()); // the other feature's yes is kept
    }

    [Fact]
    public void Raise_StoppedFeature_WithTheRealContinue_ReadsLimitRaisedGoesOnNext()
    {
        using var repo = AppFixtures.Parked();
        var local = Directory.CreateTempSubdirectory("km-raise-").FullName;
        try
        {
            var host = new HostContext { GetEnv = _ => null, LocalDataRoot = local };
            var raise = new RaiseLimitViewModel(new ManualTimeProviderAt(ShellHarness.Now), (root, spec, task, note) =>
            {
                var done = DeliveryService.Unblock(host, root, new DeliverySettings(spec), task, "continue", note);
                return done.IsSuccess ? null : new DeliveryError(done.Error.Code, done.Error.Message);
            });
            raise.Open(repo.Root, "012", "Export invoices as CSV", 15.02m, new RaiseFigures(15.00m, null), stopped: true, waitingTask: "T03");

            raise.RaiseCommand.Execute(null);

            Assert.Null(raise.Problem);
            var snapshot = AppFixtures.Read(repo, AppFixtures.Options(null));
            var row = Assert.Single(AutonomyDisplay.Parked(snapshot.Parked));
            Assert.Equal(("Limit raised · goes on next", false), (row.Reason, row.HasAction));
            Assert.Empty(snapshot.NeedsYou); // its wait is answered
            Assert.Equal("$20.00", ShellText.Usd(snapshot.Parked[0].Lane.Spend.CapUsd!.Value));

            // Review F-01: the row and the queue read one rule with the same run cap. A launch cap of $15.00 still binds, so the
            // raise changed nothing: not answered, and the row says why instead of "Limit raised".
            var capped = AppFixtures.Read(repo, AppFixtures.Options(15.00m, lockAlive: false));
            var state = new StateStore(new DeliveryPaths(repo.Root)).Load("012").Value.State!;
            Assert.True(QueueOrder.Answered(new DeliveryPaths(repo.Root), state, null)); // what the row above read
            Assert.Equal((false, false), (capped.Parked[0].Answered, QueueOrder.Answered(new DeliveryPaths(repo.Root), state, 15.00m)));
            var cappedRow = Assert.Single(AutonomyDisplay.Parked(capped.Parked));
            Assert.Equal(("Stopped by its $15.00 spending limit · the limit was set when Kodemancer was opened · 2 of 5 delivered · the work so far is kept",
                false), (cappedRow.Reason, cappedRow.ActionEnabled));
        }
        finally
        {
            TempTree.Delete(local);
        }
    }

    [Fact]
    public void Raise_NoConsentCoversTheFeature_SaysItWasNotSaved()
    {
        using var repo = AppFixtures.Live(); // Guided: no consent at all
        var raise = Raise();
        raise.Open(repo.Root, "012", "Export invoices as CSV", 4.68m, new RaiseFigures(15.00m, null), stopped: false, waitingTask: null);

        raise.RaiseCommand.Execute(null);

        Assert.Equal(("autonomy_consent_missing", "The new limit could not be saved.", true), (raise.Problem?.Code, raise.ProblemText, raise.IsOpen));
    }

    private static BoardHostViewModel Board(FixtureRepo repo, decimal? cap, RaiseLimitViewModel raise)
    {
        var snapshot = AppFixtures.Read(repo, AppFixtures.Options(cap));
        var board = new BoardHostViewModel(new FakeLauncher(), () => { }, raise: raise);
        board.Apply(new ProjectView("invoicer", repo.Root, ProjectPhase.Ready, snapshot, null), skeleton: false, ShellHarness.Now);
        return board;
    }

    private static decimal? RecordedLimit(string root, string spec) =>
        Consent(root, spec).GetProperty("spend_limit_usd") is { ValueKind: JsonValueKind.Number } limit ? limit.GetDecimal() : null;

    [Fact]
    public void RunCapBelowTheConsent_TheNoticeOffersNoRaiseAndSaysWhy_ReviewF02()
    {
        using var repo = AppFixtures.Spend80(); // consent $15.00, $12.04 spent
        var raise = Raise();
        var board = Board(repo, cap: 13.00m, raise); // the launch's cap binds: $12.04 of $13.00

        var notice = board.Notice!;
        Assert.Equal("Export invoices as CSV has used 80% of its $13.00 spending limit", notice.Title);
        Assert.Equal("It keeps going. If it reaches $13.00, it stops at a safe point, keeps its work and waits for you, and the next feature in "
            + "line starts. This limit was set when Kodemancer was opened, so it cannot be raised here.", notice.Body);
        Assert.Equal((false, false), (notice.CanRaise, board.NoticeCanRaise));
        Assert.Null(board.Lane.Display.Raise);

        board.RaiseActiveCommand.Execute(null);

        Assert.False(raise.IsOpen); // no flyout that could only lower the $15.00 consent
        Assert.Equal(15.00m, RecordedLimit(repo.Root, "012"));
    }

    [Fact]
    public void ConsentWithoutALimitAndARunCap_NoRaiseAddsALimit_ReviewF02()
    {
        using var repo = AppFixtures.Parked();
        Assert.True(AutonomyConsents.Record(new DeliveryPaths(repo.Root),
            new AutonomyConsent(ConsentScope.Feature, "012", "Kodemancer Test", ShellHarness.Now, null)).IsSuccess);
        var raise = Raise();
        var board = Board(repo, cap: 15.00m, raise); // only the launch's cap limits 012

        var row = Assert.Single(board.Parked);
        Assert.Equal(("Stopped by its $15.00 spending limit · the limit was set when Kodemancer was opened · 2 of 5 delivered · the work so far is kept",
            "Raise the limit", false), (row.Reason, row.Action, row.ActionEnabled));
        Assert.Null(row.Raise);
        board.RaiseStoppedCommand.Execute(row);

        Assert.False(raise.IsOpen);
        Assert.Null(RecordedLimit(repo.Root, "012")); // still no limit of its own
    }

    [Fact]
    public void RunCapEqualToTheConsent_TheRaiseIsOff_TheShippedParkedSceneBefore_ReviewF02()
    {
        using var repo = AppFixtures.Parked(); // consent $15.00
        var board = Board(repo, cap: 15.00m, Raise());

        var row = Assert.Single(board.Parked);

        Assert.Equal((false, (RaiseFigures?)null), (row.ActionEnabled, row.Raise)); // raising the consent alone would change nothing
    }

    [Fact]
    public void ConsentBinds_TheRaiseTakesEffect_UpToTheRunCap_ReviewF02()
    {
        using var repo = AppFixtures.Parked(); // consent $15.00, $15.02 spent
        var continued = new List<(string Spec, string Task)>();
        var raise = Raise(continued);
        var board = Board(repo, cap: 25.00m, raise); // the launch's cap is above the consent: the consent binds

        var row = Assert.Single(board.Parked);
        Assert.Equal((true, new RaiseFigures(15.00m, 25.00m)), (row.ActionEnabled, row.Raise));
        board.RaiseStoppedCommand.Execute(row);
        Assert.Equal((true, "$20.00"), (raise.IsOpen, raise.LimitText));

        raise.LimitText = "$30";
        Assert.Equal(("The new limit can be at most $25.00, the limit set when Kodemancer was opened.", false),
            (raise.LimitError, raise.RaiseCommand.CanExecute(null)));
        raise.AddTenCommand.Execute(null); // still above the ceiling
        Assert.False(raise.RaiseCommand.CanExecute(null));

        raise.LimitText = "$20";
        raise.RaiseCommand.Execute(null);

        Assert.Equal((false, 20.00m), (raise.IsOpen, RecordedLimit(repo.Root, "012")));
        Assert.Equal([("012", "T03")], continued);
        var after = AppFixtures.Read(repo, AppFixtures.Options(25.00m));
        Assert.Equal(20.00m, after.Parked[0].Lane.Spend.CapUsd); // the limit in force really moved
    }

    [Fact]
    public void Raise_PrefillNeverAboveTheRunCap_ReviewF02()
    {
        using var repo = AppFixtures.Parked();
        var raise = Raise();

        raise.Open(repo.Root, "012", "Export invoices as CSV", 15.02m, new RaiseFigures(15.00m, 17.00m), stopped: true, waitingTask: "T03");

        Assert.Equal(("$17.00", (string?)null), (raise.LimitText, raise.LimitError)); // $20.00 would be above what the run uses
    }

    [Theory]
    [InlineData("30")]
    [InlineData(null)]
    public void Raise_RecordedLimitChangedSinceItOpened_SavesNothing_ReviewF02(string? recorded)
    {
        using var repo = AppFixtures.Spend80();
        var raise = Raise();
        raise.Open(repo.Root, "012", "Export invoices as CSV", 12.04m, new RaiseFigures(15.00m, null), stopped: false, waitingTask: null);
        decimal? elsewhere = recorded is null ? null : decimal.Parse(recorded, System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(AutonomyConsents.Record(new DeliveryPaths(repo.Root),
            new AutonomyConsent(ConsentScope.Feature, "012", "Kodemancer Test", ShellHarness.Now, elsewhere)).IsSuccess);

        raise.RaiseCommand.Execute(null); // "Raise to $20.00"

        Assert.Equal(("limit_not_raised", "The limit was changed somewhere else, so nothing was saved. Close this and open it again.", true),
            (raise.Problem?.Code, raise.ProblemText, raise.IsOpen));
        Assert.Equal(elsewhere, RecordedLimit(repo.Root, "012")); // never lowered, never added
    }

    [Fact]
    public void StoppedAtTheFinalVerificationLimit_RaiseWithoutATask_GoesOnNext_ReviewF01()
    {
        using var repo = AppFixtures.Parked();
        // 012 as the final verification's budget stop leaves it: every task DONE, the park names no task.
        var paths = new DeliveryPaths(repo.Root);
        var store = new StateStore(paths);
        var current = store.Load("012").Value;
        var final = current.State! with
        {
            Parked = current.State!.Parked! with { TaskId = null },
            Tasks = [.. current.State!.Tasks.Select(t => t with { Status = DeliveryTaskStatus.Done, NeedsYou = [] })],
        };
        Assert.True(store.Save(final, current.Hash).IsSuccess);
        var continued = new List<(string Spec, string Task)>();
        var raise = Raise(continued);
        var board = Board(repo, cap: null, raise);

        var row = Assert.Single(board.Parked);
        Assert.Equal(("Stopped by its $15.00 spending limit · 2 of 5 delivered · the work so far is kept", "Raise the limit", true, (string?)null),
            (row.Reason, row.Action, row.ActionEnabled, row.WaitingTask)); // nobody answered: not "Limit raised"
        board.RaiseStoppedCommand.Execute(row);
        Assert.Equal("Raise to $20.00 and continue", raise.RaiseText);
        raise.RaiseCommand.Execute(null);

        Assert.Equal((false, 20.00m), (raise.IsOpen, RecordedLimit(repo.Root, "012")));
        Assert.Empty(continued); // no task waits, so there is nothing to continue: the raised limit is the answer
        var after = Assert.Single(AutonomyDisplay.Parked(AppFixtures.Read(repo, AppFixtures.Options(null)).Parked));
        Assert.Equal(("Limit raised · goes on next", false), (after.Reason, after.HasAction));
    }
}
