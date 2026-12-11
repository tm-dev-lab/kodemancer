using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Models;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>
/// M3-11 (gap1/HostSetupCopy): the host-setup page's view model. The check, the retry, the terminal and the clipboard are fakes:
/// nothing runs a command, nothing elevates, nothing opens and the real clipboard is never touched.
/// </summary>
public sealed class HostSetupViewModelTests
{
    private readonly FakeClipboard _clipboard = new();
    private readonly FakeLauncher _launcher = new();
    private readonly FakeTerminal _terminal = new();
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 12, 10, 14, 40, 0, TimeSpan.Zero));
    private readonly List<(string Spec, string Task)> _checks = [];
    private readonly List<(string Spec, string Task, string Option, string? Note)> _answers = [];
    private Func<DeliveryError?> _checkResult = () => null;

    private HostSetupServices Services => new(_clipboard, _terminal, (_, spec, task, _) =>
    {
        _checks.Add((spec, task));
        return Task.FromResult(_checkResult());
    }, (_, spec, task, option, note, _) =>
    {
        _answers.Add((spec, task, option, note));
        return null;
    }, _launcher, _time);

    internal static WaitItem Item(string? over = null)
    {
        using var repo = AppFixtures.HostSetup(over);
        return Assert.Single(NeedsYouList.Build(AppFixtures.Read(repo, AppFixtures.Options(lockAlive: false)), []));
    }

    private HostSetupViewModel Page(string? over = null) => new(Item(over), "/repo", Services);

    private static readonly DateTimeOffset FailedAt = new(2026, 12, 10, 14, 31, 0, TimeSpan.Zero);

    /// <summary>The page shows times in the clock's zone (the machine's, for the manual clock).</summary>
    private DateTimeOffset Local(DateTimeOffset at) => TimeZoneInfo.ConvertTime(at, _time.LocalTimeZone);

    [Fact]
    public void Read_CarriesTheStoredRequest_AndTheWaitStartsAtTheRequest()
    {
        var item = Item("failing");
        var facts = item.Item!.Facts!;

        Assert.Equal((WaitKind.HostSetup, "012", "T03"), (item.Kind, item.SpecId, item.TaskId));
        Assert.Equal(4, facts.HostSetup!.Commands.Count);
        Assert.Equal(new DateTimeOffset(2026, 12, 10, 13, 58, 0, TimeSpan.Zero), item.Since); // the request, not the failed check
        Assert.Equal(FailedAt, facts.CheckFailedAt);
        Assert.StartsWith("v18.19.0\n", facts.CheckOutput, StringComparison.Ordinal);
        Assert.Equal(1, facts.Attempt);
        Assert.Equal(["retry", "revise_task"], facts.Options.Select(o => o.Id)); // Q12: only setup-done resumes the same attempt
    }

    [Fact]
    public void Read_FreshRequest_HasNoFailedCheck()
    {
        var facts = Item().Item!.Facts!;
        Assert.Null(facts.CheckFailedAt);
        Assert.Null(facts.CheckOutput);
    }

    [Fact]
    public void Page_OneCommand_SaysWhatWhyAndScope_InPlainWords()
    {
        var page = Page();

        Assert.Equal("This task needs a change to your computer", page.Heading);
        Assert.Equal("Show the command to run", page.CommandsHeader);
        Assert.Equal("Export invoices as CSV › Stream large exports in pages of 1,000", page.Breadcrumb);
        Assert.Equal(HostSetupText.ForEveryone, page.Scope);
        Assert.EndsWith(HostSetupText.NeverElevated, page.Why, StringComparison.Ordinal);
        Assert.Equal((true, HostSetupText.StepRunOne), (page.OneCommand, page.StepRun));
        Assert.Equal((SetupCheckState.Waiting, HostSetupText.WaitingForYou, "waiting"), (page.CheckState, page.Status, page.Word));
        Assert.Contains("gyp ERR!", page.Origin, StringComparison.Ordinal);
        Assert.Equal("node --version", page.VerifyCommand);
        Assert.Contains(HostSetupText.AttemptLine(1), page.Details);
        Assert.DoesNotContain("T03", page.Heading + page.Why + page.Scope + page.Breadcrumb, StringComparison.Ordinal);
    }

    [Fact]
    public void Page_SeveralCommands_NumberedEachWithItsOwnCopy()
    {
        var page = Page("several");

        Assert.Equal("This task needs 4 changes to your computer", page.Heading);
        Assert.Equal("Show the 4 commands to run", page.CommandsHeader); // M3-35: folded behind one disclosure
        Assert.Equal([1, 2, 3, 4], page.Commands.Select(c => c.Number));
        Assert.Equal(("Command 2 of 4", "Copy command 2"), (page.Commands[1].Name, page.Commands[1].CopyName));
        Assert.Equal(HostSetupText.StepRun, page.StepRun);
    }

    [Fact]
    public void Copy_PutsTheExactStoredText_AndMarksOnlyThatCommand()
    {
        var page = Page("several");

        page.Commands[1].CopyCommand.Execute(null);
        page.Commands[3].CopyCommand.Execute(null);

        Assert.Equal([page.Request.Commands[1], page.Request.Commands[3]], _clipboard.Texts);
        Assert.Equal([false, false, false, true], page.Commands.Select(c => c.Copied));
        Assert.Equal(HostSetupText.Copied, page.Commands[3].CopyText);
        Assert.Contains("\"--quiet --wait", _clipboard.Texts[0], StringComparison.Ordinal);
    }

    /// <summary>Copy keeps quotes, line breaks, <c>;</c>, <c>$()</c>, backticks and non-ASCII exactly (M3-01b's inert-data cases).</summary>
    [Fact]
    public void Copy_KeepsEveryCharacter()
    {
        const string text = "Write-Host \"ação ✓ $(Get-Date) `\"quoted`\" it's\"; New-Item -Path 'C:\\tmp\\x'\r\nWrite-Host two\n\tdone";
        var request = new HostSetupRequest("x", "y", "z", [text], HostSetupScope.User, "tool --version");
        var item = new WaitItem("wait:012/T03/host_setup", WaitKind.HostSetup, "012", "Export", "T03", "t", "n", null, false)
        {
            Item = new NeedsYouItem("012", "T03", NeedsYouKind.HostSetup, "host_setup") { Facts = new WaitFacts("Task", "x", null, null) { HostSetup = request } },
        };
        var page = new HostSetupViewModel(item, "/repo", Services);

        page.Commands[0].CopyCommand.Execute(null);

        Assert.Equal(text, Assert.Single(_clipboard.Texts));
        Assert.Equal(text, page.Commands[0].Text);
        Assert.Equal(HostSetupText.ForYou, page.Scope);
    }

    [Fact]
    public async Task SetupDone_Passes_EveryCommandDone_AndTheTaskGoesOn()
    {
        var page = Page("several");
        var resumed = 0;
        page.Resumed += _ => resumed++;

        await page.SetupDoneCommand.ExecuteAsync(null);

        Assert.Equal([("012", "T03")], _checks);
        Assert.Equal((SetupCheckState.Done, HostSetupText.Done, HostSetupText.Resumed, 1), (page.CheckState, page.Status, page.Outcome, resumed));
        Assert.All(page.Commands, c => Assert.True(c.IsDone));
        Assert.False(page.SetupDoneCommand.CanExecute(null));
        Assert.False(page.TryAgainWithNoteCommand.CanExecute(null));
    }

    [Fact]
    public async Task SetupDone_StillFails_SaysSo_AndTheRereadBringsTheOutput()
    {
        var page = Page("several");
        var changed = 0;
        page.Changed += _ => changed++;
        _checkResult = () => new DeliveryError(RunnerCodes.HostSetupVerifyFailed, "`node --version` did not pass: v18.19.0");

        await page.SetupDoneCommand.ExecuteAsync(null);

        Assert.Equal((SetupCheckState.StillFailing, HostSetupText.NotDoneYet, "still-failing", 1), (page.CheckState, page.Status, page.Word, changed));
        Assert.Equal(HostSetupText.StillMissing(_time.GetLocalNow(), 4), page.CheckLine);
        Assert.Empty(page.CheckOutput);
        Assert.All(page.Commands, c => Assert.False(c.IsDone));

        page.Follow(Item("failing") with { Key = page.Key });

        Assert.StartsWith("v18.19.0", page.CheckOutput, StringComparison.Ordinal);
        Assert.Equal(HostSetupText.StillMissing(Local(FailedAt), 4), page.CheckLine);
        Assert.True(page.SetupDoneCommand.CanExecute(null)); // press it again once the command ran
    }

    [Fact]
    public void Open_AfterAFailedCheck_ShowsItsOutputAtOnce()
    {
        var page = Page("failing");

        Assert.Equal(SetupCheckState.StillFailing, page.CheckState);
        Assert.Equal(HostSetupText.StillMissing(Local(FailedAt), 4), page.CheckLine);
        Assert.Contains("Expected version", page.CheckOutput, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(RunnerCodes.HostSetupVerifyWithheld, SetupCheckState.CannotCheck, "")]
    [InlineData(RunnerCodes.NotWaitingHostSetup, SetupCheckState.Gone, "")]
    [InlineData(ProofCodes.Cancelled, SetupCheckState.Waiting, "")]
    [InlineData("run_locked", SetupCheckState.Waiting, HostSetupText.CheckDidNotRun)]
    public async Task SetupDone_OtherResults(string code, SetupCheckState state, string problem)
    {
        var page = Page();
        _checkResult = () => new DeliveryError(code, "detail");

        await page.SetupDoneCommand.ExecuteAsync(null);

        Assert.Equal((state, problem), (page.CheckState, page.ProblemText));
        Assert.Equal(problem.Length > 0 ? code : null, page.Problem?.Code);
    }

    [Fact]
    public async Task SetupDone_SeamThrows_NeverStaysChecking()
    {
        var page = Page();
        _checkResult = () => throw new InvalidOperationException("boom");

        await page.SetupDoneCommand.ExecuteAsync(null);

        Assert.Equal((SetupCheckState.Waiting, HostSetupViewModel.CheckFailedCode), (page.CheckState, page.Problem?.Code));
    }

    [Fact]
    public void OpenTerminal_Cancelled_IsQuiet_Failed_SaysSo()
    {
        var page = Page();
        _terminal.Next = AdminTerminalResult.Cancelled;
        page.OpenTerminalCommand.Execute(null);
        Assert.Equal((1, string.Empty), (_terminal.Opened, page.ProblemText));

        _terminal.Next = AdminTerminalResult.Failed("ShellExecuteEx failed (2)");
        page.OpenTerminalCommand.Execute(null);

        Assert.Equal((2, HostSetupText.TerminalDidNotOpen, AdminTerminalCodes.Failed), (_terminal.Opened, page.ProblemText, page.Problem?.Code));
        Assert.Empty(_clipboard.Texts); // opening the terminal never touches the clipboard (owner option c)
    }

    [Fact]
    public async Task ChangeTask_OpensTheFile_ThenTryAgainSendsTheRetryWithTheNote()
    {
        var page = Page();
        var resumed = 0;
        page.Resumed += _ => resumed++;

        page.ChangeTaskCommand.Execute(null);

        Assert.EndsWith("T03.md", Assert.Single(_launcher.Files), StringComparison.Ordinal);
        Assert.Equal((true, HostSetupText.TaskFileOpened), (page.NoteOpen, page.Opened));
        Assert.False(page.SendNoteCommand.CanExecute(null)); // a note first

        page.Note = "  Use the per-user Node.js instead  ";
        await page.SendNoteCommand.ExecuteAsync(null);

        Assert.Equal([("012", "T03", "retry", "Use the per-user Node.js instead")], _answers);
        Assert.Equal((SetupCheckState.Gone, NeedsYouText.Answered, false, 1), (page.CheckState, page.Outcome, page.NoteOpen, resumed));
    }

    [Fact]
    public void Follow_ItemGone_SaysTheStepNoLongerWaits()
    {
        var page = Page();

        page.Follow(null);

        Assert.Equal((SetupCheckState.Gone, HostSetupText.Gone, "gone"), (page.CheckState, page.Outcome, page.Word));
        Assert.False(page.SetupDoneCommand.CanExecute(null));
    }

    [Fact]
    public void DecisionPanel_HostSetup_OffersItsPage_NotARunnerOption()
    {
        var item = Item();
        var opened = new List<string>();
        var answered = 0;
        var panel = new DecisionPanelViewModel(item, "/repo", (_, _, _, _, _, _) =>
        {
            answered++;
            return null;
        }, _launcher)
        { OpenSetup = opened.Add };

        Assert.Equal((HostSetupText.PageTitle, null), (panel.PrimaryText, panel.Secondary));
        Assert.StartsWith("Needed: Node.js 22", panel.Body, StringComparison.Ordinal);

        panel.PrimaryActionCommand.Execute(null);

        Assert.Equal([item.Key], opened);
        Assert.Equal((0, false), (answered, panel.IsResolved));
    }

    private sealed class FakeTerminal : IAdminTerminal
    {
        public AdminTerminalResult Next { get; set; } = AdminTerminalResult.Opened;

        public int Opened { get; private set; }

        public AdminTerminalResult Open()
        {
            Opened++;
            return Next;
        }
    }
}
