using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Models;
using Kodemancer.Core.Tools.Commands;

namespace Kodemancer.Core.Tests.Delivery.Runner;

/// <summary>Decision Log M1 Q2: <c>setup-done</c> verifies with the refreshed environment and resumes the same attempt.</summary>
public sealed class HostSetupResumeTests : IDisposable
{
    private static readonly TaskDocument T1 = RunnerFixture.Doc("T1");
    private static readonly HostSetupRequest Setup = new("a toolchain", "the build needs it", "build output", ["install it"], HostSetupScope.User, "tool --version");

    private readonly RunnerFixture _fx = new();
    private readonly FakeRunner _commands = new();
    private readonly string _bin = Path.Combine(Path.GetTempPath(), "km-setup-bin-" + Guid.NewGuid().ToString("N"));
    private readonly FakeHost _host = new();

    public HostSetupResumeTests()
    {
        Directory.CreateDirectory(_bin);
        File.WriteAllText(Path.Combine(_bin, OperatingSystem.IsWindows() ? "tool.exe" : "tool"), "x");
        _host.Values = new Dictionary<string, string> { ["PATH"] = _bin, ["PATHEXT"] = ".EXE" }; // only the "registry" knows the tool
    }

    [Fact]
    public async Task Resume_VerifyPasses_ResumesSameAttemptWithNothingCounted_Q2()
    {
        var parked = await Park();
        _commands.ExitCode = 0;

        var resumed = await Service().ResumeAsync(RunnerFixture.Spec, "T1", CancellationToken.None);

        Assert.True(resumed.IsSuccess, resumed.ToString());
        var t = _fx.TaskState("T1");
        Assert.Equal(DeliveryTaskStatus.InProgress, t.Status);
        Assert.Null(t.HostSetup);
        Assert.Equal((parked.Attempts, parked.AttemptLog.Count, parked.TestCycles, parked.ReviewRetries, parked.Interruptions),
            (t.Attempts, t.AttemptLog.Count, t.TestCycles, t.ReviewRetries, t.Interruptions));
        Assert.Equal(_bin, CommandEnvironment.Get(_commands.Specs[0].Environment, "PATH", OperatingSystem.IsWindows()));

        var refreshed = 0;
        var report = await _fx.Runner(new RunnerOptions { RefreshHostEnvironment = () => refreshed++ }).RunAsync(RunnerFixture.Spec, [RunnerFixture.Task(T1)], CancellationToken.None);

        Assert.Equal(RunEnd.Completed, report.End);
        Assert.Equal(1, refreshed);
        Assert.Single(_fx.TaskState("T1").AttemptLog); // the same attempt went on
    }

    [Fact]
    public async Task Resume_VerifyFails_StaysParkedWithCodedRedactedOutput_Q2()
    {
        var parked = await Park();
        _commands.ExitCode = 1;
        _commands.Output = "not found; token sk-" + "abcdefghijklmnopqrstuvwxyz123456";

        var resumed = await Service().ResumeAsync(RunnerFixture.Spec, "T1", CancellationToken.None);

        Assert.Equal(RunnerCodes.HostSetupVerifyFailed, resumed.Error.Code);
        var t = _fx.TaskState("T1");
        Assert.Equal(DeliveryTaskStatus.NeedsYou, t.Status);
        Assert.Equal(Setup.VerifyCommand, t.HostSetup?.VerifyCommand);
        Assert.StartsWith(RunnerCodes.HostSetupVerifyFailed, t.NeedsYou[^1].Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("abcdefghijklmnop", t.NeedsYou[^1].Detail, StringComparison.Ordinal);
        Assert.Equal((parked.Attempts, parked.AttemptLog.Count), (t.Attempts, t.AttemptLog.Count));
    }

    [Fact]
    public async Task Run_HostSetupWaitThroughReconcile_WaitAndRequestSurvive_ThenResumes_M2_12()
    {
        var parked = await Park();
        var dirty = Path.Combine(_fx.Layout.TaskPath(RunnerFixture.Spec, "T1"), "uncommitted.txt");
        File.WriteAllText(dirty, "work the session left\n");

        var again = await _fx.Runner().RunAsync(RunnerFixture.Spec, [RunnerFixture.Task(T1)], CancellationToken.None);

        Assert.NotEqual(RunEnd.Completed, again.End);
        var t = _fx.TaskState("T1");
        Assert.Equal((DeliveryTaskStatus.NeedsYou, NeedsYouKind.HostSetup), (t.Status, t.NeedsYou[^1].Kind));
        Assert.Equal((parked.HostSetup!.VerifyCommand, parked.HostSetup.VerifyWithheld), (t.HostSetup?.VerifyCommand, t.HostSetup?.VerifyWithheld));
        Assert.Equal(parked.HostSetup.Commands, t.HostSetup!.Commands);
        Assert.Equal((parked.Attempts, parked.AttemptLog.Count), (t.Attempts, t.AttemptLog.Count));
        Assert.True(File.Exists(dirty)); // a wait is not a killed session: no WIP commit, nothing cleaned

        _commands.ExitCode = 0;
        Assert.True((await Service().ResumeAsync(RunnerFixture.Spec, "T1", CancellationToken.None)).IsSuccess);
        var report = await _fx.Runner().RunAsync(RunnerFixture.Spec, [RunnerFixture.Task(T1)], CancellationToken.None);
        Assert.Equal(RunEnd.Completed, report.End);
        Assert.Single(_fx.TaskState("T1").AttemptLog);
    }

    [Fact]
    public async Task Resume_DeadRunsLock_TakenOverWithItsGitLocksCleared_M2_12()
    {
        await Park();
        _ = RunLock.Acquire(_fx.Paths.LockFile(RunnerFixture.Spec), new DeadProbe()).Value;
        var refLock = Path.Combine(_fx.Main.GitDir, "refs", "heads", "kodemancer", RunnerFixture.Spec + ".lock");
        File.WriteAllText(refLock, "");
        _commands.ExitCode = 0;

        var resumed = await Service().ResumeAsync(RunnerFixture.Spec, "T1", CancellationToken.None);

        Assert.True(resumed.IsSuccess, resumed.ToString());
        Assert.False(File.Exists(refLock));
    }

    [Fact]
    public async Task Resume_TaskNotWaitingForHostSetup_NotWaitingHostSetup()
    {
        _fx.Approve("T1");

        var resumed = await Service().ResumeAsync(RunnerFixture.Spec, "T1", CancellationToken.None);

        Assert.Equal(RunnerCodes.NotWaitingHostSetup, resumed.Error.Code);
        Assert.Empty(_commands.Specs);
    }

    [Fact]
    public async Task Resume_UnknownSpecOrTask_Coded()
    {
        _fx.Approve("T1");

        Assert.Equal(RunnerCodes.SpecNotFound, (await Service().ResumeAsync("S9", "T1", CancellationToken.None)).Error.Code);
        Assert.Equal(RunnerCodes.SpecNotFound, (await Service().ResumeAsync("../x", "T1", CancellationToken.None)).Error.Code);
        Assert.Equal(RunnerCodes.TaskNotFound, (await Service().ResumeAsync(RunnerFixture.Spec, "T9", CancellationToken.None)).Error.Code);
    }

    [Fact]
    public async Task Unblock_StuckHostSetupWait_RetryReopensAndClearsSetup_ContinueNotOffered_F01()
    {
        // A wait parked before the request-time check (or whose verify can never pass): setup-done can only refuse it.
        await Park(Setup with { VerifyCommand = "cmd /c tool --version" });
        var refused = await Service().ResumeAsync(RunnerFixture.Spec, "T1", CancellationToken.None);
        Assert.Equal(RunnerCodes.HostSetupVerifyFailed, refused.Error.Code);
        Assert.Contains(ProofCodes.ShellWrapper, refused.Error.Detail, StringComparison.Ordinal);
        Assert.Equal(["retry", "revise_task"], Unblock.OptionsFor(_fx.TaskState("T1"), TaskTier.Normal).Select(o => o.Id));

        var cont = _fx.Runner().Unblock(RunnerFixture.Spec, T1, "continue", null);
        var retried = _fx.Runner().Unblock(RunnerFixture.Spec, T1, "retry", "use a plain verify command");

        Assert.Equal(RunnerCodes.UnknownOption, cont.Error.Code);
        Assert.Contains("setup-done", cont.Error.Detail, StringComparison.Ordinal);
        Assert.True(retried.IsSuccess, retried.ToString());
        var reopened = _fx.TaskState("T1");
        Assert.Equal((DeliveryTaskStatus.Todo, (HostSetupRequest?)null), (reopened.Status, reopened.HostSetup));
        var report = await _fx.Runner().RunAsync(RunnerFixture.Spec, [RunnerFixture.Task(T1)], CancellationToken.None);
        Assert.Equal(RunEnd.Completed, report.End);
    }

    [Fact]
    public async Task Park_SecretsInRequest_StoredRedacted_WithheldVerifyNeverRuns_F03()
    {
        var token = "sk-" + "abcdefghijklmnopqrstuvwxyz123456";
        await Park(Setup with { What = "a toolchain " + token, Commands = ["install --key " + token], VerifyCommand = "tool --token " + token }, check: false);

        var stored = File.ReadAllText(new DeliveryPaths(_fx.RepoPath).StateFile(RunnerFixture.Spec));
        var parked = _fx.TaskState("T1");
        var resumed = await Service().ResumeAsync(RunnerFixture.Spec, "T1", CancellationToken.None);

        Assert.DoesNotContain(token, stored, StringComparison.Ordinal);
        Assert.True(parked.HostSetup?.VerifyWithheld);
        Assert.DoesNotContain(token, parked.NeedsYou[^1].Detail, StringComparison.Ordinal);
        Assert.Equal(RunnerCodes.HostSetupVerifyWithheld, resumed.Error.Code);
        Assert.DoesNotContain(token, resumed.Error.Detail, StringComparison.Ordinal);
        Assert.Empty(_commands.Specs);
        Assert.Equal(DeliveryTaskStatus.NeedsYou, _fx.TaskState("T1").Status);
    }

    [Fact]
    public void Redacted_CleanRequest_Unchanged_NotWithheld_F03()
    {
        var redacted = HostSetupResume.Redacted(Setup);

        Assert.Equal((Setup.What, Setup.Why, Setup.Origin, Setup.VerifyCommand, false),
            (redacted.What, redacted.Why, redacted.Origin, redacted.VerifyCommand, redacted.VerifyWithheld));
        Assert.Equal(Setup.Commands, redacted.Commands);
    }

    [Fact]
    public void Persistent_DropsLogonSessionVariables_F04()
    {
        var host = new Dictionary<string, string> { ["USERNAME"] = "SYSTEM", ["processor_architecture"] = "AMD64", ["Path"] = "p", ["TEMP"] = "t" };

        Assert.Equal(["Path", "TEMP"], HostSetupResume.Persistent(host).Select(v => v.Key));
        Assert.Equal(Environment.GetEnvironmentVariable("USERNAME") ?? "",
            (string?)HostSetupResume.Refreshed(host)["USERNAME"] ?? "");
        Assert.Equal("t", HostSetupResume.Refreshed(host)["TEMP"]);
    }

    [Fact]
    public void ApplyToProcess_SkipsLogonSessionVariables_F04()
    {
        var name = "KM_F04_" + Guid.NewGuid().ToString("N");
        var before = Environment.GetEnvironmentVariable("USERNAME");
        _host.Values = new Dictionary<string, string> { ["USERNAME"] = "SYSTEM-" + name, [name] = "set" };
        try
        {
            HostSetupResume.ApplyToProcess(_host);

            Assert.Equal("set", Environment.GetEnvironmentVariable(name));
            Assert.Equal(before, Environment.GetEnvironmentVariable("USERNAME"));
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, null);
        }
    }

    private async Task<TaskState> Park(HostSetupRequest? setup = null, bool check = true)
    {
        setup ??= Setup;
        _fx.Approve("T1");
        _fx.Executor.Script.Enqueue(_ => new ExecutorOutcome(ExecutorEnd.NeedsYou, "host_setup_needed")
        {
            NeedsYou = NeedsYouKind.HostSetup, HostSetup = setup, Detail = setup.What,
        });
        var report = await _fx.Runner().RunAsync(RunnerFixture.Spec, [RunnerFixture.Task(T1)], CancellationToken.None);
        Assert.Equal(RunEnd.NeedsYou, report.End);
        var parked = _fx.TaskState("T1");
        if (check)
        {
            Assert.Equal(setup.VerifyCommand, parked.HostSetup?.VerifyCommand); // persisted for setup-done
            Assert.Equal(setup.Commands, parked.HostSetup!.Commands);
        }
        return parked;
    }

    [Fact]
    public async Task Resume_VerifyPasses_RaisesHostSetupClearedAndKeepsThePhase_M303()
    {
        await Park();
        Assert.Equal(TaskPhase.Executing, _fx.TaskState("T1").Phase); // parked mid-session: the card stays in Building
        _commands.ExitCode = 0;
        var events = new List<Kodemancer.Core.Delivery.Events.DeliveryEvent>();

        Assert.True((await Service(new Listener(events)).ResumeAsync(RunnerFixture.Spec, "T1", CancellationToken.None)).IsSuccess);

        var cleared = Assert.IsType<Kodemancer.Core.Delivery.Events.NeedsYouCleared>(events[0]);
        Assert.Equal(("T1", NeedsYouKind.HostSetup, "host_setup_needed"), (cleared.TaskId, cleared.Kind, cleared.Code));
        var moved = Assert.IsType<Kodemancer.Core.Delivery.Events.TaskPhaseChanged>(Assert.Single(events.Skip(1)));
        Assert.Equal((DeliveryTaskStatus.InProgress, TaskPhase.Executing), (moved.Status, moved.Phase));
    }

    private sealed class Listener(List<Kodemancer.Core.Delivery.Events.DeliveryEvent> into) : Kodemancer.Core.Delivery.Events.IDeliveryEvents
    {
        public void Publish(Kodemancer.Core.Delivery.Events.DeliveryEvent e) => into.Add(e);
    }

    private HostSetupResume Service(Kodemancer.Core.Delivery.Events.IDeliveryEvents? events = null) => new(_fx.Main, _fx.Layout, _commands, _host,
        new ProofOptions { IsExecutable = File.Exists, Limits = new ResourceLimits(512 * ResourceLimits.MiB, 64) }, events: events);

    public void Dispose()
    {
        _fx.Dispose();
        Directory.Delete(_bin, recursive: true);
    }

    private sealed class DeadProbe : IProcessProbe
    {
        public int CurrentPid => int.MaxValue - 1;

        public DateTimeOffset? StartTimeOf(int pid) => DateTimeOffset.UnixEpoch;
    }

    private sealed class FakeHost : IHostEnvironmentSource
    {
        public IReadOnlyDictionary<string, string>? Values { get; set; }

        public IReadOnlyDictionary<string, string>? Read() => Values;
    }

    private sealed class FakeRunner : ICommandRunner
    {
        public int ExitCode { get; set; }

        public string Output { get; set; } = "v1";

        public List<CommandSpec> Specs { get; } = [];

        public Task<CommandResult> RunAsync(CommandSpec spec, CancellationToken ct)
        {
            Specs.Add(spec);
            return Task.FromResult(new CommandResult
            {
                Termination = CommandTermination.Exited, ExitCode = ExitCode, Stdout = Output, StdoutBytes = Output.Length,
                Duration = TimeSpan.FromMilliseconds(1), Timeout = spec.Timeout, Limits = spec.Limits,
            });
        }
    }
}
