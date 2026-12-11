using Kodemancer.Core.Permissions;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Core.Tests.Permissions;

public sealed class ApprovalBrokerTests
{
    private static readonly ApprovalContext Ctx = new("p1", "run1", AgentRole.Developer, "T01", "exec1");

    private readonly RecordingEventSink _events = new();
    private readonly InMemoryPolicyStore _store = new(CommandPolicy.Empty);

    private ApprovalBroker NewBroker(TimeSpan? timeout = null) =>
        new(p => p == "p1" ? _store : null, _events) { Timeout = timeout };

    private static ApprovalRequest Req(string command, ApprovalContext? ctx = null) => new(ctx ?? Ctx, command, Windows: false);

    private static async Task<string> WaitPendingAsync(ApprovalBroker broker, string project = "p1", int count = 1)
    {
        for (var i = 0; i < 500; i++)
        {
            var pending = broker.Pending(project);
            if (pending.Count >= count)
            {
                return pending[^1].RequestId;
            }
            await Task.Delay(10);
        }
        throw new TimeoutException("no pending request");
    }

    [Fact]
    public async Task RequestAsync_Ids_AreRandomLowercaseHex_LTP075()
    {
        var broker = NewBroker();
        var a = broker.RequestAsync(Req("make a"), CancellationToken.None);
        var b = broker.RequestAsync(Req("make b"), CancellationToken.None);
        await WaitPendingAsync(broker, count: 2);
        var ids = broker.Pending("p1").Select(p => p.RequestId).ToList();
        Assert.All(ids, id => Assert.True(ApprovalBroker.IsValidId(id)));
        Assert.NotEqual(ids[0], ids[1]);
        broker.StopExecution("p1", "exec1");
        await Task.WhenAll(a, b);
    }

    [Theory]
    [InlineData("xyz")]
    [InlineData("0123456789ABCDEF0123456789ABCDEF")]
    [InlineData("0123456789abcdef0123456789abcdef0")]
    public void Resolve_InvalidId_IsNotPending_LTP075(string id) =>
        Assert.Equal(ResolveStatus.NotPending, NewBroker().Resolve("p1", id, ApprovalDecision.Once).Status);

    [Fact]
    public async Task Resolve_OtherProjectOrTwice_IsNotPending_LTP075()
    {
        var broker = NewBroker();
        var task = broker.RequestAsync(Req("make"), CancellationToken.None);
        var id = await WaitPendingAsync(broker);
        Assert.Equal(ResolveStatus.NotPending, broker.Resolve("p2", id, ApprovalDecision.Once).Status);
        Assert.Equal(ResolveStatus.Resolved, broker.Resolve("p1", id, ApprovalDecision.Once).Status);
        Assert.Equal(ResolveStatus.NotPending, broker.Resolve("p1", id, ApprovalDecision.Once).Status);
        var outcome = await task;
        Assert.True(outcome.Approved);
        Assert.Equal(ApprovalDecision.Once, outcome.Applied);
    }

    [Fact]
    public async Task RequestAsync_OptionalTimeout_DeniesAndRemoves_LTP076()
    {
        var broker = NewBroker(TimeSpan.FromMilliseconds(50));
        var outcome = await broker.RequestAsync(Req("make"), CancellationToken.None);
        Assert.False(outcome.Approved);
        Assert.Equal(ApprovalDecision.Deny, outcome.Applied);
        Assert.Empty(broker.Pending("p1"));
        Assert.Contains(_events.Events, e => e is PermissionResolved { Applied: ApprovalDecision.Deny });
    }

    [Fact]
    public async Task RequestAsync_Cancelled_DeniesAndRemoves_LTP076()
    {
        var broker = NewBroker();
        using var cts = new CancellationTokenSource();
        var task = broker.RequestAsync(Req("make"), cts.Token);
        await WaitPendingAsync(broker);
        await cts.CancelAsync();
        var outcome = await task;
        Assert.False(outcome.Approved);
        Assert.Empty(broker.Pending("p1"));
    }

    [Fact]
    public async Task StopExecution_DeniesAllPendingOfThatExecution_LTP076()
    {
        var broker = NewBroker();
        var other = Ctx with { ExecutionId = "exec2" };
        var a = broker.RequestAsync(Req("make a"), CancellationToken.None);
        var b = broker.RequestAsync(Req("make b"), CancellationToken.None);
        var c = broker.RequestAsync(Req("make c", other), CancellationToken.None);
        await WaitPendingAsync(broker, count: 3);
        Assert.Equal(2, broker.StopExecution("p1", "exec1"));
        Assert.Equal("execution stopped", (await a).Reason);
        Assert.False((await b).Approved);
        Assert.Single(broker.Pending("p1"));
        broker.StopExecution("p1", "exec2");
        await c;
        Assert.Empty(_store.Load().Policy.Allowed);
    }

    [Fact]
    public async Task RequestAsync_NoTimeoutByDefault_WaitsForTheHuman_MarketAuditQ3()
    {
        var broker = NewBroker();
        var task = broker.RequestAsync(Req("make"), CancellationToken.None);
        var id = await WaitPendingAsync(broker);
        await Task.Delay(300);
        Assert.False(task.IsCompleted);
        Assert.Equal(ResolveStatus.Resolved, broker.Resolve("p1", id, ApprovalDecision.Once).Status); // never lost to the registration
        Assert.True((await WaitResolvedAsync(task, broker)).Approved);
    }

    /// <summary>
    /// CI ci/M3-16d: a resolved request once did not end within 10 s on Windows. Its end needs only a thread-pool turn (no lock
    /// held, no clock on this path), so a timeout now says what the pool and the registry held, to tell starvation from a hang.
    /// </summary>
    private static async Task<ApprovalOutcome> WaitResolvedAsync(Task<ApprovalOutcome> task, ApprovalBroker broker)
    {
        try
        {
            return await task.WaitAsync(TimeSpan.FromSeconds(10));
        }
        catch (TimeoutException)
        {
            Assert.Fail($"the resolved request did not end: task {task.Status}, still pending {broker.Pending("p1").Count}, "
                + $"pool threads {ThreadPool.ThreadCount}, queued work {ThreadPool.PendingWorkItemCount}, "
                + $"completed work {ThreadPool.CompletedWorkItemCount}");
            throw;
        }
    }

    [Fact]
    public async Task RequestAsync_ManyPending_NoFloodCap_MarketAudit()
    {
        // The 64-pending cap of LTP-077 guarded the web server; the in-process broker keeps every request.
        var broker = NewBroker();
        var waiting = Enumerable.Range(0, 70).Select(i => broker.RequestAsync(Req("make t" + i), CancellationToken.None)).ToList();
        await WaitPendingAsync(broker, count: 70);
        Assert.Equal(70, broker.StopExecution("p1", "exec1"));
        await Task.WhenAll(waiting);
    }

    [Theory]
    [InlineData(ApprovalDecision.Run)]
    [InlineData(ApprovalDecision.Always)]
    public async Task Resolve_OnceOnly_AppliesAsOnceWithoutGrantOrSave_MarketAuditQ7(ApprovalDecision decision)
    {
        var broker = NewBroker();
        var request = Req("npm run lint") with { Reason = "argument `../x` resolves outside the workspace", OnceOnly = true };
        var task = broker.RequestAsync(request, CancellationToken.None);
        var id = await WaitPendingAsync(broker);
        var pending = Assert.Single(broker.Pending("p1"));
        Assert.True(pending.OnceOnly);
        Assert.False(pending.AlwaysAllowed);
        Assert.Contains("outside the workspace", pending.Reason, StringComparison.Ordinal);
        var r = broker.Resolve("p1", id, decision);
        Assert.Equal(ApprovalDecision.Once, r.Applied);
        Assert.False(r.Persisted);
        Assert.True((await task).Approved);
        Assert.False(broker.HasRunGrant("p1", "run1", "npm run lint"));
        Assert.Empty(_store.Load().Policy.Allowed);
    }

    [Fact]
    public async Task Resolve_Run_DoesNotApproveOnceOnlySibling_MarketAuditQ7()
    {
        // Same grant key, but the once-only twin (e.g. out-of-root from another cwd) still waits for its own answer.
        var broker = NewBroker();
        var plain = broker.RequestAsync(Req("cat x"), CancellationToken.None);
        var plainId = await WaitPendingAsync(broker);
        var guarded = broker.RequestAsync(Req("cat x") with { OnceOnly = true, Reason = "outside" }, CancellationToken.None);
        await WaitPendingAsync(broker, count: 2);
        broker.Resolve("p1", plainId, ApprovalDecision.Run);
        Assert.True((await plain).Approved);
        Assert.False(guarded.IsCompleted);
        broker.StopExecution("p1", "exec1");
        Assert.False((await guarded).Approved);
    }

    [Fact]
    public async Task RequestAsync_OnceOnly_IgnoresExistingRunGrant_MarketAuditQ7()
    {
        var broker = NewBroker();
        var first = broker.RequestAsync(Req("make"), CancellationToken.None);
        broker.Resolve("p1", await WaitPendingAsync(broker), ApprovalDecision.Run);
        await first;
        var task = broker.RequestAsync(Req("make") with { OnceOnly = true, Reason = "r" }, CancellationToken.None);
        await WaitPendingAsync(broker);
        Assert.False(task.IsCompleted);
        broker.StopExecution("p1", "exec1");
        Assert.False((await task).Approved);
    }

    [Fact]
    public async Task RequestAsync_IdGenerationFails_DeniesAtOnce_LTP077()
    {
        var broker = new ApprovalBroker(_ => null, _events) { NewId = () => null };
        Assert.False((await broker.RequestAsync(Req("make"), CancellationToken.None)).Approved);
        Assert.Empty(_events.Events);
    }

    [Fact]
    public async Task RequestedEvent_IsRedactedAndTruncated_LTP077()
    {
        var broker = NewBroker();
        var key = "sk-" + "abcdefghijklmnop1234";
        var task = broker.RequestAsync(Req("deploy --key " + key + " " + new string('x', 3000)), CancellationToken.None);
        await WaitPendingAsync(broker);
        var requested = Assert.Single(_events.Events.OfType<PermissionRequested>()).Request;
        Assert.DoesNotContain(key, requested.Command, StringComparison.Ordinal);
        Assert.EndsWith(SecretRedactor.TruncationMarker, requested.Command, StringComparison.Ordinal);
        Assert.False(requested.AlwaysAllowed);
        Assert.Equal("secret", requested.AlwaysDeniedReason);
        broker.StopExecution("p1", "exec1");
        await task;
    }

    [Fact]
    public async Task Resolve_Run_GrantsSameKeyForRestOfRunAndResolvesSiblings_LTP078()
    {
        var broker = NewBroker();
        var first = broker.RequestAsync(Req("make all"), CancellationToken.None);
        var twin = broker.RequestAsync(Req("make   all"), CancellationToken.None);
        await WaitPendingAsync(broker, count: 2);
        var firstId = broker.Pending("p1")[0].RequestId;
        Assert.Equal(ApprovalDecision.Run, broker.Resolve("p1", firstId, ApprovalDecision.Run).Applied);
        Assert.True((await first).Approved);
        Assert.Equal(ApprovalDecision.Run, (await twin).Applied);
        Assert.True(broker.HasRunGrant("p1", "run1", "make all"));
        Assert.False(broker.HasRunGrant("p1", "run2", "make all"));
        Assert.False(broker.HasRunGrant("p2", "run1", "make all"));
        broker.EndRun("p1", "run1");
        Assert.False(broker.HasRunGrant("p1", "run1", "make all"));
    }

    [Fact]
    public async Task Resolve_RunAfterRunEnded_AppliesAsOnce_LTP078()
    {
        var broker = NewBroker();
        broker.EndRun("p1", "run1");
        var task = broker.RequestAsync(Req("make"), CancellationToken.None);
        var id = await WaitPendingAsync(broker);
        Assert.Equal(ApprovalDecision.Once, broker.Resolve("p1", id, ApprovalDecision.Run).Applied);
        Assert.True((await task).Approved);
    }

    [Fact]
    public async Task Resolve_Always_PersistsLiteral_LTP078()
    {
        var broker = NewBroker();
        var task = broker.RequestAsync(Req("npm   run lint"), CancellationToken.None);
        var id = await WaitPendingAsync(broker);
        var r = broker.Resolve("p1", id, ApprovalDecision.Always);
        Assert.Equal(ApprovalDecision.Always, r.Applied);
        Assert.True(r.Persisted);
        Assert.Contains("npm run lint", _store.Load().Policy.Allowed);
        Assert.True((await task).Approved);
    }

    [Fact]
    public async Task Resolve_AlwaysOnInterpreter_FallsBackToRunNotPersisted_LTP078()
    {
        var broker = NewBroker();
        var task = broker.RequestAsync(Req("python x.py"), CancellationToken.None);
        var id = await WaitPendingAsync(broker);
        var r = broker.Resolve("p1", id, ApprovalDecision.Always);
        Assert.Equal(ApprovalDecision.Run, r.Applied);
        Assert.False(r.Persisted);
        Assert.Empty(_store.Load().Policy.Allowed);
        await task;
    }

    [Fact]
    public async Task Resolve_AlwaysOnInterpreterAfterRunEnded_FallsBackToOnce_LTP078()
    {
        var broker = NewBroker();
        broker.EndRun("p1", "run1");
        var task = broker.RequestAsync(Req("python x.py"), CancellationToken.None);
        var id = await WaitPendingAsync(broker);
        Assert.Equal(ApprovalDecision.Once, broker.Resolve("p1", id, ApprovalDecision.Always).Applied);
        await task;
    }

    [Fact]
    public async Task Resolve_RunWithSecret_AppliesAsOnce_LTP078()
    {
        var broker = NewBroker();
        var task = broker.RequestAsync(Req("deploy --token=" + "abc" + "defghijkl"), CancellationToken.None);
        var id = await WaitPendingAsync(broker);
        Assert.Equal(ApprovalDecision.Once, broker.Resolve("p1", id, ApprovalDecision.Run).Applied);
        await task;
    }

    [Fact]
    public async Task Resolve_Deny_ReturnsBlueprintMessage_LTP074()
    {
        var broker = NewBroker();
        var task = broker.RequestAsync(Req("make"), CancellationToken.None);
        var id = await WaitPendingAsync(broker);
        broker.Resolve("p1", id, ApprovalDecision.Deny);
        var outcome = await task;
        Assert.False(outcome.Approved);
        Assert.Equal(ApprovalOutcome.DeniedMessage, outcome.Reason);
    }

    private sealed class ThrowingStore : IPolicyStore
    {
        public PolicyLoad Load() => new(CommandPolicy.Empty);

        public bool TryAddAllowed(string pattern) => throw new IOException("settings folder unreadable");
    }

    private sealed class BlockingStore : IPolicyStore
    {
        public ManualResetEventSlim Entered { get; } = new();

        public ManualResetEventSlim Release { get; } = new();

        public PolicyLoad Load() => new(CommandPolicy.Empty);

        public bool TryAddAllowed(string pattern)
        {
            Entered.Set();
            Release.Wait(TimeSpan.FromSeconds(30));
            return true;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Resolve_AlwaysWithThrowingStore_ReturnsResultAndWaiterGetsOutcome_LTP076_LTP079(bool storeLookupThrows)
    {
        var broker = new ApprovalBroker(_ => storeLookupThrows ? throw new InvalidOperationException("no store") : new ThrowingStore(), _events);
        var task = broker.RequestAsync(Req("npm run lint"), CancellationToken.None);
        var id = await WaitPendingAsync(broker);
        var r = broker.Resolve("p1", id, ApprovalDecision.Always);
        Assert.Equal(ResolveStatus.Resolved, r.Status);
        Assert.Equal(ApprovalDecision.Run, r.Applied);
        Assert.False(r.Persisted);
        var outcome = await task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(outcome.Approved);
        Assert.Single(_events.Events.OfType<PermissionSettingsWarning>());
    }

    /// <summary>
    /// M3-40: ordered by signals, timed by a manual clock. The resolution must already hold the entry (stuck in the store)
    /// when the wait limit passes; on a loaded runner a real 200 ms limit could pass before the resolution even started.
    /// </summary>
    [Fact]
    public async Task RequestAsync_TimeoutWhileResolveIsStuck_DeniesWithinGrace_LTP076()
    {
        var store = new BlockingStore();
        var clock = new ManualTimeProvider();
        var broker = new ApprovalBroker(_ => store, _events)
        {
            Timeout = TimeSpan.FromMilliseconds(200), ResolveGrace = TimeSpan.FromMilliseconds(100), Clock = clock,
        };
        var task = broker.RequestAsync(Req("npm run lint"), CancellationToken.None);
        var id = await WaitPendingAsync(broker);
        var resolving = Task.Factory.StartNew(() => broker.Resolve("p1", id, ApprovalDecision.Always),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        Assert.True(store.Entered.Wait(TimeSpan.FromSeconds(30)), "the resolution never reached the store");

        clock.Advance(TimeSpan.FromMilliseconds(200)); // the wait limit passes while the resolution is stuck
        await WaitForTimersAsync(clock, task, "the grace period was never armed");
        Assert.False(task.IsCompleted, "denied before the grace period");
        clock.Advance(TimeSpan.FromMilliseconds(100)); // the grace period passes too

        var outcome = await task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.False(outcome.Approved);
        store.Release.Set();
        Assert.Equal(ResolveStatus.Resolved, (await resolving.WaitAsync(TimeSpan.FromSeconds(30))).Status);
    }

    /// <summary>Waits (bounded) until a timer is armed on <paramref name="clock"/>, failing if <paramref name="task"/> ends first.</summary>
    private static async Task WaitForTimersAsync(ManualTimeProvider clock, Task task, string message)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (clock.ActiveTimers == 0)
        {
            Assert.False(task.IsCompleted, message + $" (the request ended: {task.Status})");
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), message);
            await Task.Delay(10);
        }
    }

    [Theory]
    // F-01: "always" keeps the raw program form and never widens a path-qualified program to the bare name.
    [InlineData("/ws/x/git status", false)]
    [InlineData("/usr/bin/git status", true)]
    public async Task Resolve_AlwaysOnPathQualifiedProgram_NeverPersistsBareName_LTP054_LTP079(string command, bool persisted)
    {
        var broker = NewBroker();
        var task = broker.RequestAsync(Req(command), CancellationToken.None);
        var id = await WaitPendingAsync(broker);
        Assert.Equal(persisted, broker.Resolve("p1", id, ApprovalDecision.Always).Persisted);
        await task;
        var allowed = _store.Load().Policy.Allowed;
        Assert.DoesNotContain("git status", allowed);
        Assert.Equal(persisted, allowed.Contains(command));
        Assert.Equal(Verdict.NeedsApproval, CommandEvaluator.Evaluate(["git", "status"], _store.Load().Policy, AgentRole.Developer, windows: false).Verdict);
    }

    [Fact]
    public async Task EndRun_RemembersABoundedNumberOfRuns_LTP078()
    {
        var broker = NewBroker();
        broker.EndRun("p1", "run1");
        for (var i = 0; i < ApprovalBroker.MaxEndedRuns; i++)
        {
            broker.EndRun("p1", "old" + i);
        }
        var task = broker.RequestAsync(Req("make"), CancellationToken.None);
        var id = await WaitPendingAsync(broker);
        // run1 was forgotten (oldest first), so "run" is granted again instead of falling back to once.
        Assert.Equal(ApprovalDecision.Run, broker.Resolve("p1", id, ApprovalDecision.Run).Applied);
        await task;
    }
}
