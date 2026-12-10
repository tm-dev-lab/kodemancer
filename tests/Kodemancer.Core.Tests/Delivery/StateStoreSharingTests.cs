using Kodemancer.Core.Delivery;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Tests.Delivery;

/// <summary>
/// Readers and writers of state files at the same time (Windows sharing): a concurrent <c>status</c>, a scanner or the
/// indexer may hold the file open while the orchestrator saves. On Windows any open handle, even one sharing Delete,
/// blocks the replace: Save retries briefly (our own reads are short, so they are outlasted) and otherwise reports
/// <c>file_busy</c> with the file unchanged, so the caller can retry. Unix has no mandatory sharing.
/// </summary>
public sealed class StateStoreSharingTests : IDisposable
{
    private readonly string _repo = Directory.CreateTempSubdirectory("km-sharing-").FullName;

    public void Dispose() => Directory.Delete(_repo, recursive: true);

    private DeliveryPaths Paths => new(_repo);

    private static SpecState State(SpecStatus status) => new() { SpecId = "M2", Status = status, Tasks = [new TaskState { TaskId = "T01" }] };

    [Theory]
    [InlineData(FileShare.Read)]
    [InlineData(FileShare.ReadWrite | FileShare.Delete)]
    public void Save_WhileAnyHandleStaysOpen_IsFileBusyOnWindowsThenSucceedsAfterClose_DLV006(FileShare share)
    {
        var store = new StateStore(Paths);
        var first = store.Save(State(SpecStatus.Draft), null).Value;
        var before = File.ReadAllBytes(Paths.StateFile("M2"));
        DeliveryError? error = null;
        using (new FileStream(Paths.StateFile("M2"), FileMode.Open, FileAccess.Read, share))
        {
            var r = store.Save(State(SpecStatus.InProgress), first.Hash);
            error = r.IsSuccess ? null : r.Error;
        }
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(DeliveryCodes.FileBusy, error?.Code);
            Assert.Equal(before, File.ReadAllBytes(Paths.StateFile("M2")));
            Assert.Empty(Directory.GetFiles(Paths.StateDir, "*.tmp"));
            var retried = store.Save(State(SpecStatus.InProgress), first.Hash); // The handle is closed now.
            Assert.True(retried.IsSuccess, retried.IsSuccess ? null : retried.Error.ToString());
        }
        else
        {
            Assert.True(error is null, error?.ToString()); // No mandatory sharing on Unix: the rename goes through.
        }
        Assert.Equal(SpecStatus.InProgress, store.Load("M2").Value.State!.Status);
        Assert.Empty(Directory.GetFiles(Paths.StateDir, "*.tmp"));
    }

    [Fact]
    public void Save_WhileOurLoadsRunConcurrently_EverySaveAndLoadSucceeds_DLV006()
    {
        var store = new StateStore(Paths);
        var hash = store.Save(State(SpecStatus.Draft), null).Value.Hash;
        using var stop = new CancellationTokenSource();
        var loadErrors = new System.Collections.Concurrent.ConcurrentBag<string>();
        var readers = Enumerable.Range(0, 2).Select(_ => new Thread(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                var r = new StateStore(Paths).Load("M2");
                if (!r.IsSuccess)
                {
                    loadErrors.Add(r.Error.ToString());
                }
            }
        })).ToList();
        readers.ForEach(t => t.Start());
        var saveErrors = new List<string>();
        for (var i = 0; i < 500; i++)
        {
            var r = store.Save(State(i % 2 == 0 ? SpecStatus.InProgress : SpecStatus.Draft), hash);
            if (r.IsSuccess)
            {
                hash = r.Value.Hash;
            }
            else
            {
                saveErrors.Add(r.Error.ToString());
            }
        }
        stop.Cancel();
        Assert.All(readers, t => Assert.True(t.Join(TimeSpan.FromSeconds(30))));
        Assert.Empty(saveErrors);
        Assert.Empty(loadErrors);
    }

    /// <summary>
    /// Another handle that shares nothing (Windows: FileShare.None; Unix: .NET's advisory lock, which our shared read
    /// also takes) makes the save's compare-before-write read contend. The contention reaches the outermost retry,
    /// which sleeps without holding the in-process lock, so the save goes through once the handle closes and a
    /// concurrent Load is not stalled behind the save's sleeps for the whole budget.
    /// </summary>
    [Fact]
    public void Save_WhileReadSideIsContendedThenReleased_SucceedsWithoutSleepingUnderTheGuard_DLV006()
    {
        var store = new StateStore(Paths);
        var file = Paths.StateFile("M2");
        var first = store.Save(State(SpecStatus.Draft), null).Value;
        var sleepsBefore = Volatile.Read(ref SharedFile.Sleeps);
        var holder = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
        // Release and load run on dedicated threads, never the thread pool: a starved pool (xUnit runs classes in
        // parallel on a loaded CI runner) must not delay the release past the product's retry budget. The release is
        // keyed to an observed event (the save sleeping in its retry), not to a wall-clock delay from here.
        using var retrying = new ManualResetEventSlim();
        var releaser = new Thread(() =>
        {
            try
            {
                var waited = System.Diagnostics.Stopwatch.StartNew();
                while (Volatile.Read(ref SharedFile.Sleeps) <= sleepsBefore && waited.Elapsed < SharedFile.Budget / 2)
                {
                    Thread.Sleep(2);
                }
                retrying.Set();
                Thread.Sleep(300); // Hold the contention while the concurrent load runs against it.
            }
            finally
            {
                retrying.Set();
                holder.Dispose();
            }
        });
        (string? Error, TimeSpan Elapsed) loadOutcome = default;
        var loader = new Thread(() =>
        {
            retrying.Wait(); // Starts once the save is already retrying.
            var loadClock = System.Diagnostics.Stopwatch.StartNew();
            var r = new StateStore(Paths).Load("M2");
            loadOutcome = (r.IsSuccess ? null : r.Error.ToString(), loadClock.Elapsed);
        });
        releaser.Start();
        loader.Start();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Result<StateSnapshot, DeliveryError> saved;
        try
        {
            saved = store.Save(State(SpecStatus.InProgress), first.Hash);
        }
        finally
        {
            // The handle is closed before any assert (and before Dispose deletes the folder).
            releaser.Join();
            loader.Join();
        }
        var saveTime = clock.Elapsed;
        var (loadError, loadTime) = loadOutcome;

        Assert.True(saved.IsSuccess, saved.IsSuccess ? null : saved.Error.ToString());
        Assert.True(saveTime < SharedFile.Budget, $"save took {saveTime}");
        Assert.True(loadError is null, loadError);
        Assert.True(loadTime < SharedFile.Budget / 2, $"load took {loadTime}"); // Not stalled for the whole budget.
        Assert.True(Volatile.Read(ref SharedFile.Sleeps) > sleepsBefore); // The contention was retried, not absent.
        Assert.Equal(0, Volatile.Read(ref SharedFile.SleepsUnderGuard));
        Assert.Equal(SpecStatus.InProgress, store.Load("M2").Value.State!.Status);
        Assert.Empty(Directory.GetFiles(Paths.StateDir, "*.tmp"));
    }

    [Fact]
    public void Retry_NestedUnderTheGuard_RunsOnceAndPropagatesContentionWithoutSleeping_DLV006()
    {
        var path = Path.Combine(_repo, "nested.json");
        var attempts = 0;
        var outer = 0;
        var result = SharedFile.Retry(path, () =>
        {
            outer++;
            // The inner retry must not sleep under the outer attempt's lock: it throws straight to the outer retry.
            return SharedFile.Retry(path, () => ++attempts < 3 ? throw Contention() : attempts);
        });
        Assert.Equal(3, result);
        Assert.Equal(3, outer); // Each contention was retried by the outermost retry, one attempt per inner call.
        Assert.Equal(0, Volatile.Read(ref SharedFile.SleepsUnderGuard));
    }

    private static IOException Contention() =>
        new("busy", OperatingSystem.IsWindows() ? 32 : OperatingSystem.IsMacOS() ? 35 : 11);
}
