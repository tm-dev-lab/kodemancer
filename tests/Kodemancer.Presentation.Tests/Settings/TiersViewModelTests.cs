using Kodemancer.Core.Binding;
using Kodemancer.Core.Catalog;
using Kodemancer.Core.Models;
using Kodemancer.Hosting;
using Kodemancer.Hosting.Catalog;
using Kodemancer.Presentation.Settings;
using Kodemancer.Presentation.Shell;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Presentation.Tests.Settings;

/// <summary>M3-15 and M3-27 (Settings part): Which AI does what autosaves; a picked model is looked up in the live catalog at once.</summary>
public sealed class TiersViewModelTests : IDisposable
{
    /// <summary>A live-shaped document with one model the built-in snapshot does not list.</summary>
    private const string Live =
        """
        {
          "anthropic": {
            "id": "anthropic",
            "models": {
              "claude-new-9": { "id": "claude-new-9", "tool_call": true, "limit": { "context": 200000, "output": 64000 },
                                "cost": { "input": 2.5, "output": 12 } }
            }
          }
        }
        """;

    private readonly SettingsHarness _h = new(FakeCatalogHandler.Serving(Live));

    public void Dispose() => _h.Dispose();

    private async Task<TiersViewModel> OpenModels()
    {
        _h.WriteConfig();
        var vm = await _h.OpenAsync();
        vm.OpenModelsCommand.Execute(null);
        Assert.Equal("settings:models", vm.SceneWord);
        return vm.Tiers;
    }

    private ModelConfig Saved() => ConfigFile.Load(_h.Host, _h.ConfigPath, repo: null).Value.Config;

    [Fact]
    public async Task Open_ShowsTheSavedBindings()
    {
        var tiers = await OpenModels();

        var standard = tiers.Rows.Single(r => r.Tier == Tier.Standard);
        Assert.Equal(("claude", "claude-sonnet-4-5"), (standard.Service!.Id, standard.Model));
        Assert.Null(tiers.Rows.Single(r => r.Tier == Tier.Deep).Service);
        Assert.True(tiers.Incomplete);
    }

    [Fact]
    public async Task ModelChange_SavesAtOnceAndTicks()
    {
        var tiers = await OpenModels();
        var standard = tiers.Rows.Single(r => r.Tier == Tier.Standard);

        standard.Model = "claude-opus-4-1";
        await standard.Pending;

        Assert.Equal("claude-opus-4-1", Saved().Tiers[Tier.Standard].Model);
        Assert.Equal((TierField.Model, 1), (standard.SavedField, standard.SaveCount));
        Assert.Null(standard.Error);
    }

    [Fact]
    public async Task EmptyModel_InlineErrorNotSaved()
    {
        var tiers = await OpenModels();
        var standard = tiers.Rows.Single(r => r.Tier == Tier.Standard);

        standard.Model = "  ";

        Assert.NotNull(standard.Error);
        Assert.Equal("claude-sonnet-4-5", Saved().Tiers[Tier.Standard].Model);
        Assert.Equal(0, standard.SaveCount);
    }

    [Fact]
    public async Task UnknownModel_LookedUpLiveAtOnce_OncePerModel_PriceShown()
    {
        _h.Handler.Respond = (_, _) => Task.FromResult(FakeCatalogHandler.Ok("{ \"broken\": "));
        var tiers = await OpenModels(); // the refresh at open failed: the built-in copy is in force
        _h.Handler.Respond = (_, _) => Task.FromResult(FakeCatalogHandler.Ok(Live));
        _h.Time.Advance(CatalogService.FailureBackoff + TimeSpan.FromMinutes(1));
        var calls = _h.Handler.Calls;
        var standard = tiers.Rows.Single(r => r.Tier == Tier.Standard);

        standard.Model = "claude-new-9";
        await standard.Pending;

        Assert.Equal(calls + 1, _h.Handler.Calls);
        Assert.False(standard.PriceMissing);
        Assert.Contains("$2.50 in", standard.PriceLine, StringComparison.Ordinal);
        Assert.Contains("as of 10 Dec 2026", standard.CatalogLine, StringComparison.Ordinal);

        standard.Model = "claude-sonnet-4-5";
        await standard.Pending;
        standard.Model = "claude-new-9";
        await standard.Pending;
        Assert.Equal(calls + 1, _h.Handler.Calls); // now cached
    }

    /// <summary>
    /// Windows CI (M3-15): a picker that clears its selection while it is laid out writes null back through its two-way binding.
    /// That is not a choice: nothing is saved, no error shows and the next real change saves the last chosen service and effort.
    /// </summary>
    [Fact]
    public async Task PickerClearsToNull_NothingSavedAndTheLastChoiceKept_M3_15()
    {
        var tiers = await OpenModels();
        var standard = tiers.Rows.Single(r => r.Tier == Tier.Standard);
        var saves = standard.SaveCount;
        var before = File.ReadAllText(_h.ConfigPath);

        standard.Service = null;
        standard.Effort = null;

        Assert.Equal(saves, standard.SaveCount);
        Assert.Null(standard.Error);
        Assert.Equal(before, File.ReadAllText(_h.ConfigPath));

        standard.Model = "claude-opus-4-1";

        Assert.Equal(new TierBinding("claude", "claude-opus-4-1", null), Saved().Tiers[Tier.Standard]);
    }

    /// <summary>"On this PC" (Ollama's port): the bundled catalog lists its models, so the add form tests with one and asks none.</summary>
    [Fact]
    public void LocalService_BundledCatalogListsOllama_TestModelChosen_M3_15()
    {
        Assert.True(ModelCatalog.LoadSnapshot().TryGetValue(out var snapshot));
        var local = ServicePresets.All.Single(p => p.Key == "local");
        var draft = new ConnectionConfig(local.SuggestedId, local.Protocol, local.Address, null);

        Assert.NotNull(ConnectionsViewModel.TestModel(ConfigSlot.Empty, draft, snapshot));
    }

    /// <summary>
    /// Review F-03: while the catalog fetch is held, the rows show prices and models from the catalog on disk (here the bundled
    /// snapshot), never "No price found"; when the fetch lands, the rows follow it without a save.
    /// </summary>
    [Fact]
    public async Task SlowCatalog_PricesFromDiskWhileItLoads_RowsFollowWhenItLands_M3_15()
    {
        var held = new TaskCompletionSource();
        var handler = new FakeCatalogHandler
        {
            Respond = async (_, _) =>
            {
                await held.Task;
                return FakeCatalogHandler.Ok(Live);
            },
        };
        using var h = new SettingsHarness(handler);
        h.WriteConfig();
        var vm = h.Create();

        await vm.OpenAsync(new ProjectView("invoicer", h.Repo, ProjectPhase.Ready, null, null));
        vm.OpenModelsCommand.Execute(null);
        var standard = vm.Tiers.Rows.Single(r => r.Tier == Tier.Standard);

        Assert.False(vm.CatalogRefresh.IsCompleted);
        Assert.False(standard.PriceMissing);
        Assert.Contains("claude-sonnet-4-5", standard.ModelOptions);
        Assert.DoesNotContain("claude-new-9", standard.ModelOptions);

        held.SetResult();
        await vm.CatalogRefresh;

        Assert.Contains("claude-new-9", standard.ModelOptions);
    }

    [Fact]
    public async Task ModelNowhere_NoPriceFoundLine_AskedOnce()
    {
        var tiers = await OpenModels();
        _h.Time.Advance(CatalogService.UnknownModelFloor + TimeSpan.FromMinutes(1));
        var calls = _h.Handler.Calls;
        var standard = tiers.Rows.Single(r => r.Tier == Tier.Standard);

        standard.Model = "claude-imaginary";
        await standard.Pending;
        standard.Effort = EffortOption.All[2];
        standard.Model = "claude-sonnet-4-5";
        await standard.Pending;
        standard.Model = "claude-imaginary";
        await standard.Pending;

        Assert.True(standard.PriceMissing);
        Assert.Equal("No price found for claude-imaginary on Anthropic; spend shows as $0", standard.PriceLine);
        Assert.Equal(calls + 1, _h.Handler.Calls);
    }

    [Fact]
    public async Task Reviewer_DifferentLabOff_SavedAndExplained()
    {
        var tiers = await OpenModels();
        var before = tiers.Explanation;

        tiers.DifferentLab = false;

        Assert.False(Saved().Review.RequireDifferentLab);
        Assert.Equal(1, tiers.ReviewSaveCount);
        Assert.NotEqual(before, tiers.Explanation);
        Assert.False(string.IsNullOrWhiteSpace(tiers.Explanation));
    }

    [Fact]
    public async Task Reviewer_Fallback_Saved()
    {
        var tiers = await OpenModels();

        tiers.FallbackIndex = 1 + (int)Tier.Standard;

        Assert.Equal([Tier.Standard], Saved().Review.Fallbacks);
    }

    [Fact]
    public async Task UnknownModel_RightAfterARefresh_NotFetchedAgain()
    {
        var tiers = await OpenModels();
        var calls = _h.Handler.Calls;
        var standard = tiers.Rows.Single(r => r.Tier == Tier.Standard);

        standard.Model = "claude-imaginary";
        await standard.Pending;

        Assert.Equal(calls, _h.Handler.Calls);
        Assert.True(standard.PriceMissing);
    }

    [Fact]
    public async Task AppCatalog_ParallelLookups_FetchOnce()
    {
        var connection = new ConnectionConfig("claude", ProtocolFamily.AnthropicMessages, null, null);

        var all = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => _h.Catalog.LookUpAsync(connection, "claude-new-9", CancellationToken.None)));

        Assert.Equal(1, _h.Handler.Calls);
        Assert.All(all, l => Assert.NotNull(l.Catalog.Find("anthropic", "claude-new-9")));
        Assert.NotNull(_h.Catalog.Last.Find("anthropic", "claude-new-9"));
    }

    [Fact]
    public async Task Inert_CatalogNeverReachesTheNetwork()
    {
        var catalog = SettingsServices.Inert.Catalog;

        var lookup = await catalog.LookUpAsync(new ConnectionConfig("x", ProtocolFamily.AnthropicMessages, null, null), "nowhere-model", CancellationToken.None);

        Assert.Null(lookup.Entry);
        Assert.Equal(CatalogProvenance.Snapshot, lookup.Catalog.Provenance.Kind);
    }
}
