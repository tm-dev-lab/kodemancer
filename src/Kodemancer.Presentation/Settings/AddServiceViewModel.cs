using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kodemancer.Core.Binding;
using Kodemancer.Core.Models;
using Kodemancer.Hosting;

namespace Kodemancer.Presentation.Settings;

/// <summary>Where the add form is.</summary>
public enum AddStage
{
    /// <summary>Step 1: pick a tile.</summary>
    Pick,

    /// <summary>Step 2: paste the key (or, keyless, check the address) and save.</summary>
    Key,

    Testing,

    /// <summary>Connected: "Connected. OpenRouter works." with Done.</summary>
    Connected,

    /// <summary>The test or the save failed: one sentence, one action.</summary>
    Failed,
}

/// <summary>
/// M3-15 (gap2/SettingsConnection): "Add an AI service" expands under the list (Appear): 1 · Which service? (six tiles), 2 · Your key
/// (a password box; nothing else), then one automatic Test and one plain result with one primary, "Done". Name, address and
/// protocol sit behind "Advanced · name, address and protocol", closed; "Other" opens it. The connection is written to the
/// config (atomic, compare-before-write), the key to Credential Manager. Invalid input shows inline and nothing is saved.
/// </summary>
public sealed partial class AddServiceViewModel : ObservableObject
{
    private readonly ConnectionsViewModel _owner;
    private ConnectionConfig? _saved;

    internal AddServiceViewModel(ConnectionsViewModel owner) => _owner = owner;

    [ObservableProperty]
    public partial bool IsOpen { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreset), nameof(NeedsKey), nameof(StepTwo), nameof(KeySiteText), nameof(HasKeySite), nameof(KeyUrl))]
    public partial ServicePreset? Preset { get; private set; }

    public bool HasPreset => Preset is not null;

    public bool NeedsKey => Preset?.NeedsKey ?? false;

    public string StepTwo => NeedsKey ? SettingsText.YourKey : SettingsText.YourAddress;

    public bool HasKeySite => Preset?.KeySite is not null;

    public string KeySiteText => Preset?.KeySite is { } site ? SettingsText.GetOneAt(site) : string.Empty;

    public Uri? KeyUrl => Preset?.KeyUrl is { } url ? new Uri(url) : null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTesting), nameof(IsConnected), nameof(IsFailed), nameof(ShowsKeyBox))]
    public partial AddStage Stage { get; private set; }

    public bool IsTesting => Stage == AddStage.Testing;

    public bool IsConnected => Stage == AddStage.Connected;

    public bool IsFailed => Stage == AddStage.Failed;

    /// <summary>The key box shows until a key is saved; then "Saved in Windows, never shown again" with Replace.</summary>
    public bool ShowsKeyBox => NeedsKey && !KeyStored;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsKeyBox))]
    public partial bool KeyStored { get; private set; }

    [ObservableProperty]
    public partial bool ShowAdvanced { get; set; }

    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Address { get; set; } = string.Empty;

    [ObservableProperty]
    public partial ProtocolFamily Protocol { get; set; }

    /// <summary>The model to test with, asked only when the catalog lists none for the service (a local server, any address).</summary>
    [ObservableProperty]
    public partial string Model { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool AsksModel { get; private set; }

    [ObservableProperty]
    public partial string? NameError { get; private set; }

    [ObservableProperty]
    public partial string? AddressError { get; private set; }

    [ObservableProperty]
    public partial string? ModelError { get; private set; }

    [ObservableProperty]
    public partial string? KeyError { get; private set; }

    [ObservableProperty]
    public partial string? KeyNote { get; private set; }

    [ObservableProperty]
    public partial string ConnectedTitle { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string ConnectedBody { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    public partial SettingsProblem? Problem { get; private set; }

    public bool HasProblem => Problem is not null;

    [ObservableProperty]
    public partial bool ShowProblemDetails { get; set; }

    /// <summary>The save and test that the last Save key or Connect started (tests await it).</summary>
    public Task Pending { get; private set; } = Task.CompletedTask;

    /// <summary>Each step of the form is a scene the shell reports (<c>settings:add-key</c>, <c>settings:add-connected</c>, …).</summary>
    partial void OnStageChanged(AddStage value) => _owner.RaiseChanged();

    [RelayCommand]
    private void Open()
    {
        Reset();
        IsOpen = true;
        _owner.RaiseChanged();
    }

    [RelayCommand]
    private void Cancel()
    {
        var added = _saved is not null;
        Reset();
        IsOpen = false;
        if (added)
            _owner.Reload(); // a service saved before the failed test stays, as a row
        _owner.RaiseChanged();
    }

    /// <summary>"Done": closes the form and shows the new row.</summary>
    [RelayCommand]
    private void Done()
    {
        Reset();
        IsOpen = false;
        _owner.Reload();
    }

    /// <summary>Step 1: a tile pre-fills name, address and protocol; "Other" opens the advanced section for its address.</summary>
    [RelayCommand]
    private void Pick(ServicePreset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        Preset = preset;
        Name = UniqueId(preset.SuggestedId);
        Address = preset.Address ?? string.Empty;
        Protocol = preset.Protocol;
        ShowAdvanced = preset.AsksAddress;
        Stage = AddStage.Key;
        (NameError, AddressError, ModelError, KeyError, Problem, KeyStored) = (null, null, null, null, null, false);
        UpdateAsksModel();
    }

    [RelayCommand]
    private void ToggleAdvanced() => ShowAdvanced = !ShowAdvanced;

    [RelayCommand]
    private void ToggleProblemDetails() => ShowProblemDetails = !ShowProblemDetails;

    /// <summary>Replace (after a saved key): the box comes back; the saved key stays until a new one is saved.</summary>
    [RelayCommand]
    private void ReplaceKey()
    {
        KeyStored = false;
        Stage = AddStage.Key;
        Problem = null;
    }

    [RelayCommand]
    private Task ProblemActionRun()
    {
        switch (Problem?.Action)
        {
            case ProblemAction.EditAddress:
                ShowAdvanced = true;
                Stage = AddStage.Key;
                Problem = null;
                break;
            case ProblemAction.ReplaceKey:
                ReplaceKey();
                break;
            case ProblemAction.TestAgain when _saved is not null:
                Pending = TestAsync(_saved);
                return Pending;
        }
        return Task.CompletedTask;
    }

    partial void OnProtocolChanged(ProtocolFamily value)
    {
        OnPropertyChanged(nameof(ProtocolChoice));
        UpdateAsksModel();
    }

    /// <summary>The picker's item for <see cref="Protocol"/>.</summary>
    public ProtocolChoice ProtocolChoice
    {
        get => ServicePresets.ProtocolChoices.FirstOrDefault(c => c.Family == Protocol) ?? new ProtocolChoice(Protocol);
        set
        {
            if (value is not null)
                Protocol = value.Family;
        }
    }

    partial void OnAddressChanged(string value) => UpdateAsksModel();

    private void UpdateAsksModel() =>
        AsksModel = Preset is not null && ConnectionsViewModel.TestModel(ConfigSlot.Empty, Draft(), _owner.Services.Catalog.Last) is null;

    /// <summary>Keyless services (On this PC): saves the connection and tests it.</summary>
    [RelayCommand]
    private Task Connect()
    {
        if (NeedsKey || !Validate() || SaveConnection() is not { } connection)
            return Task.CompletedTask;
        Pending = TestAsync(connection);
        return Pending;
    }

    /// <summary>
    /// Step 2: saves the connection, then the key, then tests. True when the key was stored: the view clears its box at once;
    /// false keeps it there (an inline error, or Windows refused it).
    /// </summary>
    public bool SaveKey(string key)
    {
        if (!NeedsKey || !Validate())
            return false;
        if (string.IsNullOrWhiteSpace(key))
        {
            KeyError = SettingsText.KeyEmpty;
            return false;
        }
        if (SaveConnection() is not { } connection)
            return false;
        var saved = ConnectionKeys.Save(_owner.Services.Host, connection, key);
        if (!saved.Stored)
        {
            KeyError = SettingsProblems.KeyEntryError(saved.Code);
            if (KeyError is null)
                Fail(SettingsProblems.ForKey(saved.Code!, Preset!.Name)
                    ?? new SettingsProblem(SettingsText.NotSavedTitle, SettingsText.NotSavedBody, SettingsText.TryAgain, ProblemAction.TryAgain, saved.Code!, false));
            return false;
        }
        _ = _owner.Tests.Forget(connection.Id);
        (KeyError, KeyStored) = (null, true);
        KeyNote = saved.Warning is null ? null : SettingsText.KeyShapeOdd;
        Pending = TestAsync(connection);
        return true;
    }

    private async Task TestAsync(ConnectionConfig connection)
    {
        var model = AsksModel ? Model.Trim() : ConnectionsViewModel.TestModel(_owner.Config.Config, connection, _owner.Services.Catalog.Last);
        if (string.IsNullOrEmpty(model))
        {
            ModelError = SettingsText.ModelRequired;
            Stage = AddStage.Key;
            return;
        }
        Stage = AddStage.Testing;
        Problem = null;
        var result = await _owner.RunTestAsync(connection, model).ConfigureAwait(false);
        var count = ConnectionsViewModel.CatalogModels(connection, _owner.Services.Catalog.Last).Count();
        _owner.Dispatcher.Post(() =>
        {
            if (!IsOpen)
                return;
            if (SettingsProblems.ForTest(result, Preset?.Name ?? connection.Id, inForm: true) is { } problem)
            {
                Fail(problem);
                return;
            }
            ConnectedTitle = SettingsText.Connected(Preset?.Name ?? connection.Id);
            ConnectedBody = SettingsText.CanUse(count);
            Stage = AddStage.Connected;
        });
    }

    private void Fail(SettingsProblem problem)
    {
        Problem = problem;
        ShowProblemDetails = false;
        Stage = AddStage.Failed;
    }

    /// <summary>The connection as the form describes it; the key reference is Kodemancer's own target for its name.</summary>
    private ConnectionConfig Draft() => new(Name.Trim(), Protocol, Address.Trim() is { Length: > 0 } a ? a : null,
        Preset?.NeedsKey == true ? ModelConfigLoader.DefaultKeyRef(Name.Trim()) : null);

    private bool Validate()
    {
        var name = Name.Trim();
        var taken = _owner.Config.Config.Connections.Any(c => c.Id == name && c.Id != _saved?.Id);
        NameError = name.Length == 0 ? SettingsText.NameRequired : !IdShape().IsMatch(name) ? SettingsText.NameInvalid : taken ? SettingsText.NameTaken : null;
        var address = Address.Trim();
        var needsAddress = Protocol is ProtocolFamily.ChatCompletions or ProtocolFamily.OpenAIResponses;
        AddressError = (address.Length == 0 && needsAddress) || (address.Length > 0 && !IsWebAddress(address)) ? SettingsText.AddressInvalid : null;
        ModelError = AsksModel && Model.Trim().Length == 0 ? SettingsText.ModelRequired : null;
        if (NameError is not null || AddressError is not null)
            ShowAdvanced = true;
        return NameError is null && AddressError is null && ModelError is null;
    }

    /// <summary>Writes the connection (replacing the one this form saved before a retry); null after a coded failure.</summary>
    private ConnectionConfig? SaveConnection()
    {
        var connection = Draft();
        var config = _owner.Config.Config;
        var kept = config.Connections.Where(c => c.Id != connection.Id && c.Id != _saved?.Id).Append(connection);
        var next = config with { Connections = new EquatableList<ConnectionConfig>(kept) };
        if (_owner.Config.Save(next) is { } error)
        {
            Fail(new SettingsProblem(SettingsText.FailedTitle(Preset?.Name ?? connection.Id), SettingsText.NotSavedConfig, null, ProblemAction.None, error.Code, false));
            return null;
        }
        _saved = connection;
        return connection;
    }

    private string UniqueId(string suggested)
    {
        var ids = _owner.Config.Config.Connections.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        if (!ids.Contains(suggested))
            return suggested;
        for (var n = 2; ; n++)
            if (!ids.Contains(suggested + "-" + n.ToString(System.Globalization.CultureInfo.InvariantCulture)))
                return suggested + "-" + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private void Reset()
    {
        _saved = null;
        Preset = null;
        Stage = AddStage.Pick;
        (Name, Address, Model) = (string.Empty, string.Empty, string.Empty);
        (NameError, AddressError, ModelError, KeyError, KeyNote, Problem) = (null, null, null, null, null, null);
        (KeyStored, ShowAdvanced, AsksModel) = (false, false, false);
    }

    private static bool IsWebAddress(string text) =>
        Uri.TryCreate(text, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    [GeneratedRegex(@"^[A-Za-z0-9._-]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex IdShape();
}
