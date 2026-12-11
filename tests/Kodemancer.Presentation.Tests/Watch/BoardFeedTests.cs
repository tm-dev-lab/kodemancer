using Kodemancer.Core.Models;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Tests.Board;
using Kodemancer.Presentation.Watch;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Presentation.Tests.Watch;

public sealed class BoardFeedTests
{
    private static readonly string Root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "km-feed"));

    private static readonly ProjectSnapshot Empty = new("km-feed", "main", true, null, [], [], [], []);

    private readonly FakeFileWatch _watch = new();
    private readonly ManualTimeProvider _time = new();
    private int _loads;

    private BoardFeed Feed(Func<Result<ProjectSnapshot, PresentationError>>? load = null) =>
        new(Root, load ?? (() =>
        {
            _loads++;
            return Empty with { Branch = "b" + _loads };
        }), _watch, _time, TimeSpan.FromMilliseconds(250));

    private static string Under(string relative) => Path.Combine(Root, relative);

    [Fact]
    public void Start_ReadsOnceAndWatchesTheProject()
    {
        using var feed = Feed();

        var state = feed.Start();

        Assert.Equal(("b1", 1, Root), (state.Snapshot!.Branch, state.Version, _watch.Folder));
        Assert.Null(state.WatchError);
    }

    [Fact]
    public void Change_BurstOfWrites_ReloadsOnceAfterTheQuietPeriod()
    {
        using var feed = Feed();
        var seen = new List<BoardState>();
        feed.Changed += seen.Add;
        feed.Start();

        _watch.Raise(Under(".kodemancer/state/012.json"));
        _time.Advance(TimeSpan.FromMilliseconds(200));
        _watch.Raise(Under(".kodemancer/state/012.spend.jsonl"));
        _time.Advance(TimeSpan.FromMilliseconds(200));
        Assert.Equal(1, _loads);

        _time.Advance(TimeSpan.FromMilliseconds(50));

        Assert.Equal(2, _loads);
        Assert.Equal(["b1", "b2"], seen.Select(s => s.Snapshot!.Branch));
    }

    [Theory]
    [InlineData(".kodemancer/specs/012/tasks/T01.md", true)]
    [InlineData(".kodemancer/state/012.lock", true)]
    [InlineData(".git/refs/heads/kodemancer/012", true)]
    [InlineData(".git/HEAD", true)]
    [InlineData(".git/packed-refs", true)]
    [InlineData(".kodemancer/logs/session.jsonl", false)]
    [InlineData("src/export/csv.ts", false)]
    [InlineData(".git/objects/ab/cdef", false)]
    public void IsRelevant_OnlyBoardFiles(string relative, bool relevant) =>
        Assert.Equal(relevant, BoardFeed.IsRelevant(Root, new FileChange(Under(relative))));

    [Fact]
    public void Change_IrrelevantPath_NoReload()
    {
        using var feed = Feed();
        feed.Start();

        _watch.Raise(Under("src/export/csv.ts"));
        _time.Advance(TimeSpan.FromSeconds(5));

        Assert.Equal(1, _loads);
    }

    [Fact]
    public void Change_Overflow_ReloadsEverything()
    {
        using var feed = Feed();
        feed.Start();

        _watch.RaiseOverflow();
        _time.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(2, _loads);
    }

    [Fact]
    public void Reload_CorruptThenFixed_ShowsTheErrorThenRecovers()
    {
        using var repo = AppFixtures.Live();
        var options = AppFixtures.Options();
        using var feed = new BoardFeed(repo.Root, () => ProjectSnapshotReader.Read(repo.Root, options), _watch, _time);
        Assert.NotNull(feed.Start().Snapshot!.Active);
        var spec = repo.PathOf(".kodemancer/specs/012/spec.md");
        var good = File.ReadAllText(spec);

        File.WriteAllText(spec, good[..20]);
        _watch.Raise(spec);
        _time.Advance(BoardFeed.DefaultDebounce);
        var corrupt = feed.Current;
        File.WriteAllText(spec, good);
        _watch.Raise(spec);
        _time.Advance(BoardFeed.DefaultDebounce);

        Assert.Null(corrupt.Snapshot!.Active);
        Assert.Contains(corrupt.Snapshot.Problems, p => p.SpecId == "012" && p.Code == "unterminated_front_matter");
        Assert.Equal("012", feed.Current.Snapshot!.Active!.SpecId);
        Assert.Empty(feed.Current.Snapshot.Problems);
    }

    [Fact]
    public void Reload_ReadFails_KeepsTheLastSnapshotWithTheCodedError()
    {
        var fail = false;
        using var feed = Feed(() => fail ? new PresentationError("not_a_git_repository", "gone") : Empty);
        feed.Start();

        fail = true;
        var state = feed.Reload();

        Assert.Equal((Empty, "not_a_git_repository"), (state.Snapshot, state.Error!.Code));
        fail = false;
        Assert.Null(feed.Reload().Error);
    }

    [Fact]
    public void Reload_LoaderThrows_BecomesReloadFailedNeverACrash()
    {
        using var feed = Feed(() => throw new InvalidOperationException("boom"));

        var state = feed.Start();

        Assert.Equal(PresentationCodes.ReloadFailed, state.Error!.Code);
        Assert.Contains("boom", state.Error.Detail, StringComparison.Ordinal);
        Assert.Null(state.Snapshot);
    }

    [Fact]
    public void Start_WatchFails_BoardReadableButNotLive()
    {
        _watch.Fail = new PresentationError(PresentationCodes.WatchFailed, "no folder");
        using var feed = Feed();

        var state = feed.Start();

        Assert.Equal((PresentationCodes.WatchFailed, "b1"), (state.WatchError!.Code, state.Snapshot!.Branch));
    }

    [Fact]
    public void Dispose_StopsWatchAndTimer()
    {
        var feed = Feed();
        feed.Start();
        _watch.Raise(Under(".kodemancer/state/012.json"));

        feed.Dispose();
        _watch.Raise(Under(".kodemancer/state/012.json"));
        _time.Advance(TimeSpan.FromSeconds(1));

        Assert.True(_watch.Stopped);
        Assert.Equal((1, 0), (_loads, _time.ActiveTimers));
    }

    /// <summary>
    /// CI M3-16: a reload already past its check when the feed is disposed (a timer callback on another thread) still raised
    /// Changed after Dispose returned, and its post hit a disposed dispatcher. Now Dispose waits for a raise in flight and none
    /// starts after it.
    /// </summary>
    [Fact]
    public async Task Dispose_WhileAReloadIsInFlight_NothingIsRaisedAfterItReturns()
    {
        using var loading = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var feed = Feed(() =>
        {
            loading.Set();
            release.Wait(TimeSpan.FromSeconds(30));
            return Empty;
        });
        var disposed = 0;
        var lateRaises = 0;
        feed.Changed += _ =>
        {
            if (Volatile.Read(ref disposed) == 1)
                Interlocked.Increment(ref lateRaises);
        };

        var reload = Task.Run(feed.Reload);
        Assert.True(loading.Wait(TimeSpan.FromSeconds(30)), "the reload never started");
        var dispose = Task.Run(() =>
        {
            feed.Dispose();
            Volatile.Write(ref disposed, 1);
        });
        release.Set();
        await Task.WhenAll(reload, dispose).WaitAsync(TimeSpan.FromSeconds(30));
        feed.Reload();

        Assert.Equal(0, lateRaises);
    }

    [Fact]
    public void FileSystemWatch_MissingFolder_IsWatchFailed() =>
        Assert.Equal(PresentationCodes.WatchFailed, new FileSystemFileWatch().Watch(Under("missing-" + Guid.NewGuid().ToString("N")), _ => { }).Error.Code);

    private sealed class FakeFileWatch : IFileWatch
    {
        private Action<FileChange>? _changed;

        public string? Folder { get; private set; }

        public bool Stopped { get; private set; }

        public PresentationError? Fail { get; set; }

        public Result<IDisposable, PresentationError> Watch(string folder, Action<FileChange> changed)
        {
            if (Fail is not null)
                return Fail;
            (Folder, _changed) = (folder, changed);
            return Result.Ok<IDisposable, PresentationError>(new Stop(this));
        }

        public void Raise(string path) => _changed?.Invoke(new FileChange(path));

        public void RaiseOverflow() => _changed?.Invoke(new FileChange(null, Overflow: true));

        private sealed class Stop(FakeFileWatch owner) : IDisposable
        {
            public void Dispose()
            {
                owner.Stopped = true;
                owner._changed = null;
            }
        }
    }
}
