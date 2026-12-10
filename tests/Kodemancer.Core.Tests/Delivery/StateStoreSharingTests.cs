using Kodemancer.Core.Delivery;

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
        var reader = new Thread(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                var r = new StateStore(Paths).Load("M2");
                if (!r.IsSuccess)
                {
                    loadErrors.Add(r.Error.ToString());
                }
            }
        });
        reader.Start();
        var saveErrors = new List<string>();
        for (var i = 0; i < 200; i++)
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
        Assert.True(reader.Join(TimeSpan.FromSeconds(30)));
        Assert.Empty(saveErrors);
        Assert.Empty(loadErrors);
    }
}
