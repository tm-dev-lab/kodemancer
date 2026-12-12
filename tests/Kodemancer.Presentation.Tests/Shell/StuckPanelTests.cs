using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Autonomy;
using Kodemancer.Core.Delivery.Setup;
using Kodemancer.Core.Models;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Shell;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>
/// M3-22d (gap4/StuckPanel): the stuck panel says why in one plain sentence chosen from codes and facts, then what the AI said
/// last, the question the app answered alone, and where it failed with the real failure line; "Open the log" and "Copy details".
/// </summary>
public sealed class StuckPanelTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 11, 9, 0, 0, TimeSpan.Zero);
    private readonly FakeLauncher _launcher = new();
    private readonly FakeClipboard _clipboard = new();

    private static readonly string Tail = "> robot-shop@1.0.0 test\n> tsc && node --test\n\n"
        + "'tsc' is not recognized as the name of a cmdlet, function, script file, or operable program.\n+ tsc\n+ ~~~\n";

    private static List<AttemptRecord> Tries(int n) =>
        [.. Enumerable.Range(1, n).Select(i => new AttemptRecord(i, i > 1 ? TaskTier.Complex : TaskTier.Normal, "claude-haiku-5-5", T0.AddMinutes(i * 10))
        {
            Effort = Effort.High,
            ModelName = "Haiku 5.5",
        })];

    private static WaitFacts OwnerRun(string? logFolder = null) => new("Set up the Node.js project with TypeScript", "executor_interrupted (entry 1)", null, TaskTier.Normal)
    {
        BlockCode = "tests_failed",
        Tries = Tries(4),
        LastSummary = "I set up the project and the checks, but the tests cannot run here.",
        FailureTail = Tail,
        LogFolder = logFolder,
        Decisions =
        [
            AloneDecision.Of(DecisionKind.QuestionAnswered, AutonomyCodes.MostCarefulOption, T0.AddMinutes(12),
                ["Should I install the tools globally?", CarefulAnswer.ChosenPrefix + "stop and wait", CarefulAnswer.NotTakenPrefix + "install them"]),
            AloneDecision.Of(DecisionKind.TaskRewritten, "rewritten", T0.AddMinutes(25), []),
        ],
    };

    private DecisionPanelViewModel Panel(WaitFacts facts)
    {
        var item = new WaitItem("wait:001/T01/tests_failed", WaitKind.Stuck, "001", "Online shop", "T01", "stuck", "nav", null, false)
        {
            Item = new NeedsYouItem("001", "T01", null, facts.BlockCode ?? "stuck") { Facts = facts },
        };
        return new DecisionPanelViewModel(item, Path.GetTempPath(), (_, _, _, _, _, _) => null, _launcher) { Clipboard = _clipboard };
    }

    [Fact]
    public void Stuck_OwnerRun_ReasonSaidAskedAndFailure_M3_22d()
    {
        var panel = Panel(OwnerRun());

        Assert.Equal("Its tests did not pass. It tried 4 times and the AI rewrote the task once.", panel.Body);
        Assert.True(panel.HasStuckSaid);
        Assert.Equal("I set up the project and the checks, but the tests cannot run here.", panel.Stuck!.Said);
        Assert.Equal("Should I install the tools globally?", panel.Stuck.Asked);
        Assert.Equal("The app answered: stop and wait, the most careful option.", panel.Stuck.Took);
        Assert.Equal("Where it failed · the tests, on try 4", panel.Stuck.FailedHeading);
        Assert.Equal("'tsc' is not recognized as the name of a cmdlet, function, script file, or operable program.", panel.Stuck.FailureLine);
    }

    [Fact]
    public void Stuck_Details_TriesWithNameAndEffortRewriteAndCode_NoBlockDetail_M3_22d()
    {
        var panel = Panel(OwnerRun());

        Assert.Contains("Try 2 · Deep · Haiku 5.5 · high effort", panel.Details);
        Assert.Contains("The AI rewrote the task once, after try 2.", panel.Details);
        Assert.Contains("Code: tests_failed", panel.Details);
        Assert.DoesNotContain(panel.Details, l => l.Contains("executor_interrupted", StringComparison.Ordinal));
    }

    [Fact]
    public void TryLine_OldAttemptWithoutNameOrEffort_ModelIdAlone_M3_22d()
    {
        Assert.Equal("Try 3 · Deep · claude-opus-4-5", NeedsYouText.TryLine(3, "Deep", "claude-opus-4-5"));
        Assert.Equal("Try 1 · Fast", NeedsYouText.TryLine(1, "Fast", null));
        Assert.Equal("Try 1 · Fast · m · low effort", NeedsYouText.TryLine(1, "Fast", "m", Effort.Low));
    }

    [Fact]
    public void Stuck_ProgramMissingAfterASetup_SaysNotInstalledNotNever_M3_22d()
    {
        var facts = OwnerRun() with { BlockCode = "missing_program", LastSetup = new SetupResult(SetupStatus.Passed, "npm ci", 0, null, null, T0) };

        Assert.StartsWith(NeedsYouText.ProgramNotInstalled, Panel(facts).Body, StringComparison.Ordinal);
    }

    [Fact]
    public void Stuck_SetupFailed_FailureLineFromTheSetupOutput_M3_22d()
    {
        var facts = OwnerRun() with
        {
            BlockCode = SetupCodes.Failed,
            LastSetup = new SetupResult(SetupStatus.Failed, "npm ci", 1, "npm error code ERESOLVE\nnpm error peer dep", null, T0),
        };
        var stuck = Panel(facts).Stuck!;

        Assert.Equal("Where it failed · the setup, on try 4", stuck.FailedHeading);
        Assert.Equal("npm error code ERESOLVE", stuck.FailureLine);
    }

    [Fact]
    public void Stuck_QuestionWithoutAnOptionTaken_SaysWhy_M3_22d()
    {
        var facts = OwnerRun() with
        {
            Decisions = [AloneDecision.Of(DecisionKind.QuestionAnswered, AutonomyCodes.NoOptions, T0, ["Which port?"])],
        };

        Assert.Equal(AutonomyText.NoOptionsGiven + ".", Panel(facts).Stuck!.Took);
    }

    [Fact]
    public void Stuck_NothingRecorded_NoSections_M3_22d()
    {
        var panel = Panel(new WaitFacts("Task", null, null, TaskTier.Simple) { BlockCode = "rejections" });

        Assert.False(panel.HasStuckSaid);
        Assert.False(panel.HasStuckAsked);
        Assert.False(panel.HasStuckFailure);
    }

    [Theory]
    [InlineData("a\nb", "a")]
    [InlineData("> npm test\n\n  error TS2304: Cannot find name 'x'.  \n", "error TS2304: Cannot find name 'x'.")]
    [InlineData("+ ~~~\n+ CategoryInfo", "+ CategoryInfo")]
    [InlineData("   \n", null)]
    public void FailureLineOf_ByShapeOnly_M3_22d(string tail, string? expected) =>
        Assert.Equal(expected, StuckDisplay.FailureLineOf(tail));

    [Fact]
    public void FailureLineOf_LongLine_CappedWithEllipsis_M3_22d()
    {
        var line = StuckDisplay.FailureLineOf(new string('x', 500))!;

        Assert.Equal(StuckDisplay.MaxLine, line.Length);
        Assert.EndsWith("…", line, StringComparison.Ordinal);
    }

    [Fact]
    public void OpenLog_FolderExists_OpensIt_M3_22d()
    {
        var folder = Directory.CreateTempSubdirectory("km-log-").FullName;
        try
        {
            var panel = Panel(OwnerRun(folder));
            panel.OpenLogCommand.Execute(null);

            Assert.Equal([folder], _launcher.Opened);
            Assert.False(panel.LogMissing);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void OpenLog_NoLogYet_SaysSoAndOpensNothing_M3_22d()
    {
        var panel = Panel(OwnerRun(Path.Combine(Path.GetTempPath(), "km-no-log-" + Guid.NewGuid().ToString("N"))));
        panel.OpenLogCommand.Execute(null);

        Assert.Empty(_launcher.Opened);
        Assert.True(panel.LogMissing);
    }

    [Fact]
    public void CopyDetails_PlainTextOfEverySection_M3_22d()
    {
        var panel = Panel(OwnerRun());
        panel.CopyDetailsCommand.Execute(null);

        var text = Assert.Single(_clipboard.Texts);
        Assert.True(panel.DetailsCopied);
        foreach (var part in new[]
                 {
                     "Task: Set up the Node.js project with TypeScript", "Its tests did not pass.", NeedsYouText.SaidLast,
                     "I set up the project", NeedsYouText.AskedAndTook, "stop and wait", "Where it failed · the tests, on try 4",
                     "'tsc' is not recognized", "> tsc && node --test", "Try 4 · Deep · Haiku 5.5 · high effort",
                 })
        {
            Assert.Contains(part, text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void CopyDetails_NoClipboard_Hidden_M3_22d()
    {
        var item = new WaitItem("wait:001/T01/x", WaitKind.Stuck, "001", "Online shop", "T01", "stuck", "nav", null, false)
        {
            Item = new NeedsYouItem("001", "T01", null, "tests_failed") { Facts = OwnerRun() },
        };

        Assert.False(new DecisionPanelViewModel(item, Path.GetTempPath(), (_, _, _, _, _, _) => null, _launcher).CanCopyDetails);
    }
}
