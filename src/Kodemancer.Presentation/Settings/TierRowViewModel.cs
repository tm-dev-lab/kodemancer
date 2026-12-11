using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kodemancer.Core.Binding;
using Kodemancer.Core.Models;

namespace Kodemancer.Presentation.Settings;

/// <summary>An AI service in a tier's picker: its id (saved) and its name for people (shown).</summary>
public sealed record ServiceOption(string Id, string Name)
{
    public override string ToString() => Name;
}

/// <summary>An effort in the picker; null is the service's default.</summary>
public sealed record EffortOption(Effort? Effort)
{
    public static IReadOnlyList<EffortOption> All { get; } = [new((Effort?)null), new(Core.Models.Effort.Low), new(Core.Models.Effort.Medium), new(Core.Models.Effort.High)];

    public string Name => ModelsText.EffortName(Effort);

    public override string ToString() => Name;
}

/// <summary>Which field of a row was saved last (the view plays the Confirm tick beside it).</summary>
public enum TierField
{
    Service,
    Model,
    Effort,
}

/// <summary>
/// M3-15 (frame 4's tiers table, under Advanced): one kind of work: its AI service, its model (picked from the catalog's models
/// of that service, or typed: local and fine-tuned names are allowed; never a built-in list), its effort and what it is used
/// for. Each change saves at once (autosave, no Save button); an empty model shows inline and nothing is saved. The model's
/// price line and the catalog's age sit behind "Show details" (M3-27).
/// </summary>
public sealed partial class TierRowViewModel : ObservableObject
{
    private readonly TiersViewModel _owner;
    private bool _loading;

    // The last service and effort the person (or the config) chose. A picker that clears its selection while it is laid out or
    // recycled writes null back through its two-way binding (M3-15, Windows CI); that is not a choice and never saves.
    private ServiceOption? _service;
    private EffortOption _effort = EffortOption.All[0];

    internal TierRowViewModel(TiersViewModel owner, Tier tier)
    {
        _owner = owner;
        Tier = tier;
    }

    public Tier Tier { get; }

    public string Name => ModelsText.TierName(Tier);

    public string UsedFor => ModelsText.TierUsedFor(Tier);

    public string ServiceName => ModelsText.Service + ", " + Name;

    public string ModelName => ModelsText.Model + ", " + Name;

    public string EffortName => ModelsText.Effort + ", " + Name;

    public string DetailsName => SettingsText.ShowDetails + ", " + Name;

    [ObservableProperty]
    public partial ServiceOption? Service { get; set; }

    /// <summary>The catalog's model ids for the chosen service, sorted; the box also takes a typed name.</summary>
    /// <summary>The configured AI services the row's picker offers.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<ServiceOption> ServiceOptions { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<string> ModelOptions { get; private set; } = [];

    [ObservableProperty]
    public partial string Model { get; set; } = string.Empty;

    [ObservableProperty]
    public partial EffortOption? Effort { get; set; } = EffortOption.All[0];

    [ObservableProperty]
    public partial string? Error { get; private set; }

    /// <summary>The code of a failed save, shown behind "Show details" (review note 7: never inside the sentence).</summary>
    [ObservableProperty]
    public partial string? ErrorCode { get; private set; }

    /// <summary>The field saved last and a counter that changes on every save (the view's Confirm tick, 240 ms).</summary>
    [ObservableProperty]
    public partial TierField SavedField { get; private set; }

    [ObservableProperty]
    public partial int SaveCount { get; private set; }

    [ObservableProperty]
    public partial string? PriceLine { get; private set; }

    /// <summary>The owner's "No price found for … ; spend shows as $0" is said in the row itself, never only in details.</summary>
    [ObservableProperty]
    public partial bool PriceMissing { get; private set; }

    [ObservableProperty]
    public partial string? CatalogLine { get; private set; }

    [ObservableProperty]
    public partial bool IsLookingUp { get; private set; }

    [ObservableProperty]
    public partial bool ShowDetails { get; set; }

    /// <summary>The lookup started by the last model change (tests await it).</summary>
    public Task Pending { get; private set; } = Task.CompletedTask;

    [RelayCommand]
    private void ToggleDetails() => ShowDetails = !ShowDetails;

    /// <summary>Shows the saved binding without saving it again.</summary>
    internal void Load(TierBinding? binding, IReadOnlyList<ServiceOption> services)
    {
        _loading = true;
        ServiceOptions = services;
        Service = _service = binding is null ? null : services.FirstOrDefault(s => s.Id == binding.Connection) ?? new ServiceOption(binding.Connection, binding.Connection);
        Model = binding?.Model ?? string.Empty;
        Effort = _effort = EffortOption.All.FirstOrDefault(e => e.Effort == binding?.Effort) ?? EffortOption.All[0];
        (Error, ErrorCode) = (null, null);
        ModelOptions = _owner.ModelsFor(Service?.Id);
        _loading = false;
        ShowPrice(_owner.Lookup(Service?.Id, Model));
    }

    partial void OnServiceChanged(ServiceOption? value)
    {
        if (_loading || value is null || value == _service)
            return;
        _service = value;
        ModelOptions = _owner.ModelsFor(value?.Id);
        Commit(TierField.Service);
    }

    partial void OnModelChanged(string value)
    {
        if (!_loading)
            Commit(TierField.Model);
    }

    partial void OnEffortChanged(EffortOption? value)
    {
        if (_loading || value is null || value == _effort)
            return;
        _effort = value;
        Commit(TierField.Effort);
    }

    private void Commit(TierField field)
    {
        var model = Model.Trim();
        if (_service is null)
        {
            Error = ModelsText.PickService;
            return;
        }
        if (model.Length == 0)
        {
            Error = ModelsText.ModelEmpty;
            return;
        }
        if (_owner.Save(Tier, new TierBinding(_service.Id, model, _effort.Effort)) is { } code)
        {
            (Error, ErrorCode) = (ModelsText.NotSaved, code);
            return;
        }
        (Error, ErrorCode) = (null, null);
        SavedField = field;
        SaveCount++;
        if (field != TierField.Effort)
            Pending = LookUpAsync(_service.Id, model);
    }

    private async Task LookUpAsync(string connection, string model)
    {
        IsLookingUp = true;
        var found = await _owner.LookUpAsync(connection, model).ConfigureAwait(false);
        _owner.Post(() =>
        {
            if (_service?.Id != connection || Model.Trim() != model)
                return; // a later pick won
            IsLookingUp = false;
            ShowPrice(found);
        });
    }

    /// <summary>The catalog changed: the model list and the price line follow it (a lookup in flight answers for itself).</summary>
    internal void RefreshCatalog()
    {
        ModelOptions = _owner.ModelsFor(_service?.Id);
        if (!IsLookingUp)
            ShowPrice(_owner.Lookup(_service?.Id, Model));
    }

    internal void ShowPrice(PriceView? price)
    {
        PriceLine = price?.Line;
        PriceMissing = price?.Missing ?? false;
        CatalogLine = price?.Catalog;
    }
}

/// <summary>A model's price line and the catalog's source line, as shown.</summary>
public sealed record PriceView(string Line, bool Missing, string Catalog);
