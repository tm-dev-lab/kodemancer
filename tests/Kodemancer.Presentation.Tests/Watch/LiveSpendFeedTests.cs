using Kodemancer.Core.Delivery;
using Kodemancer.Core.Models;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Watch;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Presentation.Tests.Watch;

/// <summary>M3-09: the live spend feed's two triggers (a file change with a capped wait, a hosted run's event) over one tail.</summary>
public sealed class LiveSpendFeedTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 10, 0, 0, TimeSpan.Zero);

    private readonly string _root = Directory.CreateTempSubdirectory("km-live-spend-").FullName;
    private readonly ManualTimeProvider _time = new(Now);
    private readonly SpendWatch _watch = new();

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private DeliveryPaths Paths => new(_root);

    private string SpendFile => Paths.SpendFile("012");

    private void Append(string? task, decimal usd, string model = "gpt-5", string connection = "openai") =>
        Assert.True(SpendLog.Append(SpendFile, new SpendEntry(Now, "012", task, "executor", connection, model, 1000, 100, usd)).IsSuccess);

    /// <summary>Reads run inline here (deterministic); the threading tests below use the thread pool or a queue.</summary>
    private LiveSpendFeed Feed(List<LiveSpend> seen, Func<string, SpendTail>? tails = null, Action<Action>? background = null)
    {
        var feed = new LiveSpendFeed(_root, _watch, _time)
        {
            Background = background ?? (work => work()),
            Tails = tails ?? (path => new SpendTail(path)),
        };
        feed.Changed += s =>
        {
            lock (seen)
                seen.Add(s);
        };
        Assert.True(feed.Start().IsSuccess);
        feed.Follow("012");
        return feed;
    }

    [Fact]
    public void Follow_ReadsAtOnce()
    {
        Append("T01", 0.70m);
        var seen = new List<LiveSpend>();
        using var feed = Feed(seen);

        Assert.Equal(0.70m, Assert.Single(seen).Summary!.Spec.Usd);
    }

    [Fact]
    public void Change_SpendFile_ReadsAfterTheQuietPeriod()
    {
        var seen = new List<LiveSpend>();
        using var feed = Feed(seen);
        Append("T01", 0.70m);

        _watch.Raise(SpendFile);
        _time.Advance(LiveSpendFeed.Quiet - TimeSpan.FromMilliseconds(1));
        Assert.Single(seen); // only Follow's read
        _time.Advance(TimeSpan.FromMilliseconds(1));

        Assert.Equal(0.70m, seen[^1].Summary!.Spec.Usd);
    }

    [Fact]
    public void Change_WritesEvery50Ms_StillReadsWithinOneSecond()
    {
        var seen = new List<LiveSpend>();
        using var feed = Feed(seen);
        Append("T01", 0.70m);

        for (var i = 0; i < 20; i++) // a steady stream: the quiet period alone would never end
        {
            _watch.Raise(SpendFile);
            _time.Advance(TimeSpan.FromMilliseconds(50));
            if (seen.Count > 1)
                break;
        }

        Assert.True(seen.Count > 1, "the read waited past the cap");
        Assert.True(_time.GetUtcNow() - Now <= LiveSpendFeed.MaxWait + TimeSpan.FromMilliseconds(50));
        Assert.True(LiveSpendFeed.MaxWait < TimeSpan.FromSeconds(1));
    }

    [Fact]
    public void Change_OtherFile_ReadsNothing()
    {
        var seen = new List<LiveSpend>();
        using var feed = Feed(seen);

        _watch.Raise(Path.Combine(_root, ".kodemancer", "state", "012.json"));
        _watch.Raise(Paths.SpendFile("011"));
        _time.Advance(TimeSpan.FromSeconds(2));

        Assert.Single(seen);
    }

    [Fact]
    public void Poke_NothingNew_RaisesNothing()
    {
        var seen = new List<LiveSpend>();
        using var feed = Feed(seen);

        feed.Poke();

        Assert.Single(seen);
    }

    [Fact]
    public async Task PokeAndTimer_Racing_CountTheLineOnce()
    {
        var seen = new List<LiveSpend>();
        using var feed = Feed(seen);
        Append("T03", 1.52m);
        _watch.Raise(SpendFile);

        var pokes = Enumerable.Range(0, 8).Select(_ => Task.Run(feed.Poke)).ToList();
        _time.Advance(LiveSpendFeed.MaxWait);
        await Task.WhenAll(pokes);

        Assert.Equal(1.52m, feed.Current!.Summary!.Spec.Usd);
        Assert.Equal(1, feed.Current.Summary!.Spec.Calls);
        Assert.Equal(2, seen.Count); // Follow's read and one read of the new line
    }

    [Fact]
    public void Read_ModelWithNoPrice_IsNamed()
    {
        Append("T03", 1.52m);
        Append("T03", 0m, "qwen3-coder", "local");
        PriceLog.Append(Paths.PriceFile("012"), new PriceRecord(Now, "local", "qwen3-coder", false, "none", null));
        PriceLog.Append(Paths.PriceFile("012"), new PriceRecord(Now, "openai", "gpt-5", true, "catalog", Now));
        var seen = new List<LiveSpend>();
        using var feed = Feed(seen);

        Assert.Equal([new UnpricedModel("local", "qwen3-coder")], seen[^1].Unpriced);
    }

    [Fact]
    public void Change_PriceFileOnly_PricedLater_StaysNamedAsPartly()
    {
        Append("T03", 0m, "qwen3-coder", "local");
        PriceLog.Append(Paths.PriceFile("012"), new PriceRecord(Now, "local", "qwen3-coder", false, "none", null));
        var seen = new List<LiveSpend>();
        using var feed = Feed(seen);
        Assert.Single(seen[^1].Unpriced);

        PriceLog.Append(Paths.PriceFile("012"), new PriceRecord(Now.AddMinutes(1), "local", "qwen3-coder", true, "catalog", Now));
        _watch.Raise(Paths.PriceFile("012"));
        _time.Advance(LiveSpendFeed.Quiet);

        Assert.Equal(2, seen.Count);
        // Review round 2: the spend before the price was found may still be $0, so the model stays named, as partly priced.
        Assert.Equal([new UnpricedModel("local", "qwen3-coder") { Partly = true }], seen[^1].Unpriced);
        Assert.Equal("No price was found for qwen3-coder on local for part of its runs; part of its spend may show as $0",
            Presentation.Shell.SpendText.NoPrice(seen[^1].Unpriced[0]));
    }

    [Fact]
    public void Unpriced_SameModelOnTwoConnections_NamesTheOneWithNoPrice()
    {
        var records = new[]
        {
            new PriceRecord(Now, "openai", "gpt-5", true, "catalog", Now),
            new PriceRecord(Now.AddMinutes(1), "proxy", "gpt-5", false, "none", null),
        };

        Assert.Equal([new UnpricedModel("proxy", "gpt-5")], SpendOverlay.Unpriced(records, [("openai", "gpt-5"), ("proxy", "gpt-5")]));
        Assert.Empty(SpendOverlay.Unpriced(records, [("openai", "claude-opus-4-5")]));
    }

    /// <summary>Review round 1: a connection bound without a price but never spent on is not named.</summary>
    [Fact]
    public void Unpriced_ConnectionThatNeverSpent_IsNotNamed()
    {
        var records = new[] { new PriceRecord(Now, "proxy", "gpt-5", false, "none", null) };

        Assert.Empty(SpendOverlay.Unpriced(records, [("openai", "gpt-5")]));
    }

    [Fact]
    public void Follow_AnotherFeature_StartsAFreshTail()
    {
        Append("T01", 0.70m);
        var seen = new List<LiveSpend>();
        using var feed = Feed(seen);

        feed.Follow("011");

        Assert.Equal(("011", 0m), (seen[^1].SpecId, seen[^1].Summary!.Spec.Usd));
    }

    [Fact]
    public void Dispose_StopsTheWatchAndTheTimer()
    {
        var seen = new List<LiveSpend>();
        var feed = Feed(seen);
        _watch.Raise(SpendFile);

        feed.Dispose();
        _time.Advance(TimeSpan.FromSeconds(2));

        Assert.True(_watch.Stopped);
        Assert.Single(seen);
    }

    /// <summary>A tail whose reads fail while <see cref="Failing"/> holds (a held or vanished share), else read the file.</summary>
    private sealed class FlakyRead
    {
        public bool Failing { get; set; }

        public int Calls { get; private set; }

        public Result<SpendLogBytes, DeliveryError> Read(string path, long offset, int head)
        {
            Calls++;
            return Failing ? new DeliveryError(DeliveryCodes.FileBusy, "held by another process") : SpendLog.ReadTail(path, offset, head);
        }
    }

    [Fact]
    public void FirstReadFails_NoFiguresButTheError_AndARetryRecovers()
    {
        Append("T01", 0.70m);
        var flaky = new FlakyRead { Failing = true };
        var seen = new List<LiveSpend>();
        using var feed = Feed(seen, path => new SpendTail(path, flaky.Read));

        var failed = Assert.Single(seen);
        Assert.Null(failed.Summary); // never a $0 drawn for a read that failed
        Assert.Equal(PresentationCodes.SpendUnreadable, failed.Error!.Code);

        _time.Advance(LiveSpendFeed.RetryAfter); // the same failure again: retried, nothing new to draw
        Assert.Single(seen);
        Assert.Equal(2, flaky.Calls); // Follow's read and one retry, which re-arms the next

        flaky.Failing = false;
        _time.Advance(LiveSpendFeed.RetryAfter);

        Assert.Equal((0.70m, (PresentationError?)null), (seen[^1].Summary!.Spec.Usd, seen[^1].Error));
    }

    [Fact]
    public void LaterReadFails_KeepsTheLastGoodTotalsWithTheError_ThenRecovers()
    {
        Append("T01", 0.70m);
        var flaky = new FlakyRead();
        var seen = new List<LiveSpend>();
        using var feed = Feed(seen, path => new SpendTail(path, flaky.Read));

        flaky.Failing = true;
        Append("T02", 0.30m);
        feed.Poke();
        Assert.Equal((0.70m, PresentationCodes.SpendUnreadable), (seen[^1].Summary!.Spec.Usd, seen[^1].Error!.Code));

        flaky.Failing = false;
        _time.Advance(LiveSpendFeed.RetryAfter);

        Assert.Equal((1.00m, 2, (PresentationError?)null), (seen[^1].Summary!.Spec.Usd, seen[^1].Summary!.Spec.Calls, seen[^1].Error));
    }

    [Fact]
    public void Dispose_StopsTheRetry()
    {
        var flaky = new FlakyRead { Failing = true };
        var seen = new List<LiveSpend>();
        var feed = Feed(seen, path => new SpendTail(path, flaky.Read));
        var calls = flaky.Calls;

        feed.Dispose();
        _time.Advance(LiveSpendFeed.RetryAfter * 3);

        Assert.Equal(calls, flaky.Calls);
    }

    /// <summary>Review round 1: a poke never reads on the caller's (UI) thread; the read runs on the thread pool.</summary>
    [Fact]
    public void Poke_ReadsOnTheThreadPool_NotTheCallersThread()
    {
        Append("T01", 0.70m);
        using var done = new ManualResetEventSlim();
        var reader = -1;
        LiveSpend? spend = null;
        using var feed = new LiveSpendFeed(_root, _watch, _time);
        feed.Changed += s =>
        {
            (reader, spend) = (Environment.CurrentManagedThreadId, s);
            done.Set();
        };

        feed.Follow("012"); // returns at once; the caller stays blocked below, so the read cannot run on its thread
        Assert.True(done.Wait(TimeSpan.FromSeconds(60)));

        Assert.NotEqual(Environment.CurrentManagedThreadId, reader);
        Assert.Equal(0.70m, spend!.Summary!.Spec.Usd);
    }

    /// <summary>Pokes while a read is queued or running fold into one more read, never one each, and never two at once.</summary>
    [Fact]
    public void Pokes_DuringARead_FoldIntoOne()
    {
        var queue = new Queue<Action>();
        var seen = new List<LiveSpend>();
        using var feed = Feed(seen, background: queue.Enqueue);
        Assert.Single(queue); // Follow's read, queued

        Append("T01", 0.70m);
        feed.Poke();
        feed.Poke();
        Assert.Single(queue);
        queue.Dequeue()();

        Assert.Empty(queue);
        Assert.Equal(0.70m, Assert.Single(seen).Summary!.Spec.Usd);
    }

    private sealed class SpendWatch : IFileWatch
    {
        private Action<FileChange>? _changed;

        public bool Stopped { get; private set; }

        public Result<IDisposable, PresentationError> Watch(string folder, Action<FileChange> changed)
        {
            _changed = changed;
            return Result.Ok<IDisposable, PresentationError>(new Stop(this));
        }

        public void Raise(string path) => _changed?.Invoke(new FileChange(path));

        private sealed class Stop(SpendWatch owner) : IDisposable
        {
            public void Dispose() => owner.Stopped = true;
        }
    }
}
