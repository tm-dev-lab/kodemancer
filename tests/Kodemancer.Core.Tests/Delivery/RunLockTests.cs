using System.Collections.Concurrent;
using Kodemancer.Core.Delivery;

namespace Kodemancer.Core.Tests.Delivery;

public sealed class RunLockTests : IDisposable
{
    private static readonly DateTimeOffset T0 = DateTimeOffset.UnixEpoch.AddDays(20000);

    private readonly string _dir = Directory.CreateTempSubdirectory("km-lock-").FullName;

    /// <summary>The fake process table shared by every probe of a test: PID → start time of a live process.</summary>
    private readonly ConcurrentDictionary<int, DateTimeOffset> _live = new();

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string LockPath => Path.Combine(_dir, "state", "M2.lock");

    private FakeProbe Probe(int pid, DateTimeOffset? started = null)
    {
        _live[pid] = started ?? T0.AddMinutes(pid);
        return new FakeProbe(pid, _live);
    }

    private sealed class FakeProbe(int pid, ConcurrentDictionary<int, DateTimeOffset> live) : IProcessProbe
    {
        public int CurrentPid => pid;

        public DateTimeOffset? StartTimeOf(int other) => live.TryGetValue(other, out var t) ? t : null;
    }

    [Fact]
    public void Acquire_NoLock_CreatesItAndDisposeRemovesIt()
    {
        var r = RunLock.Acquire(LockPath, Probe(10));
        Assert.True(r.IsSuccess);
        Assert.Null(r.Value.Takeover); // no stale-lock proof without a takeover (M2-03)
        Assert.Contains("\"pid\":10", File.ReadAllText(LockPath), StringComparison.Ordinal);
        r.Value.Dispose();
        Assert.False(File.Exists(LockPath));
    }

    [Fact]
    public void Acquire_HeldByLiveProcess_IsLockHeld()
    {
        using var first = RunLock.Acquire(LockPath, Probe(10)).Value;
        var second = RunLock.Acquire(LockPath, Probe(11));
        Assert.Equal(DeliveryCodes.LockHeld, second.Error.Code);
        Assert.Contains("PID 10", second.Error.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Acquire_HolderDied_TakesOverStaleLock()
    {
        var stale = RunLock.Acquire(LockPath, Probe(10)).Value;
        _live.TryRemove(10, out _);
        var r = RunLock.Acquire(LockPath, Probe(11));
        Assert.True(r.IsSuccess);
        Assert.Equal("M2", r.Value.Takeover?.SpecId); // proof for clearing stale Git locks (M2-03)
        Assert.Contains("\"pid\":11", File.ReadAllText(LockPath), StringComparison.Ordinal);
        stale.Dispose(); // Not ours any more: must not remove the new owner's lock.
        Assert.True(File.Exists(LockPath));
        r.Value.Dispose();
    }

    [Fact]
    public void Acquire_PidReusedWithOtherStartTime_TakesOverStaleLock()
    {
        RunLock.Acquire(LockPath, Probe(10));
        _live[10] = T0.AddDays(1); // Same PID, a different process.
        Assert.True(RunLock.Acquire(LockPath, Probe(11)).IsSuccess);
    }

    [Fact]
    public void Acquire_OldUnreadableLock_IsStale()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(LockPath)!);
        File.WriteAllText(LockPath, "{\"pid\":");
        File.SetLastWriteTimeUtc(LockPath, DateTime.UtcNow.AddMinutes(-5));
        Assert.True(RunLock.Acquire(LockPath, Probe(11)).IsSuccess);
    }

    [Fact]
    public void Acquire_FreshEmptyLock_IsHeldWhileBeingWritten()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(LockPath)!);
        File.WriteAllText(LockPath, "");
        Assert.Equal(DeliveryCodes.LockHeld, RunLock.Acquire(LockPath, Probe(11)).Error.Code);
    }

    [Fact]
    public void Acquire_ConcurrentTakeoverOfStaleLock_ExactlyOneWins()
    {
        for (var round = 0; round < 20; round++)
        {
            var stale = RunLock.Acquire(LockPath, Probe(1000)).Value;
            _live.TryRemove(1000, out _);
            const int contenders = 8;
            var probes = Enumerable.Range(1, contenders).Select(i => Probe(i)).ToList();
            using var barrier = new Barrier(contenders);
            var results = new Kodemancer.Core.Models.Result<RunLock, DeliveryError>[contenders];
            var threads = probes.Select((p, i) => new Thread(() =>
            {
                barrier.SignalAndWait(TimeSpan.FromSeconds(10));
                results[i] = RunLock.Acquire(LockPath, p);
            })).ToList();
            threads.ForEach(t => t.Start());
            Assert.All(threads, t => Assert.True(t.Join(TimeSpan.FromSeconds(30))));
            var winners = results.Where(r => r.IsSuccess).ToList();
            Assert.Single(winners);
            Assert.All(results.Where(r => !r.IsSuccess), r => Assert.Equal(DeliveryCodes.LockHeld, r.Error.Code));
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(LockPath)!, "*.takeover"));
            winners[0].Value.Dispose();
            stale.Dispose();
            Assert.False(File.Exists(LockPath));
        }
    }

    [Fact]
    public void Acquire_LockFileHeldOpenExclusively_IsLockHeldNotIoError()
    {
        RunLock.Acquire(LockPath, Probe(10));
        _live.TryRemove(10, out _); // Stale by content: only the open handle stands in the way.
        using (new FileStream(LockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var r = RunLock.Acquire(LockPath, Probe(11));
            Assert.True(r.Error.Code == DeliveryCodes.LockHeld, r.Error.Detail);
        }
        Assert.True(RunLock.Acquire(LockPath, Probe(11)).IsSuccess);
    }

    [Fact]
    public void Acquire_StaleLockDuringOtherTakeover_IsLockHeldAndKeepsLock()
    {
        RunLock.Acquire(LockPath, Probe(10));
        _live.TryRemove(10, out _);
        File.WriteAllText(LockPath + ".takeover", "busy");
        Assert.Equal(DeliveryCodes.LockHeld, RunLock.Acquire(LockPath, Probe(11)).Error.Code);
        Assert.Contains("\"pid\":10", File.ReadAllText(LockPath), StringComparison.Ordinal);
    }

    [Fact]
    public void Acquire_TakeoverMarkerLeftByCrash_IsAbandoned()
    {
        RunLock.Acquire(LockPath, Probe(10));
        _live.TryRemove(10, out _);
        File.WriteAllText(LockPath + ".takeover", "crashed");
        File.SetLastWriteTimeUtc(LockPath + ".takeover", DateTime.UtcNow.AddMinutes(-5));
        Assert.True(RunLock.Acquire(LockPath, Probe(11)).IsSuccess);
        Assert.False(File.Exists(LockPath + ".takeover"));
    }

    [Fact]
    public void SystemProbe_CurrentProcess_SameStartTimeOnEveryRead()
    {
        var probe = new SystemProcessProbe();
        var a = probe.StartTimeOf(probe.CurrentPid);
        var b = probe.StartTimeOf(probe.CurrentPid);
        Assert.NotNull(a);
        Assert.NotNull(b);
        Assert.True((a.Value - b.Value).Duration() <= TimeSpan.FromSeconds(1)); // RunLock's tolerance
        using var held = RunLock.Acquire(LockPath, probe).Value;
        Assert.Equal(DeliveryCodes.LockHeld, RunLock.Acquire(LockPath, probe).Error.Code);
    }

    [Fact]
    public void Acquire_OwnStartTimeUnreadable_IsLockUnverifiableAndWritesNothing()
    {
        var probe = new FakeProbe(12, _live); // PID 12 is not in the process table: its start time cannot be read.
        Assert.Equal(DeliveryCodes.LockUnverifiable, RunLock.Acquire(LockPath, probe).Error.Code);
        Assert.False(File.Exists(LockPath));
    }

    [Fact]
    public void SystemProbe_NoSuchProcess_IsNull() => Assert.Null(new SystemProcessProbe().StartTimeOf(int.MaxValue));

    /// <summary>M3-28: the app tells a run the command line holds from its own by the holder's PID.</summary>
    [Fact]
    public void HolderPid_HeldLock_IsItsPid_NoneOrDamaged_IsNull()
    {
        Assert.Null(RunLock.HolderPid(LockPath));
        using (RunLock.Acquire(LockPath, Probe(10)).Value)
            Assert.Equal(10, RunLock.HolderPid(LockPath));
        Assert.Null(RunLock.HolderPid(LockPath));

        File.WriteAllText(LockPath, "not json");
        Assert.Null(RunLock.HolderPid(LockPath));
    }
}
