using CommunityToolkit.Mvvm.ComponentModel;
using Kodemancer.Core.Binding;
using Kodemancer.Core.Catalog;
using Kodemancer.Core.Models;
using Kodemancer.Presentation.Session;

namespace Kodemancer.Presentation.Settings;

/// <summary>
/// M3-15: Settings › Advanced › Which AI does what: the tiers table (frame 4: service, model from the catalog, effort, used for)
/// and the reviewer rule (uses, falls back to, a different lab, and the drawn explanation computed from them). Every change saves
/// the config at once through <see cref="ConfigSlot"/>. A picked model the catalog lacks is looked up in the live catalog at once
/// (<see cref="AppCatalog.LookUpAsync"/>, off the UI thread); its price, or "No price found … spend shows as $0", and the
/// catalog's age follow.
/// </summary>
public sealed partial class TiersViewModel : ObservableObject
{
    private readonly ConfigSlot _config;
    private readonly AppCatalog _catalog;
    private readonly IUiDispatcher _dispatcher;
    private bool _loading;

    internal TiersViewModel(ConfigSlot config, AppCatalog catalog, IUiDispatcher dispatcher)
    {
        _config = config;
        _catalog = catalog;
        _dispatcher = dispatcher;
        Rows = Enum.GetValues<Tier>().Select(t => new TierRowViewModel(this, t)).ToList();
    }

    public IReadOnlyList<TierRowViewModel> Rows { get; }

    [ObservableProperty]
    public partial IReadOnlyList<ServiceOption> Services { get; private set; } = [];

    public bool HasServices => Services.Count > 0;

    public static IReadOnlyList<Tier> TierOptions { get; } = Enum.GetValues<Tier>();

    /// <summary>The reviewer's picker, as people read it ("Deep", "Standard", "Fast").</summary>
    public static IReadOnlyList<string> TierNames { get; } = [.. Enum.GetValues<Tier>().Select(ModelsText.TierName)];

    /// <summary><see cref="ReviewTier"/> as the picker's index.</summary>
    public int ReviewTierIndex
    {
        get => (int)ReviewTier;
        set
        {
            if (value >= 0 && value < TierOptions.Count)
                ReviewTier = (Tier)value;
        }
    }

    /// <summary>The reviewer's fallback choices: nothing, then each tier.</summary>
    public static IReadOnlyList<string> FallbackOptions { get; } = [ModelsText.NoFallback, .. Enum.GetValues<Tier>().Select(ModelsText.TierName)];

    [ObservableProperty]
    public partial Tier ReviewTier { get; set; }

    /// <summary>Index into <see cref="FallbackOptions"/> (0: nothing).</summary>
    [ObservableProperty]
    public partial int FallbackIndex { get; set; }

    [ObservableProperty]
    public partial bool DifferentLab { get; set; }

    [ObservableProperty]
    public partial string Explanation { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string? ReviewError { get; private set; }

    /// <summary>The code of a failed save of the reviewer rule, behind its "Show details" (review note 7).</summary>
    [ObservableProperty]
    public partial string? ReviewErrorCode { get; private set; }

    [ObservableProperty]
    public partial bool ShowReviewDetails { get; set; }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void ToggleReviewDetails() => ShowReviewDetails = !ShowReviewDetails;

    [ObservableProperty]
    public partial int ReviewSaveCount { get; private set; }

    /// <summary>Whether any kind of work still has no model (the Advanced row then asks for one).</summary>
    public bool Incomplete => Enum.GetValues<Tier>().Any(t => !_config.Config.Tiers.ContainsKey(t));

    /// <summary>Shows the config as saved (after a load, or when the page opens).</summary>
    public void Load()
    {
        _loading = true;
        var config = _config.Config;
        Services = config.Connections.Select(c => new ServiceOption(c.Id, ServicePresets.NameOf(c).Name)).ToList();
        OnPropertyChanged(nameof(HasServices));
        foreach (var row in Rows)
            row.Load(config.Tiers.GetValueOrDefault(row.Tier), Services);
        ReviewTier = config.Review.Tier;
        FallbackIndex = config.Review.Fallbacks.Count > 0 ? 1 + (int)config.Review.Fallbacks[0] : 0;
        DifferentLab = config.Review.RequireDifferentLab;
        (ReviewError, ReviewErrorCode) = (null, null);
        _loading = false;
        Explain();
    }

    partial void OnReviewTierChanged(Tier value)
    {
        OnPropertyChanged(nameof(ReviewTierIndex));
        CommitReview();
    }

    partial void OnFallbackIndexChanged(int value) => CommitReview();

    partial void OnDifferentLabChanged(bool value) => CommitReview();

    private void CommitReview()
    {
        if (_loading)
            return;
        var fallbacks = FallbackIndex > 0 ? new EquatableList<Tier>([(Tier)(FallbackIndex - 1)]) : new EquatableList<Tier>([]);
        var review = new ReviewBinding(ReviewTier, DifferentLab, fallbacks);
        if (_config.Save(_config.Config with { Review = review }) is { } error)
        {
            (ReviewError, ReviewErrorCode) = (ModelsText.NotSaved, error.Code);
            return;
        }
        (ReviewError, ReviewErrorCode) = (null, null);
        ReviewSaveCount++;
        Explain();
    }

    /// <summary>The drawn explanation: which builders share the reviewer's lab and where their reviews go instead.</summary>
    private void Explain()
    {
        var config = _config.Config;
        var catalog = _catalog.Last;
        var reviewerLab = LabOf(config, ReviewTier, catalog);
        var same = Enum.GetValues<Tier>().Where(t => t != ReviewTier && reviewerLab is not null && LabOf(config, t, catalog) == reviewerLab).ToList();
        if (reviewerLab is not null && config.Tiers.ContainsKey(ReviewTier))
            same.Insert(0, ReviewTier); // a tier reviewed on itself always shares its lab
        Explanation = ModelsText.ReviewerExplanation(ReviewTier, FallbackIndex > 0 ? (Tier)(FallbackIndex - 1) : null, DifferentLab, same);
    }

    private static string? LabOf(ModelConfig config, Tier tier, ModelCatalog catalog)
    {
        if (!config.Tiers.TryGetValue(tier, out var binding) || config.Connection(binding.Connection) is not { } connection)
            return null;
        var entry = TierResolver.CatalogProvider(connection) is { } p ? catalog.Find(p, binding.Model) : null;
        return TierResolver.Lab(connection, entry);
    }

    /// <summary>A newer catalog landed (review F-03): each row's model list and price follow it; nothing is saved.</summary>
    public void RefreshCatalog()
    {
        foreach (var row in Rows)
            row.RefreshCatalog();
        Explain();
    }

    /// <summary>Saves one tier; null when saved, else the code (nothing written).</summary>
    internal string? Save(Tier tier, TierBinding binding)
    {
        var tiers = new Dictionary<Tier, TierBinding>(_config.Config.Tiers) { [tier] = binding };
        var error = _config.Save(_config.Config with { Tiers = tiers });
        if (error is null)
        {
            Explain();
            OnPropertyChanged(nameof(Incomplete));
        }
        return error?.Code;
    }

    internal IReadOnlyList<string> ModelsFor(string? connectionId) =>
        connectionId is not null && _config.Config.Connection(connectionId) is { } c
            ? ConnectionsViewModel.CatalogModels(c, _catalog.Last).Select(m => m.Id).Order(StringComparer.Ordinal).ToList()
            : [];

    internal void Post(Action action) => _dispatcher.Post(action);

    /// <summary>The price line from the catalog in hand (no fetch): at load, for each saved binding.</summary>
    internal PriceView? Lookup(string? connectionId, string model)
    {
        if (connectionId is null || model.Length == 0 || _config.Config.Connection(connectionId) is not { } c)
            return null;
        var catalog = _catalog.Last;
        var provider = TierResolver.CatalogProvider(c);
        return Price(c, model, catalog, provider is null ? null : catalog.Find(provider, model), null);
    }

    /// <summary>Looks the model up, fetching the live catalog at once when it is not cached (off the UI thread).</summary>
    internal async Task<PriceView?> LookUpAsync(string connectionId, string model)
    {
        if (_config.Config.Connection(connectionId) is not { } c)
            return null;
        try
        {
            var found = await _catalog.LookUpAsync(c, model, CancellationToken.None).ConfigureAwait(false);
            return Price(c, model, found.Catalog, found.Entry, found.FetchError);
        }
        catch (OperationCanceledException)
        {
            return Lookup(connectionId, model);
        }
    }

    private static PriceView Price(ConnectionConfig connection, string model, ModelCatalog catalog, CatalogModel? entry, string? fetchError)
    {
        var name = ServicePresets.NameOf(connection).Name;
        var fetched = entry is not null && catalog.IsFallback(entry) ? null : catalog.Provenance.FetchedAt;
        var source = ModelsText.PricesAsOf(fetched) + (fetchError is null ? string.Empty : " " + ModelsText.CatalogOffline);
        return entry?.Pricing is { } p
            ? new PriceView(ModelsText.PricePerMillion(p.InputPerMTok, p.OutputPerMTok), false, source)
            : new PriceView(ModelsText.NoPriceFound(model, name), true, source);
    }
}
