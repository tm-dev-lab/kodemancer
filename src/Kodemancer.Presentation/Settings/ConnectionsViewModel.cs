using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Kodemancer.Core.Binding;
using Kodemancer.Core.Catalog;
using Kodemancer.Hosting;
using Kodemancer.Presentation.Session;

namespace Kodemancer.Presentation.Settings;

/// <summary>
/// M3-15 (main/Settings "AI services"): the configured connections as rows, their keys and their tests, and the add form
/// (<see cref="AddServiceViewModel"/>). A key goes straight from the view's password box to Credential Manager
/// (<see cref="ConnectionKeys.Save"/>) and is never kept, shown, logged or written to a file. A test is one short request
/// (each one is paid), run only when asked or right after a key is saved; its result is remembered per connection
/// (<see cref="ConnectionTestLog"/>), so "Works" survives a restart. Network and disk run off the UI thread; results come back
/// through <see cref="IUiDispatcher"/>.
/// </summary>
public sealed partial class ConnectionsViewModel : ObservableObject
{
    private readonly SettingsServices _services;
    private readonly IUiDispatcher _dispatcher;
    private readonly ConnectionTestLog _tests;

    internal ConnectionsViewModel(SettingsServices services, IUiDispatcher dispatcher, ConfigSlot config, string dataDir, TimeProvider time)
    {
        _services = services;
        _dispatcher = dispatcher;
        Config = config;
        Time = time;
        _tests = new ConnectionTestLog(dataDir);
        Add = new AddServiceViewModel(this);
    }

    internal ConfigSlot Config { get; }

    internal TimeProvider Time { get; }

    internal SettingsServices Services => _services;

    internal IUiDispatcher Dispatcher => _dispatcher;

    internal ConnectionTestLog Tests => _tests;

    public ObservableCollection<ConnectionRowViewModel> Rows { get; } = [];

    public AddServiceViewModel Add { get; }

    /// <summary>gap2/SettingsStates C: no AI service yet (and the add form closed).</summary>
    [ObservableProperty]
    public partial bool IsEmpty { get; private set; }

    /// <summary>Raised after a row's status settles or the list is rebuilt (the shell's scene report, the first-run step).</summary>
    public event Action? Changed;

    /// <summary>
    /// The rows' states, read off the UI thread (Credential Manager and the test log): what <see cref="Show"/> applies.
    /// </summary>
    internal IReadOnlyList<(ConnectionConfig Connection, RowStatus Status, SettingsProblem? Problem)> ReadStates()
    {
        var config = Config.Config;
        return config.Connections.Select(c => State(c)).ToList();
    }

    private (ConnectionConfig, RowStatus, SettingsProblem?) State(ConnectionConfig c)
    {
        var name = ServicePresets.NameOf(c).Name;
        var tested = _tests.For(c);
        RowStatus Tested(RowStatus untested) => tested is null ? untested : tested.Ok ? RowStatus.Works : RowStatus.DidNotWork;
        return ConnectionKeys.State(_services.Host, c) switch
        {
            KeyState.NotNeeded => (c, Tested(RowStatus.NoKeyNeeded), null),
            KeyState.Saved => (c, Tested(RowStatus.KeySaved), null),
            KeyState.Missing => (c, RowStatus.NeedsKey, null),
            KeyState.Unsupported => (c, RowStatus.NeedsKey, SettingsProblems.ForKey("credman_unsupported", name)),
            _ => (c, RowStatus.DidNotWork, new SettingsProblem(SettingsText.FailedTitle(name), SettingsText.FailedBody, null, ProblemAction.None, "credman_failed", false)),
        };
    }

    /// <summary>Builds the rows on the UI thread from states read in the background.</summary>
    internal void Show(IReadOnlyList<(ConnectionConfig Connection, RowStatus Status, SettingsProblem? Problem)> states)
    {
        Rows.Clear();
        var config = Config.Config;
        var names = config.Connections.Select(c => ServicePresets.NameOf(c).Name).ToList();
        foreach (var (connection, status, problem) in states)
        {
            var (name, family) = ServicePresets.NameOf(connection);
            if (names.Count(n => n == name) > 1)
                name = name + " (" + connection.Id + ")";
            var uses = UsesOf(config, connection.Id);
            var row = new ConnectionRowViewModel(this, connection, name,
                uses.Count == 0 && connection.KeyRef is null && family is null ? SettingsText.NoKeyNeeded : SettingsText.UsedFor(family, uses), status)
            {
                Problem = problem,
            };
            Rows.Add(row);
        }
        IsEmpty = Rows.Count == 0;
        Changed?.Invoke();
    }

    /// <summary>What the tiers and the reviewer use a connection for, in the frame's order: planning, building, quick tasks, reviews.</summary>
    public static IReadOnlyList<string> UsesOf(ModelConfig config, string connectionId)
    {
        ArgumentNullException.ThrowIfNull(config);
        var uses = Enum.GetValues<Tier>().Where(t => config.Tiers.TryGetValue(t, out var b) && b.Connection == connectionId)
            .Select(SettingsText.TierUse).ToList();
        if (config.Tiers.TryGetValue(config.Review.Tier, out var reviewer) && reviewer.Connection == connectionId)
            uses.Add(SettingsText.ReviewsUse);
        return uses;
    }

    /// <summary>
    /// The model a test asks: one a tier already uses on this connection (the cheapest tier first), else the catalog's least
    /// expensive priced model of the connection's provider; null when neither exists (the person types one).
    /// </summary>
    public static string? TestModel(ModelConfig config, ConnectionConfig connection, ModelCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(catalog);
        foreach (var tier in new[] { Tier.Fast, Tier.Standard, Tier.Deep })
            if (config.Tiers.TryGetValue(tier, out var b) && b.Connection == connection.Id)
                return b.Model;
        return CatalogModels(connection, catalog)
            .OrderBy(m => m.Pricing is { } p ? p.InputPerMTok + p.OutputPerMTok : decimal.MaxValue)
            .ThenBy(m => m.Id, StringComparer.Ordinal).FirstOrDefault()?.Id;
    }

    /// <summary>The catalog's models of the connection's provider (none when the provider is unknown).</summary>
    public static IEnumerable<CatalogModel> CatalogModels(ConnectionConfig connection, ModelCatalog catalog) =>
        TierResolver.CatalogProvider(connection) is { } provider ? catalog.Models.Where(m => m.Provider == provider) : [];

    internal async Task TestAsync(ConnectionRowViewModel row)
    {
        var model = TestModel(Config.Config, row.Connection, _services.Catalog.Last);
        if (model is null)
        {
            row.Problem = new SettingsProblem(SettingsText.FailedTitle(row.Name), ModelsText.TestNeedsModel, null, ProblemAction.None, "no_model", true);
            return;
        }
        row.Problem = null;
        row.Status = RowStatus.Testing;
        var result = await RunTestAsync(row.Connection, model).ConfigureAwait(false);
        _dispatcher.Post(() =>
        {
            row.Problem = SettingsProblems.ForTest(result, row.Name, inForm: false);
            row.Settle(result.Status == KeyTestStatus.Ok ? RowStatus.Works : RowStatus.DidNotWork);
            Changed?.Invoke();
        });
    }

    /// <summary>One test, remembered (a failed save only loses the memory). Never throws for a provider's answer.</summary>
    internal async Task<KeyTestResult> RunTestAsync(ConnectionConfig connection, string model)
    {
        KeyTestResult result;
        try
        {
            result = await _services.Tester(connection, model, _services.Catalog.Last, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException)
        {
            result = new KeyTestResult(connection.Id, model, KeyTestStatus.Unreachable, "connect_failed");
        }
        _ = _tests.Record(new ConnectionTestRecord(connection.Id, ConnectionTestLog.Fingerprint(connection), result.Status == KeyTestStatus.Ok,
            result.Code, Time.GetUtcNow()));
        return result;
    }

    /// <summary>
    /// Stores the key, then starts its test (<see cref="ConnectionRowViewModel.Pending"/>). True when stored: the view clears its
    /// box at once. False keeps the key in the box (gap2/SettingsStates B: "The key is still in the box so you can try again").
    /// </summary>
    internal bool SaveKey(ConnectionRowViewModel row, string key)
    {
        var saved = ConnectionKeys.Save(_services.Host, row.Connection, key);
        if (!saved.Stored)
        {
            row.KeyError = SettingsProblems.KeyEntryError(saved.Code);
            row.Problem = row.KeyError is null ? SettingsProblems.ForKey(saved.Code!, row.Name)
                ?? new SettingsProblem(SettingsText.NotSavedTitle, SettingsText.NotSavedBody, null, ProblemAction.None, saved.Code!, false) : null;
            return false;
        }
        _ = _tests.Forget(row.Id);
        row.KeyError = null;
        row.Problem = null;
        row.KeyNote = saved.Warning is null ? null : SettingsText.KeyShapeOdd;
        row.IsKeyEntryOpen = false;
        row.Settle(RowStatus.KeySaved); // the view cross-fades "Needs a key" to "Key saved"
        Changed?.Invoke();
        row.Pending = TestAsync(row);
        return true;
    }

    internal void RaiseChanged() => Changed?.Invoke();

    /// <summary>The last reload (tests await it).</summary>
    public Task Loading { get; private set; } = Task.CompletedTask;

    /// <summary>Reads the config, the keys' states and the remembered tests off the UI thread, then shows the rows.</summary>
    public Task Reload()
    {
        Loading = Task.Run(() =>
        {
            Config.Load();
            var states = ReadStates();
            _dispatcher.Post(() => Show(states));
        });
        return Loading;
    }
}
