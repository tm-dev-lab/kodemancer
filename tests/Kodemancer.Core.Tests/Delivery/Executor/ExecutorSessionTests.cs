using Kodemancer.Core.Agents;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Git.Worktrees;
using Kodemancer.Core.Models;
using Kodemancer.Core.Permissions;
using Kodemancer.Core.Tests.Git.Worktrees;
using Kodemancer.Core.Tests.Tools.Commands;
using Kodemancer.PowerShell;
using Kodemancer.Testing.Fakes;
using LibGit2Sharp;

namespace Kodemancer.Core.Tests.Delivery.Executor;

/// <summary>M2-07 session over the real loop, real tools and a real worktree; the model is the scripted fake.</summary>
public sealed class ExecutorSessionTests : IDisposable
{
    private static readonly object Met = new
    {
        criteria = new object[] { new { id = 1, status = "met", evidence = new[] { "reads: src/new.txt:1" } }, new { id = 2, status = "met", evidence = new[] { "rejects: src/new.txt:1" } } },
        finding_responses = Array.Empty<object>(),
        warnings = Array.Empty<string>(),
        summary = "added the file",
    };

    private readonly WorktreeFixture _fx = new();
    private readonly List<string> _policyKeys = [];
    private readonly TaskWorktree _wt;

    public ExecutorSessionTests() => _wt = _fx.Create();

    public void Dispose() => _fx.Dispose();

    private string SpendFile => new DeliveryPaths(_fx.RepoPath).SpendFile("S1");

    private ExecutorHost Host(FakeModelBackend backend, Func<AgentLoopOptions, AgentLoopOptions>? configure = null) => new()
    {
        Backend = backend,
        Model = "fake",
        Connection = "fake-conn",
        Pricer = _ => new UsdCost(0.25m),
        PolicyFor = repo =>
        {
            _policyKeys.Add(repo);
            return new InMemoryPolicyStore(CommandPolicy.Empty);
        },
        Identity = WorktreeFixture.Identity,
        Configure = configure,
    };

    private ExecutorRequest Request(RunBudget? budget = null, IReadOnlyList<Finding>? findings = null) =>
        new(_fx.RepoPath, "S1", _wt, _fx.BaseSha,
            new BriefInput(ExecutorBriefTests.Task(scope: ["src/**", ".vscode/**"]), [], findings ?? []), new HashSet<string>(), budget);

    private Task<ExecutorOutcome> Run(FakeModelBackend backend, RunBudget? budget = null, Func<AgentLoopOptions, AgentLoopOptions>? configure = null) =>
        new ExecutorSession(Host(backend, configure)).RunAsync(Request(budget), default);

    private static FakeScript WriteNew() => FakeScript.Create().ToolCall("write_file", new { path = "src/new.txt", content = "n\n" });

    /// <summary>The task branch tip as (sha, message, has src/new.txt), read before the repository closes.</summary>
    private (string Sha, string Message, bool HasNew) TaskTip()
    {
        using var repo = new Repository(_fx.RepoPath);
        var tip = repo.Branches["kodemancer-task/S1/T1"].Tip;
        return (tip.Sha, tip.Message, tip["src/new.txt"] is not null);
    }

    [Fact]
    public async Task RunAsync_WriteSubmitFinish_SubmittedAndLeftoversCommitted_DLV022()
    {
        var backend = WriteNew().ToolCall("submit_result", Met).Text("done").Build();

        var o = await Run(backend);

        Assert.Equal(ExecutorEnd.Submitted, o.End);
        Assert.Empty(o.Gaps);
        Assert.Equal("added the file", o.Result!.Summary);
        Assert.Equal(ExecutorPrompt.Text, backend.Requests[0].Messages[0].Text);
        Assert.StartsWith("# Task T1: Add the parser", backend.Requests[0].Messages[1].Text, StringComparison.Ordinal);
        Assert.Contains(backend.Requests[0].Tools, t => t.Name == "submit_result");
        Assert.DoesNotContain(backend.Requests[0].Tools, t => t.Name == "ask_architect");
        var tip = TaskTip();
        Assert.Equal(o.LeftoverCommit, tip.Sha);
        Assert.Equal($"chore(S1): T1 - {ExecutorSession.LeftoverText}", tip.Message);
        Assert.True(tip.HasNew);
        Assert.False(File.Exists(Path.Combine(_fx.RepoPath, "src", "new.txt"))); // sandbox root = worktree
        Assert.Equal([_fx.RepoPath], _policyKeys); // command settings keyed by the main repository
    }

    [Fact]
    public async Task RunAsync_EveryModelCall_IsAppendedToTheMainRepoSpendLog()
    {
        var backend = WriteNew().ToolCall("submit_result", Met).Text("done").Build();

        await Run(backend);

        var spend = SpendLog.Read(SpendFile).Value.ForTask("T1");
        Assert.Equal(3, spend.Calls);
        Assert.Equal(0.75m, spend.Usd);
        Assert.False(Directory.Exists(Path.Combine(_wt.Path, DeliveryPaths.FolderName, "state")));
    }

    [Fact]
    public async Task RunAsync_NoSubmission_ReasksTwiceThenInterrupted_RPL020_RPL022()
    {
        var backend = WriteNew().Text("done").Text("done").Text("still done").Build();

        var o = await Run(backend);

        Assert.Equal(ExecutorEnd.Interrupted, o.End);
        Assert.Equal("no_result", o.Code);
        Assert.Equal("still done", o.Progress);
        Assert.Equal(2, o.Loop!.History.Count(m => m.Role == MessageRole.User && m.Text.StartsWith("Before finishing:", StringComparison.Ordinal)));
        Assert.True(TaskTip().HasNew); // the work is kept for the next session
    }

    [Fact]
    public async Task RunAsync_GapsLeftAfterTwoReasks_AreRecordedOnTheSubmission_RPL020()
    {
        var partial = new { criteria = new[] { new { id = 1, status = "met", evidence = Array.Empty<string>() } }, finding_responses = Array.Empty<object>(), warnings = Array.Empty<string>(), summary = "s" };
        var backend = FakeScript.Create().ToolCall("submit_result", partial).Text("done").Text("done").Text("done").Build();

        var o = await Run(backend);

        Assert.Equal(ExecutorEnd.Submitted, o.End);
        Assert.Contains(o.Gaps, g => g.StartsWith("criteria 2 have no entry", StringComparison.Ordinal));
        Assert.Contains("criterion 1 is met but cites no file:line or test (RPL-020 a)", o.Gaps);
        Assert.Contains("the branch has no change outside .kodemancer/ (RPL-020 c)", o.Gaps);
        Assert.Null(o.LeftoverCommit);
    }

    [Fact]
    public async Task RunAsync_NeedsScope_ParksAsNeedsYou_Q9()
    {
        var ask = new { criteria = Array.Empty<object>(), finding_responses = Array.Empty<object>(), warnings = Array.Empty<string>(), summary = "s",
            needs_scope = new { paths = new[] { "lib/x.txt" }, reason = "the config lives there" } };
        var backend = FakeScript.Create().ToolCall("write_file", new { path = "lib/x.txt", content = "x" }).ToolCall("submit_result", ask).Text("stopping").Build();

        var o = await Run(backend);

        Assert.Equal(ExecutorEnd.NeedsYou, o.End);
        Assert.Equal(NeedsYouKind.NeedsScope, o.NeedsYou);
        Assert.Equal("lib/x.txt: the config lives there", o.Detail);
        var refusal = backend.Requests[1].Messages[^1].Parts.OfType<ToolResultPart>().Single();
        Assert.True(refusal.IsError);
        Assert.Contains("needs_scope", refusal.Content, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_wt.Path, "lib", "x.txt")));
    }

    [Fact]
    public async Task RunAsync_GrantedPath_IsWrittenThroughTheRealToolsOthersStayRefused_M3_34()
    {
        var backend = FakeScript.Create()
            .ToolCall("write_file", new { path = "lib/x.txt", content = "x" })
            .ToolCall("write_file", new { path = "lib/y.txt", content = "y" })
            .Text("stopping").Text("stopping").Text("stopping").Build();
        var request = Request() with { Brief = Request().Brief with { Granted = ["lib/x.txt"] } };

        await new ExecutorSession(Host(backend)).RunAsync(request, default);

        var results = backend.Requests[^1].Messages.SelectMany(m => m.Parts.OfType<ToolResultPart>()).ToList();
        Assert.False(results[0].IsError, results[0].Content);
        Assert.True(results[1].IsError);
        Assert.Contains("allowed by the person: `lib/x.txt`", results[1].Content, StringComparison.Ordinal);
        using var repo = new Repository(_fx.RepoPath);
        var tip = repo.Branches["kodemancer-task/S1/T1"].Tip;
        Assert.NotNull(tip["lib/x.txt"]);
        Assert.Null(tip["lib/y.txt"]);
    }

    [Fact]
    public async Task RunAsync_Question_ParksAsNeedsYou_Q9()
    {
        var ask = new { criteria = Array.Empty<object>(), finding_responses = Array.Empty<object>(), warnings = Array.Empty<string>(), summary = "s",
            question = new { text = "Keep the old format?", options = new[] { "yes", "no" } } };
        var backend = FakeScript.Create().ToolCall("submit_result", ask).Text("waiting").Build();

        var o = await Run(backend);

        Assert.Equal((ExecutorEnd.NeedsYou, NeedsYouKind.Question, "Keep the old format?"), (o.End, o.NeedsYou, o.Detail));
        Assert.Equal(2, backend.TurnsPlayed); // no "Before finishing" re-ask
    }

    [Fact]
    public async Task RunAsync_ApprovalWithoutHuman_ParksBeforeTheDenialCounts()
    {
        // `.vscode/` is in scope but protected (M1-20): the human is asked, and there is none.
        var backend = FakeScript.Create().ToolCall("write_file", new { path = ".vscode/settings.json", content = "{}" }).Text("never").Build();

        var o = await Run(backend);

        Assert.Equal(ExecutorEnd.NeedsYou, o.End);
        Assert.Equal(NeedsYouKind.PendingApproval, o.NeedsYou);
        Assert.StartsWith("write_file .vscode/settings.json", o.Detail, StringComparison.Ordinal);
        Assert.Equal(1, backend.TurnsPlayed);
        Assert.False(File.Exists(Path.Combine(_wt.Path, ".vscode", "settings.json")));
    }

    [Fact]
    public async Task RunAsync_CommandNeedingApprovalWithoutHuman_ParksWithTheExactCommand()
    {
        var runner = new RecordingRunner();
        var backend = FakeScript.Create()
            .ToolCalls(new FakeToolCall(null, "run_command", """{"command":"tool-a check"}"""), new FakeToolCall(null, "run_command", """{"command":"other-tool run --all"}"""))
            .Text("never").Build();
        var bin = Directory.CreateDirectory(Path.Combine(_fx.Root, "bin")).FullName;
        foreach (var name in new[] { "tool-a", "tool-a.exe", "other-tool", "other-tool.exe" })
        {
            var file = Path.Combine(bin, name);
            File.WriteAllText(file, "");
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }
        var env = new Dictionary<string, string> { ["PATH"] = bin, ["PATHEXT"] = ".EXE" };
        var host = Host(backend) with { Shell = ShellParser.Instance, Runner = runner, Commands = ShellKit.Options(new() { HostEnvironment = env }) };

        var o = await new ExecutorSession(host).RunAsync(Request(), default);

        Assert.Equal((ExecutorEnd.NeedsYou, NeedsYouKind.PendingApproval), (o.End, o.NeedsYou));
        Assert.StartsWith("other-tool run --all (", o.Detail, StringComparison.Ordinal); // the exact command, then why it asks
        Assert.Equal(1, runner.Calls); // the proof command ran without a prompt (LTP-074 a); the other never ran
        Assert.Equal(1, backend.TurnsPlayed);
    }

    [Fact]
    public async Task RunAsync_ResumeAfterInterruption_CountsCommittedWorkAndShowsProgress_RPL022()
    {
        var first = await Run(WriteNew().Text("done").Text("done").Text("stopped after the write").Build());
        Assert.Equal(ExecutorEnd.Interrupted, first.End);
        Assert.NotNull(first.LeftoverCommit);
        var backend = FakeScript.Create().ToolCall("submit_result", Met).Text("done").Build();
        var request = Request() with { Brief = Request().Brief with { Progress = first.Progress } };

        var o = await new ExecutorSession(Host(backend)).RunAsync(request, default);

        Assert.Equal(ExecutorEnd.Submitted, o.End);
        Assert.Empty(o.Gaps); // RPL-020 c sees the committed work of the first session
        Assert.Null(o.LeftoverCommit);
        Assert.Contains("## Progress of the previous session", backend.Requests[0].Messages[1].Text, StringComparison.Ordinal);
        Assert.Contains("stopped after the write", backend.Requests[0].Messages[1].Text, StringComparison.Ordinal);
        Assert.Equal(2, backend.TurnsPlayed);
    }

    [Fact]
    public async Task RunAsync_HostSetup_ParksAsNeedsYou()
    {
        var setup = new { what = "a runtime", why = "the proof needs it", origin = "proof output", commands = new[] { "install it" }, scope = "machine", verify_command = "check it" };
        var backend = FakeScript.Create().ToolCall("request_host_setup", setup).Build();

        var o = await Run(backend);

        Assert.Equal((ExecutorEnd.NeedsYou, NeedsYouKind.HostSetup), (o.End, o.NeedsYou));
        Assert.Equal("a runtime", o.HostSetup!.What);
    }

    [Fact]
    public async Task RunAsync_TaskBudgetAlreadySpent_EndsBeforeAnyCall()
    {
        var entry = new SpendEntry(DateTimeOffset.UtcNow, "S1", "T1", "executor", "c", "m", 1000, 100, 1.00m);
        Assert.True(SpendLog.Append(SpendFile, entry).IsSuccess);
        Assert.True(SpendLog.Append(SpendFile, entry with { Task = "T2", Usd = 50m }).IsSuccess);
        var backend = WriteNew().Build();

        var o = await Run(backend, new RunBudget(MaxUsd: 1.00m));

        Assert.Equal(ExecutorEnd.BudgetExceeded, o.End);
        Assert.Equal(0, backend.TurnsPlayed);
    }

    [Fact]
    public async Task RunAsync_TaskBudget_CountsPersistedSpendOfThisTaskOnly()
    {
        Assert.True(SpendLog.Append(SpendFile, new SpendEntry(DateTimeOffset.UtcNow, "S1", "T1", "executor", "c", "m", 1, 1, 0.50m)).IsSuccess);
        Assert.True(SpendLog.Append(SpendFile, new SpendEntry(DateTimeOffset.UtcNow, "S1", "T2", "executor", "c", "m", 1, 1, 9m)).IsSuccess);
        var backend = WriteNew().ToolCall("submit_result", Met).Text("done").Build();

        // 0.50 left: the 0.25 calls fit until the worst case of the next one would pass the cap.
        var o = await Run(backend, new RunBudget(MaxUsd: 1.00m));

        Assert.Equal(ExecutorEnd.BudgetExceeded, o.End);
        Assert.InRange(backend.TurnsPlayed, 1, 2);
        Assert.NotNull(o.LeftoverCommit); // the write of the first turn is still committed (DLV-022)
    }

    [Fact]
    public async Task RunAsync_SpecBudget_CountsPersistedSpendOfEveryTask()
    {
        Assert.True(SpendLog.Append(SpendFile, new SpendEntry(DateTimeOffset.UtcNow, "S1", "T2", "executor", "c", "m", 1, 1, 0.50m)).IsSuccess);
        var backend = WriteNew().ToolCall("submit_result", Met).Text("done").Build();

        // M2-11 review F-02: only a spec cap; another task's spend leaves 0.50 for this session.
        var o = await new ExecutorSession(Host(backend)).RunAsync(Request() with { SpecBudget = new RunBudget(MaxUsd: 1.00m) }, default);

        Assert.Equal(ExecutorEnd.BudgetExceeded, o.End);
        Assert.InRange(backend.TurnsPlayed, 1, 2);
    }

    [Fact]
    public async Task RunAsync_UsdCapWithoutPricer_FailsCoded()
    {
        var backend = WriteNew().Build();
        var host = Host(backend) with { Pricer = null };

        var o = await new ExecutorSession(host).RunAsync(Request(new RunBudget(MaxUsd: 1m)), default);

        Assert.Equal((ExecutorEnd.Failed, "budget_unpriced"), (o.End, o.Code));
    }

    [Fact]
    public async Task RunAsync_StepCap_InterruptedWithRedactedProgress_RPL022_DLV048()
    {
        var key = "sk-" + "test" + new string('k', 24);
        var backend = new FakeModelBackend((req, n) => req.Tools.Count == 0
            ? ScriptedTurn.FromText("Progress: wrote src/f.txt; next: tests; used " + key)
            : ScriptedTurn.FromToolCalls([new FakeToolCall(null, "write_file", $$"""{"path":"src/f{{n}}.txt","content":"x"}""")]));

        var o = await Run(backend, configure: opt => opt with { MaxSteps = 10 });

        Assert.Equal(ExecutorEnd.Interrupted, o.End);
        Assert.Equal("steps_exhausted", o.Code);
        Assert.StartsWith("Progress: wrote src/f.txt; next: tests; used ", o.Progress, StringComparison.Ordinal);
        Assert.DoesNotContain(key, o.Progress, StringComparison.Ordinal);
        Assert.Contains(SecretRedactor.Mask, o.Progress, StringComparison.Ordinal);
        Assert.NotNull(o.LeftoverCommit);
    }

    [Fact]
    public async Task RunAsync_OpenFinding_IsInTheBriefAndMustBeAnswered()
    {
        var backend = WriteNew().ToolCall("submit_result", Met).Text("done").Text("done").Text("done").Build();
        var request = Request(findings: [ExecutorBriefTests.OpenFinding()]);

        var o = await new ExecutorSession(Host(backend)).RunAsync(request, default);

        Assert.Contains("F-01 [HIGH]", backend.Requests[0].Messages[1].Text, StringComparison.Ordinal);
        Assert.Equal(ExecutorEnd.Submitted, o.End);
        Assert.Equal(["open finding F-01 has no response (RPL-020 b)"], o.Gaps);
    }
}
