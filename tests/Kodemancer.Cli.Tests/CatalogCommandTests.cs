using Kodemancer.Core.Models;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Cli.Tests;

/// <summary>M3-27: `catalog refresh`, the catalog line of `config check`, and "No price found" wherever spend shows.</summary>
public sealed class CatalogCommandTests : IDisposable
{
    private const string Live = """
        {
          "openrouter": { "id": "openrouter", "models": {
            "vendor/priced": { "id": "vendor/priced", "tool_call": true, "limit": { "context": 100000, "output": 8000 }, "cost": { "input": 1, "output": 2 } },
            "vendor/free-text": { "id": "vendor/free-text", "tool_call": true, "limit": { "context": 100000, "output": 8000 } } } },
          "anthropic": { "id": "anthropic", "models": {
            "claude-sonnet-4-5": { "id": "claude-sonnet-4-5", "tool_call": true, "limit": { "context": 200000, "output": 64000 }, "cost": { "input": 3, "output": 15 } } } }
        }
        """;

    private const string RouterConfig = """
        {
          "connections": [ { "id": "router", "protocol": "chat", "baseUrl": "https://openrouter.ai/api/v1", "lab": "openai" },
                           { "id": "claude", "protocol": "anthropic" } ],
          "tiers": { "standard": { "connection": "router", "model": "MODEL" }, "fast": { "connection": "claude", "model": "claude-sonnet-4-5" } },
          "review": { "tier": "fast", "requireDifferentLab": true }
        }
        """;

    private readonly CliSandbox _box = new();

    public void Dispose() => _box.Dispose();

    private void Serve(string json) => _box.Catalog.Respond = (_, _) => Task.FromResult(FakeCatalogHandler.Ok(json));

    [Fact]
    public async Task CatalogRefresh_Served_PrintsSourceDateAndCountAndSavesTheCopy()
    {
        Serve(Live);

        var code = await CliApp.RunAsync(["catalog", "refresh"], _box.Host(), CancellationToken.None);

        Assert.Equal(ExitCodes.Done, code);
        var output = _box.Out.ToString();
        Assert.Contains("catalog: models.dev (https://models.dev/api.json), fetched ", output, StringComparison.Ordinal);
        Assert.Matches(@", \d+ models", output); // the 3 live models plus the snapshot entries models.dev no longer lists
        Assert.True(File.Exists(Path.Combine(_box.Home, ".local", "share", "kodemancer", "catalog.json")));
    }

    [Fact]
    public async Task CatalogRefresh_Offline_ExitsFiveNamingTheCodeAndTheCatalogKept()
    {
        var code = await CliApp.RunAsync(["catalog", "refresh"], _box.Host(), CancellationToken.None);

        Assert.Equal(ExitCodes.ProviderFailed, code);
        Assert.Contains("catalog_fetch_failed", _box.Err.ToString(), StringComparison.Ordinal);
        Assert.Contains("embedded snapshot", _box.Out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConfigCheck_UnpricedModel_ShowsCatalogSourceAndNoPriceFound()
    {
        Serve(Live);
        _box.WriteConfig(RouterConfig.Replace("MODEL", "vendor/free-text", StringComparison.Ordinal));
        _box.SetKey("router", CliSandbox.FakeKey);
        _box.SetKey("claude", CliSandbox.FakeKey + "c");

        await CliApp.RunAsync(["config", "check"], _box.Host(), CancellationToken.None);

        var output = _box.Out.ToString();
        Assert.Contains("catalog: models.dev (https://models.dev/api.json), fetched", output, StringComparison.Ordinal);
        Assert.Contains("price_unknown: No price found for vendor/free-text on router; spend shows as $0", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConfigCheck_ModelMissingFromAFreshCopy_FetchedOnceAndFound()
    {
        SeedCopy(Live.Replace("vendor/priced", "vendor/old", StringComparison.Ordinal), DateTimeOffset.UtcNow.AddHours(-2));
        Serve(Live);
        _box.WriteConfig(RouterConfig.Replace("MODEL", "vendor/priced", StringComparison.Ordinal));
        _box.SetKey("router", CliSandbox.FakeKey);
        _box.SetKey("claude", CliSandbox.FakeKey + "c");

        await CliApp.RunAsync(["config", "check"], _box.Host(), CancellationToken.None);

        Assert.Equal(1, _box.Catalog.Calls);
        Assert.Contains("standard: router/vendor/priced, lab openai, effort default, in catalog with prices", _box.Out.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("price_unknown", _box.Out.ToString(), StringComparison.Ordinal);
    }

    /// <summary>A local copy fetched at <paramref name="at"/>, written as the service writes it.</summary>
    private void SeedCopy(string json, DateTimeOffset at)
    {
        var folder = Path.Combine(_box.Home, ".local", "share", "kodemancer");
        Directory.CreateDirectory(folder);
        var meta = $"{{ \"_kodemancer\": {{ \"fetchedAt\": \"{at:O}\", \"sourceUrl\": \"https://models.dev/api.json\" }},";
        File.WriteAllText(Path.Combine(folder, "catalog.json"), meta + json.TrimStart()[1..]);
    }

    [Fact]
    public async Task ConfigCheck_TwiceWithAModelModelsDevDoesNotList_FetchesOnlyOnce()
    {
        SeedCopy(Live, DateTimeOffset.UtcNow.AddHours(-2));
        Serve(Live);
        _box.WriteConfig(RouterConfig.Replace("MODEL", "vendor/my-fine-tune", StringComparison.Ordinal));
        _box.SetKey("router", CliSandbox.FakeKey);
        _box.SetKey("claude", CliSandbox.FakeKey + "c");

        await CliApp.RunAsync(["config", "check"], _box.Host(), CancellationToken.None);
        await CliApp.RunAsync(["config", "check"], _box.Host(), CancellationToken.None);

        Assert.Equal(1, _box.Catalog.Calls);
        Assert.Contains("No price found for vendor/my-fine-tune on router", _box.Out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_CatalogOfflineAndModelUnpriced_RunProceedsAndSaysNoPriceFound()
    {
        _box.WriteConfig(RouterConfig.Replace("MODEL", "vendor/not-anywhere", StringComparison.Ordinal));
        _box.SetKey("router", CliSandbox.FakeKey);
        var fake = new FakeModelBackend([ScriptedTurn.FromText("Done.", new Usage(10, 5, 0, 0, null))]);

        var code = await CliApp.RunAsync(["run", "say done", "--repo", _box.Repo], _box.Host(backend: () => fake), CancellationToken.None);

        Assert.Equal(ExitCodes.Done, code);
        var err = _box.Err.ToString();
        Assert.Contains("could not be refreshed (catalog_fetch_failed); using embedded snapshot", err, StringComparison.Ordinal);
        Assert.Contains("price_unknown: No price found for vendor/not-anywhere on router; spend shows as $0", err, StringComparison.Ordinal);
    }

    /// <summary>M3-27 review F-03: the live document no longer lists claude-sonnet-4-5; it is kept from the unverified snapshot.</summary>
    private const string ClaudeConfig = """
        {
          "connections": [ { "id": "claude", "protocol": "anthropic" } ],
          "tiers": { "standard": { "connection": "claude", "model": "claude-sonnet-4-5" } }
        }
        """;

    private void SeedWithoutSonnet45() =>
        SeedCopy(Live.Replace("claude-sonnet-4-5", "claude-sonnet-5-5", StringComparison.Ordinal), DateTimeOffset.UtcNow.AddHours(-2));

    [Fact]
    public async Task ConfigCheck_ModelKeptFromTheUnverifiedSnapshot_WarnsPerModel()
    {
        SeedWithoutSonnet45();
        _box.WriteConfig(RouterConfig.Replace("MODEL", "vendor/priced", StringComparison.Ordinal));
        _box.SetKey("router", CliSandbox.FakeKey);
        _box.SetKey("claude", CliSandbox.FakeKey + "c");

        await CliApp.RunAsync(["config", "check"], _box.Host(), CancellationToken.None);

        Assert.Equal(0, _box.Catalog.Calls);
        var output = _box.Out.ToString();
        Assert.Contains("price_unverified: claude-sonnet-4-5 on claude is no longer listed by models.dev", output, StringComparison.Ordinal);
        Assert.DoesNotContain("price_unverified: vendor/priced", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_MaxUsdWithAModelKeptFromTheUnverifiedSnapshot_WarnsBeforeAndAfter()
    {
        SeedWithoutSonnet45();
        _box.WriteConfig(ClaudeConfig);
        _box.SetKey("claude", CliSandbox.FakeKey + "c");
        var fake = new FakeModelBackend([ScriptedTurn.FromText("Done.", new Usage(10, 5, 0, 0, null))]);

        var code = await CliApp.RunAsync(["run", "say done", "--repo", _box.Repo, "--max-usd", "5"], _box.Host(backend: () => fake), CancellationToken.None);

        Assert.Equal(ExitCodes.Done, code);
        var err = _box.Err.ToString();
        Assert.Contains("--max-usd uses catalog prices that are unverified", err, StringComparison.Ordinal);
        Assert.Equal(2, err.Split("price_unverified: claude-sonnet-4-5 on claude").Length - 1); // with --max-usd, and after the run
    }

    [Fact]
    public async Task Models_OfflineTwice_SecondCommandBacksOffWithoutFetching()
    {
        _box.WriteConfig(ClaudeConfig);
        _box.SetKey("claude", CliSandbox.FakeKey + "c");

        await CliApp.RunAsync(["models"], _box.Host(), CancellationToken.None);
        await CliApp.RunAsync(["models"], _box.Host(), CancellationToken.None);

        Assert.Equal(1, _box.Catalog.Calls); // M3-27 review note 1
        Assert.Contains("`kodemancer catalog refresh` tries now", _box.Err.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void WarnUnverifiedFallbacks_DeliverOrPlanWithMaxUsd_NamesOnlyTheSnapshotFallbackModel()
    {
        SeedWithoutSonnet45();
        var config = Kodemancer.Core.Binding.ModelConfigLoader.Parse(RouterConfig.Replace("MODEL", "vendor/priced", StringComparison.Ordinal)).Value;
        var host = _box.Host();
        var catalog = Kodemancer.Hosting.Catalog.CatalogService.For(host.Context).Current;

        CliApp.WarnUnverifiedFallbacks(host, config, catalog);

        var err = _box.Err.ToString();
        Assert.Contains("warning: price_unverified: claude-sonnet-4-5 on claude is no longer listed by models.dev", err, StringComparison.Ordinal);
        Assert.DoesNotContain("vendor/priced", err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Deliver_AutonomousConsentLimitWithoutMaxUsd_SaysPriceUnverifiedForTheFallbackModel()
    {
        // M3-27 review F-04: Autonomous caps spend at the consent's limit even without --max-usd
        SeedWithoutSonnet45();
        _box.WriteConfig(ClaudeConfig);
        _box.SetKey("claude", CliSandbox.FakeKey + "c");
        var consent = new Kodemancer.Hosting.Delivery.AutonomyConsent(Kodemancer.Hosting.Delivery.ConsentScope.Project, null, "Ana", DateTimeOffset.UtcNow, 5m);
        Assert.True(Kodemancer.Hosting.Delivery.AutonomyConsents.Record(new Kodemancer.Core.Delivery.DeliveryPaths(_box.Repo), consent).IsSuccess);

        await CliApp.RunAsync(["deliver", "S1", "--repo", _box.Repo, "--autonomy", "autonomous"], _box.Host(), CancellationToken.None);

        Assert.Contains("warning: price_unverified: claude-sonnet-4-5 on claude", _box.Err.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConfigCheck_MissingModelHeldByTheFloor_HintsHowToRetry()
    {
        SeedCopy(Live, DateTimeOffset.UtcNow.AddMinutes(-10));
        _box.WriteConfig(RouterConfig.Replace("MODEL", "vendor/my-fine-tune", StringComparison.Ordinal));
        _box.SetKey("router", CliSandbox.FakeKey);
        _box.SetKey("claude", CliSandbox.FakeKey + "c");

        await CliApp.RunAsync(["config", "check"], _box.Host(), CancellationToken.None);

        Assert.Equal(0, _box.Catalog.Calls);
        Assert.Matches(@"catalog fetched (9|10) min ago; `kodemancer catalog refresh` to retry", _box.Out.ToString());
    }

    [Fact]
    public async Task CatalogRefresh_FarSmallerDocument_RefusedNamingTheFlagWhichAcceptsIt()
    {
        var many = "{ \"openrouter\": { \"id\": \"openrouter\", \"models\": {" + string.Join(",", Enumerable.Range(1, 30).Select(i =>
            $"\"vendor/m{i}\": {{ \"id\": \"vendor/m{i}\", \"tool_call\": true, \"limit\": {{ \"context\": 1000, \"output\": 100 }} }}")) + "} } }";
        SeedCopy(many, DateTimeOffset.UtcNow.AddDays(-2));
        Serve(Live);

        var refused = await CliApp.RunAsync(["catalog", "refresh"], _box.Host(), CancellationToken.None);
        var accepted = await CliApp.RunAsync(["catalog", "refresh", "--accept-smaller"], _box.Host(), CancellationToken.None);

        Assert.Equal((ExitCodes.ProviderFailed, ExitCodes.Done), (refused, accepted));
        Assert.Contains("catalog_suspicious", _box.Err.ToString(), StringComparison.Ordinal);
        Assert.Contains("kodemancer catalog refresh --accept-smaller", _box.Err.ToString(), StringComparison.Ordinal);
        Assert.Contains("vendor/priced", File.ReadAllText(Path.Combine(_box.Home, ".local", "share", "kodemancer", "catalog.json")), StringComparison.Ordinal);
    }
}
