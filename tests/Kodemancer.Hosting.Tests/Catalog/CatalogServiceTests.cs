using System.Net;
using Kodemancer.Core.Binding;
using Kodemancer.Core.Catalog;
using Kodemancer.Hosting.Catalog;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Hosting.Tests.Catalog;

/// <summary>M3-27: the live catalog: local copy, 24 h refresh, fetch for an unknown model, failures never replace a good copy.</summary>
public sealed class CatalogServiceTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    /// <summary>A live-shaped document: no <c>lab</c> (models.dev has none), one anthropic model the snapshot also lists.</summary>
    internal static string Live(string extraModel = "claude-sonnet-4-5", decimal input = 3m) => $$"""
        {
          "anthropic": {
            "id": "anthropic", "npm": "@ai-sdk/anthropic",
            "models": {
              "{{extraModel}}": { "id": "{{extraModel}}", "tool_call": true, "limit": { "context": 200000, "output": 64000 },
                                  "cost": { "input": {{input}}, "output": 15 } }
            }
          },
          "openrouter": {
            "id": "openrouter",
            "models": {
              "vendor/new-model": { "id": "vendor/new-model", "tool_call": true, "limit": { "context": 100000, "output": 8000 },
                                    "cost": { "input": 1, "output": 2 } }
            }
          }
        }
        """;

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "km-catalog-" + Guid.NewGuid().ToString("N"));
    private readonly ManualTimeProvider _time = new(Start);

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
    }

    private CatalogService Service(FakeCatalogHandler handler, string? folder = "") =>
        new(folder == "" ? _folder : folder, handler.Factory, _time);

    private string CopyPath => Path.Combine(_folder, CatalogStore.FileName);

    private async Task SeedCopy(string json)
    {
        var seeded = await Service(FakeCatalogHandler.Serving(json)).RefreshAsync(CancellationToken.None);
        Assert.Null(seeded.Error);
    }

    [Fact]
    public async Task EnsureFresh_NoCopy_FetchesSavesAndUsesTheLiveDocument()
    {
        var handler = FakeCatalogHandler.Serving(Live());

        var result = await Service(handler).EnsureFreshAsync(CancellationToken.None);

        Assert.Equal((true, (string?)null), (result.Fetched, result.Error));
        Assert.Equal(1, handler.Calls);
        Assert.Equal(CatalogProvenance.LocalCopy, result.Catalog.Provenance.Kind);
        Assert.Equal((CatalogService.DefaultUrl, Start), (result.Catalog.Provenance.SourceUrl, result.Catalog.Provenance.FetchedAt!.Value));
        Assert.True(File.Exists(CopyPath));
        var reloaded = Service(new FakeCatalogHandler()).Current;
        Assert.Equal((CatalogProvenance.LocalCopy, Start), (reloaded.Provenance.Kind, reloaded.Provenance.FetchedAt!.Value));
        Assert.NotNull(reloaded.Find("openrouter", "vendor/new-model"));
        Assert.Null(reloaded.Source); // the live document is not "unverified"
    }

    [Fact]
    public async Task EnsureFresh_CopyYoungerThanADay_NoFetch()
    {
        await SeedCopy(Live());
        _time.Advance(TimeSpan.FromHours(23));
        var handler = new FakeCatalogHandler();

        var result = await Service(handler).EnsureFreshAsync(CancellationToken.None);

        Assert.Equal(0, handler.Calls);
        Assert.False(result.Fetched);
        Assert.Equal(CatalogProvenance.LocalCopy, result.Catalog.Provenance.Kind);
    }

    [Fact]
    public async Task EnsureFresh_StaleCopy_RefreshesIt()
    {
        await SeedCopy(Live(input: 3m));
        _time.Advance(TimeSpan.FromHours(25));
        var handler = FakeCatalogHandler.Serving(Live(input: 4m));

        var result = await Service(handler).EnsureFreshAsync(CancellationToken.None);

        Assert.Equal(1, handler.Calls);
        Assert.Equal(Start.AddHours(25), result.Catalog.Provenance.FetchedAt);
        Assert.Equal(4m, result.Catalog.Find("anthropic", "claude-sonnet-4-5")!.Pricing!.InputPerMTok);
    }

    [Fact]
    public async Task EnsureFresh_StaleCopyAndFetchFails_KeepsTheOldCopyAndReportsTheCode()
    {
        await SeedCopy(Live());
        var before = await File.ReadAllBytesAsync(CopyPath);
        _time.Advance(TimeSpan.FromDays(3));

        var result = await Service(new FakeCatalogHandler()).EnsureFreshAsync(CancellationToken.None);

        Assert.Equal("catalog_fetch_failed", result.Error);
        Assert.Equal((CatalogProvenance.LocalCopy, Start), (result.Catalog.Provenance.Kind, result.Catalog.Provenance.FetchedAt!.Value));
        Assert.Equal(before, await File.ReadAllBytesAsync(CopyPath));
    }

    [Fact]
    public async Task EnsureFresh_NoCopyAndOffline_UsesTheEmbeddedSnapshot()
    {
        var result = await Service(new FakeCatalogHandler()).EnsureFreshAsync(CancellationToken.None);

        Assert.Equal("catalog_fetch_failed", result.Error);
        Assert.Equal(CatalogProvenance.Snapshot, result.Catalog.Provenance.Kind);
        Assert.NotEmpty(result.Catalog.Models);
        Assert.False(File.Exists(CopyPath));
    }

    [Theory]
    [InlineData("{ not json", "catalog_invalid")]
    [InlineData("[1, 2]", "catalog_invalid")]
    [InlineData("""{ "error": "rate limited" }""", "catalog_empty")]
    public async Task Refresh_BadDocument_NeverReplacesAGoodCopy(string body, string code)
    {
        await SeedCopy(Live());
        var before = await File.ReadAllBytesAsync(CopyPath);

        var result = await Service(FakeCatalogHandler.Serving(body)).RefreshAsync(CancellationToken.None);

        Assert.Equal(code, result.Error);
        Assert.Equal(before, await File.ReadAllBytesAsync(CopyPath));
        Assert.NotNull(result.Catalog.Find("openrouter", "vendor/new-model"));
    }

    [Fact]
    public async Task Refresh_ServerError_CodedAndCopyKept()
    {
        await SeedCopy(Live());
        var handler = new FakeCatalogHandler { Respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)) };

        var result = await Service(handler).RefreshAsync(CancellationToken.None);

        Assert.Equal("catalog_fetch_http_503", result.Error);
        Assert.Equal(CatalogProvenance.LocalCopy, result.Catalog.Provenance.Kind);
    }

    [Fact]
    public async Task Refresh_BodyOverTheSizeCap_RefusedWhileStreaming()
    {
        var big = Live().Replace("\"anthropic\"", "\"pad\": \"" + new string('x', 4096) + "\", \"anthropic\"", StringComparison.Ordinal);
        var handler = new FakeCatalogHandler
        {
            // no Content-Length: the cap must hold while the body is read
            Respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new NoLengthStream(big)) }),
        };
        var service = new CatalogService(_folder, handler.Factory, _time) { MaxBytes = 2048 };

        var result = await service.RefreshAsync(CancellationToken.None);

        Assert.Equal("catalog_too_large", result.Error);
        Assert.False(File.Exists(CopyPath));
    }

    [Fact]
    public async Task Refresh_Timeout_CodedAsTimeout()
    {
        var handler = new FakeCatalogHandler
        {
            Respond = async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return new HttpResponseMessage(HttpStatusCode.OK); },
        };
        var service = new CatalogService(_folder, handler.Factory, _time) { Timeout = TimeSpan.FromMilliseconds(50) };

        var result = await service.RefreshAsync(CancellationToken.None);

        Assert.Equal("catalog_fetch_timeout", result.Error);
    }

    [Fact]
    public async Task Refresh_Request_OneGetWithPlainUserAgentAndNoKeys()
    {
        var handler = FakeCatalogHandler.Serving(Live());

        await Service(handler).RefreshAsync(CancellationToken.None);

        var request = Assert.Single(handler.Requests);
        Assert.Equal((HttpMethod.Get, new Uri(CatalogService.DefaultUrl)), (request.Method, request.RequestUri));
        Assert.Equal("Kodemancer", request.Headers.UserAgent.ToString());
        Assert.Null(request.Headers.Authorization);
        Assert.DoesNotContain(request.Headers, h => h.Key is not "User-Agent");
    }

    [Fact]
    public async Task Refresh_NoDataFolder_NothingFetchedSnapshotUsed()
    {
        var handler = FakeCatalogHandler.Serving(Live());

        var result = await Service(handler, folder: null).RefreshAsync(CancellationToken.None);

        Assert.Equal(("catalog_no_data_folder", 0), (result.Error, handler.Calls));
        Assert.Equal(CatalogProvenance.Snapshot, result.Catalog.Provenance.Kind);
    }

    [Fact]
    public async Task Refresh_LiveEntryWithoutLab_TakesTheSnapshotsLabForTheSameModel()
    {
        await SeedCopy(Live());

        var catalog = Service(new FakeCatalogHandler()).Current;

        Assert.Equal("anthropic", catalog.Find("anthropic", "claude-sonnet-4-5")!.Lab);
        Assert.Null(catalog.Find("openrouter", "vendor/new-model")!.Lab); // not in the snapshot: unknown, fails closed
    }

    private static ModelConfig Config(string model) => ModelConfigLoader.Parse($$"""
        {
          "connections": [ { "id": "router", "protocol": "chat", "baseUrl": "https://openrouter.ai/api/v1" },
                           { "id": "local", "protocol": "chat", "baseUrl": "http://my-box:8080/v1" } ],
          "tiers": { "standard": { "connection": "router", "model": "{{model}}" }, "fast": { "connection": "local", "model": "anything" } }
        }
        """).Value;

    [Fact]
    public async Task EnsureConfigured_UnknownModel_FetchesOnceForTheService()
    {
        await SeedCopy(Live());
        _time.Advance(TimeSpan.FromHours(2));
        var handler = FakeCatalogHandler.Serving(Live());
        var service = Service(handler);

        var first = await service.EnsureConfiguredAsync(Config("vendor/brand-new"), CancellationToken.None);
        var second = await service.EnsureConfiguredAsync(Config("vendor/brand-new"), CancellationToken.None);

        Assert.True(first.Fetched);
        Assert.False(second.Fetched);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task EnsureConfigured_UnknownModelAndCopyUnderAnHourOld_NoFetchAgain()
    {
        await SeedCopy(Live());
        _time.Advance(TimeSpan.FromMinutes(59));
        var handler = FakeCatalogHandler.Serving(Live());

        var result = await Service(handler).EnsureConfiguredAsync(Config("vendor/brand-new"), CancellationToken.None);

        Assert.Equal((false, 0), (result.Fetched, handler.Calls));
    }

    [Fact]
    public async Task Current_SnapshotModelRetiredFromTheLiveDocument_KeptAsAFallbackPricedFromTheSnapshot()
    {
        await SeedCopy(Live(extraModel: "claude-sonnet-5-5")); // claude-sonnet-4-5 is no longer listed live
        var catalog = Service(new FakeCatalogHandler()).Current;

        var retired = catalog.Find("anthropic", "claude-sonnet-4-5");
        var live = catalog.Find("anthropic", "claude-sonnet-5-5")!;

        Assert.NotNull(retired);
        Assert.True(catalog.IsFallback(retired));
        Assert.False(catalog.IsFallback(live));
        Assert.Equal("anthropic", retired.Lab);
    }

    [Fact]
    public async Task EnsureConfigured_KnownModelOrUnknownProvider_NoFetch()
    {
        await SeedCopy(Live());
        var handler = FakeCatalogHandler.Serving(Live());

        var result = await Service(handler).EnsureConfiguredAsync(Config("vendor/new-model"), CancellationToken.None);

        Assert.False(result.Fetched); // "local" has no models.dev provider: a fetch cannot help it
        Assert.Equal(0, handler.Calls);
    }

    /// <summary>M3-13 review round 2: one rule for every surface; a model priced later still spent unpriced before.</summary>
    [Fact]
    public void Unpriced_EarlyUnpricedThenPriced_StaysNamedAsPartly_NeverPricedIsNotPartly()
    {
        var records = new[]
        {
            new Kodemancer.Core.Delivery.PriceRecord(Start, "local", "qwen3-coder", false, "no price found", null),
            new Kodemancer.Core.Delivery.PriceRecord(Start.AddHours(1), "local", "qwen3-coder", true, "models.dev", Start),
            new Kodemancer.Core.Delivery.PriceRecord(Start, "proxy", "gpt-5", false, "no price found", null),
            new Kodemancer.Core.Delivery.PriceRecord(Start, "openai", "gpt-5", true, "models.dev", Start),
        };

        var unpriced = PriceNotes.Unpriced(records, [("local", "qwen3-coder"), ("proxy", "gpt-5"), ("openai", "gpt-5")]);

        Assert.Equal([new UnpricedPair("proxy", "gpt-5", false), new UnpricedPair("local", "qwen3-coder", true)], unpriced);
        Assert.Equal("price_unknown: No price was found for qwen3-coder on local for part of its runs; part of its spend may show as $0",
            PriceNotes.Sentence(unpriced[1]));
        Assert.Equal("price_unknown: No price found for gpt-5 on proxy; spend shows as $0", PriceNotes.Sentence(unpriced[0]));
    }

    [Fact]
    public void Describe_NoPriceFound_PlainSentenceWithCode()
    {
        Assert.Equal("price_unknown: No price found for vendor/x on router; spend shows as $0", PriceNotes.NoPriceFound("vendor/x", "router"));
        Assert.Equal("models.dev (https://models.dev/api.json), fetched 2026-12-10 12:00Z (3 h ago)",
            PriceNotes.Describe(new CatalogProvenance(CatalogProvenance.LocalCopy, CatalogService.DefaultUrl, Start), Start.AddHours(3)));
    }

    /// <summary>A readable stream that does not report its length (a chunked response).</summary>
    private sealed class NoLengthStream(string text) : MemoryStream(System.Text.Encoding.UTF8.GetBytes(text))
    {
        public override bool CanSeek => false;
    }
}
