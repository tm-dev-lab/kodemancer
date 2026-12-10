using System.Globalization;
using System.Net;
using System.Text;
using Kodemancer.Core.Binding;
using Kodemancer.Core.Catalog;
using Kodemancer.Hosting.Catalog;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Hosting.Tests.Catalog;

/// <summary>
/// M3-27 review round 1: every fetch failure is coded (F-01), the backoff after a failure (note 1), a far smaller document
/// never replaces a good copy (note 4), trailing commas read and written alike (note 2), the unverified snapshot fallback
/// is told per model (F-03), and a seeded copy (the package smoke test, F-02) fetches nothing.
/// </summary>
public sealed class CatalogServiceFailureTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "km-catalog-" + Guid.NewGuid().ToString("N"));
    private readonly ManualTimeProvider _time = new(Start);

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
    }

    private CatalogService Service(FakeCatalogHandler handler) => new(_folder, handler.Factory, _time);

    private string CopyPath => Path.Combine(_folder, CatalogStore.FileName);

    private async Task SeedCopy(string json)
    {
        var seeded = await Service(FakeCatalogHandler.Serving(json)).RefreshAsync(CancellationToken.None);
        Assert.Null(seeded.Error);
    }

    /// <summary>A live-shaped document with <paramref name="count"/> openrouter models.</summary>
    private static string Many(int count) =>
        "{ \"openrouter\": { \"id\": \"openrouter\", \"models\": {"
        + string.Join(",", Enumerable.Range(1, count).Select(i =>
            $$"""
            "vendor/m{{i}}": { "id": "vendor/m{{i}}", "tool_call": true, "limit": { "context": 1000, "output": 100 }, "cost": { "input": 1, "output": 2 } }
            """))
        + "} } }";

    private static FakeCatalogHandler Body(Stream body) => new()
    {
        Respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) }),
    };

    [Fact]
    public async Task Refresh_CorruptCompressedBody_CodedAsFetchFailedAndCopyKept()
    {
        await SeedCopy(CatalogServiceTests.Live());
        var before = await File.ReadAllBytesAsync(CopyPath);

        // what a corrupt gzip body throws under AutomaticDecompression: neither HttpRequestException nor IOException
        var result = await Service(Body(new ThrowingStream(() => new InvalidDataException("bad gzip")))).RefreshAsync(CancellationToken.None);

        Assert.Equal("catalog_fetch_failed", result.Error);
        Assert.Equal(CatalogProvenance.LocalCopy, result.Catalog.Provenance.Kind);
        Assert.Equal(before, await File.ReadAllBytesAsync(CopyPath));
    }

    [Fact]
    public async Task EnsureFresh_CorruptCompressedBodyAndNoCopy_SnapshotInForceNoException()
    {
        var result = await Service(Body(new ThrowingStream(() => new InvalidDataException("bad gzip")))).EnsureFreshAsync(CancellationToken.None);

        Assert.Equal(("catalog_fetch_failed", CatalogProvenance.Snapshot), (result.Error, result.Catalog.Provenance.Kind));
    }

    [Fact]
    public async Task Refresh_CallerCancelsWhileTheBodyFails_StaysCancellation()
    {
        using var cts = new CancellationTokenSource();
        var handler = Body(new ThrowingStream(() =>
        {
            cts.Cancel(); // the caller cancels; the aborted read surfaces as an IOException
            return new IOException("aborted");
        }));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Service(handler).RefreshAsync(cts.Token));
        Assert.False(File.Exists(Path.Combine(_folder, CatalogStore.AttemptFileName))); // a cancellation is not a failure
    }

    [Fact]
    public async Task EnsureFresh_AfterAFailedFetch_BacksOffForAnHourWithTheSameCode()
    {
        var offline = new FakeCatalogHandler();
        var first = await Service(offline).EnsureFreshAsync(CancellationToken.None);
        _time.Advance(TimeSpan.FromMinutes(59));

        var second = await Service(offline).EnsureFreshAsync(CancellationToken.None);
        var configured = await Service(offline).EnsureConfiguredAsync(Config("vendor/brand-new"), CancellationToken.None);

        Assert.Equal(("catalog_fetch_failed", false), (first.Error, first.BackedOff));
        Assert.Equal(("catalog_fetch_failed", true, false), (second.Error, second.BackedOff, second.Fetched));
        Assert.True(configured.BackedOff);
        Assert.Equal(1, offline.Calls);
    }

    [Fact]
    public async Task EnsureFresh_BackoffOver_TriesAgainAndASuccessClearsIt()
    {
        await Service(new FakeCatalogHandler()).EnsureFreshAsync(CancellationToken.None);
        _time.Advance(TimeSpan.FromMinutes(61));
        var online = FakeCatalogHandler.Serving(CatalogServiceTests.Live());

        var result = await Service(online).EnsureFreshAsync(CancellationToken.None);

        Assert.Equal((true, (string?)null, 1), (result.Fetched, result.Error, online.Calls));
        Assert.False(File.Exists(Path.Combine(_folder, CatalogStore.AttemptFileName)));
    }

    [Fact]
    public async Task Refresh_DuringTheBackoff_AlwaysTries()
    {
        await Service(new FakeCatalogHandler()).EnsureFreshAsync(CancellationToken.None);
        var online = FakeCatalogHandler.Serving(CatalogServiceTests.Live());

        var result = await Service(online).RefreshAsync(CancellationToken.None);

        Assert.Equal((true, (string?)null, 1), (result.Fetched, result.Error, online.Calls));
    }

    [Theory]
    [InlineData(10, 4)] // under half the copy's models
    [InlineData(25, 15)] // under the minimum while the copy was above it
    public async Task Refresh_FarFewerModelsThanTheCopy_SuspiciousAndCopyKept(int before, int after)
    {
        await SeedCopy(Many(before));
        var saved = await File.ReadAllBytesAsync(CopyPath);

        var result = await Service(FakeCatalogHandler.Serving(Many(after))).RefreshAsync(CancellationToken.None);

        Assert.Equal("catalog_suspicious", result.Error);
        Assert.Equal(saved, await File.ReadAllBytesAsync(CopyPath));
        Assert.NotNull(result.Catalog.Find("openrouter", "vendor/m" + before));
    }

    [Theory]
    [InlineData(10, 6)] // a small copy shrinking a little: not suspicious
    [InlineData(25, 30)]
    public async Task Refresh_ModelCountWithinBounds_Replaces(int before, int after)
    {
        await SeedCopy(Many(before));

        var result = await Service(FakeCatalogHandler.Serving(Many(after))).RefreshAsync(CancellationToken.None);

        Assert.Null(result.Error);
        Assert.NotNull(result.Catalog.Find("openrouter", "vendor/m" + after));
    }

    [Fact]
    public async Task Refresh_TrailingCommas_SavedAndReloadedWithItsAge()
    {
        var json = CatalogServiceTests.Live().Replace("\"output\": 15 }", "\"output\": 15, }", StringComparison.Ordinal);
        Assert.Contains(", }", json, StringComparison.Ordinal);

        var result = await Service(FakeCatalogHandler.Serving(json)).RefreshAsync(CancellationToken.None);
        var reloaded = Service(new FakeCatalogHandler());

        Assert.Null(result.Error);
        Assert.Equal(Start, reloaded.Current.Provenance.FetchedAt);
        Assert.Equal(TimeSpan.Zero, reloaded.Age);
    }

    [Fact]
    public async Task Current_RetiredModelFromTheUnverifiedSnapshot_TellsPerModel()
    {
        await SeedCopy(CatalogServiceTests.Live(extraModel: "claude-sonnet-5-5"));
        var catalog = Service(new FakeCatalogHandler()).Current;
        var retired = catalog.Find("anthropic", "claude-sonnet-4-5")!;
        var live = catalog.Find("anthropic", "claude-sonnet-5-5")!;
        var resolved = new ResolvedModel(Tier.Standard, "claude", "claude-sonnet-4-5", null, retired.Family, retired.Lab, new FakeModelBackend((_, _) => ScriptedTurn.FromText("x"))) { Entry = retired };

        Assert.Null(catalog.Source); // the live document: no catalog-wide warning
        Assert.True(catalog.IsUnverified(retired));
        Assert.False(catalog.IsUnverified(live));
        Assert.Equal("price_unverified: claude-sonnet-4-5 on claude is no longer listed by models.dev; its limits and prices come from the "
            + "embedded snapshot, which is unverified, so spend and --max-usd are approximate", PriceNotes.UnverifiedFallback(resolved, catalog));
        Assert.Null(PriceNotes.UnverifiedFallback(resolved, ModelCatalog.LoadSnapshot().Value)); // the snapshot itself: warned as a whole
    }

    [Fact]
    public async Task EnsureFresh_SeededSnapshotCopyMarkedNow_NoFetchForEitherPath()
    {
        // F-02: what the package smoke test seeds: the embedded snapshot with the fetched-at marker inserted after the first brace
        using (var stream = typeof(ModelCatalog).Assembly.GetManifestResourceStream("Kodemancer.Core.Catalog.models-snapshot.json")!)
        using (var reader = new StreamReader(stream))
        {
            var snapshot = (await reader.ReadToEndAsync()).TrimStart();
            var meta = $"{{\"_kodemancer\":{{\"fetchedAt\":\"{Start.ToString("O", CultureInfo.InvariantCulture)}\",\"sourceUrl\":\"{CatalogService.DefaultUrl}\"}},";
            Directory.CreateDirectory(_folder);
            await File.WriteAllTextAsync(CopyPath, meta + snapshot[1..], new UTF8Encoding(false));
        }
        var handler = FakeCatalogHandler.Serving(CatalogServiceTests.Live());
        var service = Service(handler);

        var fresh = await service.EnsureFreshAsync(CancellationToken.None);
        var configured = await service.EnsureConfiguredAsync(Config("vendor/brand-new"), CancellationToken.None);

        Assert.Equal((false, false, 0), (fresh.Fetched, configured.Fetched, handler.Calls));
        Assert.Equal(CatalogProvenance.LocalCopy, service.Current.Provenance.Kind);
        Assert.NotEmpty(service.Current.Models);
    }

    [Fact]
    public async Task Refresh_AcceptSmaller_ReplacesTheCopyAnyway()
    {
        await SeedCopy(Many(10));

        var result = await Service(FakeCatalogHandler.Serving(Many(4))).RefreshAsync(CancellationToken.None, acceptSmaller: true);

        Assert.Null(result.Error);
        Assert.Null(result.Catalog.Find("openrouter", "vendor/m10"));
    }

    [Fact]
    public async Task RecordFailure_SecondFailure_MarkerReplacedWholeAndNoTempLeft()
    {
        var offline = new FakeCatalogHandler();
        await Service(offline).RefreshAsync(CancellationToken.None);
        _time.Advance(TimeSpan.FromMinutes(5));
        var server = new FakeCatalogHandler { Respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)) };

        await Service(server).RefreshAsync(CancellationToken.None);

        Assert.Equal((Start.AddMinutes(5), "catalog_fetch_http_503"), new CatalogStore(_folder).LastFailure());
        Assert.Equal([CatalogStore.AttemptFileName], Directory.GetFiles(_folder).Select(Path.GetFileName));
    }

    [Theory]
    [InlineData(10, "catalog fetched 10 min ago; `kodemancer catalog refresh` to retry")]
    [InlineData(60, null)] // past the floor: an automatic fetch runs instead
    public void RecentFetchHint_CopyAge_HintOnlyUnderTheFloor(int minutes, string? expected)
    {
        var catalog = ModelCatalog.Empty.WithProvenance(new CatalogProvenance(CatalogProvenance.LocalCopy, CatalogService.DefaultUrl, Start));

        Assert.Equal(expected, CatalogService.RecentFetchHint(catalog, Start.AddMinutes(minutes)));
        Assert.Null(CatalogService.RecentFetchHint(ModelCatalog.Empty, Start)); // the snapshot: never fetched
    }

    private static ModelConfig Config(string model) => ModelConfigLoader.Parse($$"""
        {
          "connections": [ { "id": "router", "protocol": "chat", "baseUrl": "https://openrouter.ai/api/v1" } ],
          "tiers": { "standard": { "connection": "router", "model": "{{model}}" } }
        }
        """).Value;

    /// <summary>A response body whose every read throws what <paramref name="error"/> makes.</summary>
    private sealed class ThrowingStream(Func<Exception> error) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw error();
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => throw error();
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => throw error();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
