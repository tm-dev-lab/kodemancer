using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Models;
using Kodemancer.Hosting;
using Kodemancer.Hosting.Delivery;
using Kodemancer.Presentation.Session;
using Kodemancer.Presentation.Shell;

namespace Kodemancer.Presentation.Settings;

/// <summary>The Settings page and its two Advanced pages (owner answer 3: one page, no sub-navigation).</summary>
public enum SettingsSubpage
{
    Main,
    Models,
    Commands,
}

/// <summary>The app-wide preferences Settings changes (the shell owns them): theme and reduced motion.</summary>
public sealed record AppearanceHooks(
    Func<AppPreferences> Current,
    Func<ThemeChoice, Result<bool, PresentationError>> SetTheme,
    Func<bool, Result<bool, PresentationError>> SetReducedMotion)
{
    public static AppearanceHooks Inert { get; } = new(() => new AppPreferences(), _ => true, _ => true);
}

/// <summary>What Settings reads from outside: the app's services, the shell's seams and the project consent dialog.</summary>
public sealed record SettingsDeps(
    SettingsServices Services,
    IUiDispatcher Dispatcher,
    ILauncher Launcher,
    TimeProvider Time,
    string DataDir,
    AutonomyConsentViewModel Consent,
    AppearanceHooks Appearance);

/// <summary>
/// M3-15 (main/Settings): the Settings page. AI services (<see cref="ConnectionsViewModel"/>), How features run (the project's
/// Autonomous consent), Spending limits (no limit by default, owner 2026-12-10), Advanced (Which AI does what, the command
/// lists, Supervised), Appearance and About. Every change saves itself; invalid input shows under its field and is not saved.
/// Disk and Credential Manager are read off the UI thread when the page opens; results come back through the dispatcher.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly SettingsDeps _deps;
    private readonly ConfigSlot _config;
    private int _generation;

    public SettingsViewModel(SettingsDeps deps)
    {
        _deps = deps ?? throw new ArgumentNullException(nameof(deps));
        _config = new ConfigSlot(deps.Services);
        Connections = new ConnectionsViewModel(deps.Services, deps.Dispatcher, _config, deps.DataDir, deps.Time);
        Tiers = new TiersViewModel(_config, deps.Services.Catalog, deps.Dispatcher);
        Commands = new CommandsViewModel();
        Connections.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(ConnectionsViewModel.IsEmpty))
                OnPropertyChanged(nameof(ShowsFirstRun));
        };
        Connections.Changed += () =>
        {
            Tiers.Load();
            RefreshAdvanced();
            Changed?.Invoke();
        };
        Consent.Closed += accepted =>
        {
            if (accepted)
                IsAutonomous = true;
            Changed?.Invoke();
        };
        var prefs = deps.Appearance.Current();
        _theme = prefs.Theme;
        _reducedMotion = prefs.ReducedMotion;
    }

    public ConnectionsViewModel Connections { get; }

    public TiersViewModel Tiers { get; }

    public CommandsViewModel Commands { get; }

    /// <summary>The project-scope consent dialog (Autonomous for every feature).</summary>
    public AutonomyConsentViewModel Consent => _deps.Consent;

    /// <summary>Raised when something the scene report or the shell reads changed (state word, limits, mode).</summary>
    public event Action? Changed;

    /// <summary>The page was left (M3-15 review F-02): the view empties every key box, so a typed key never waits there.</summary>
    public event Action? Left;

    /// <summary>The shell moved to another page.</summary>
    public void Leave() => Left?.Invoke();

    /// <summary>Raised after a spending limit or Supervised is saved: the shell reloads the Board so its lane shows the new limit.</summary>
    public event Action? ProjectSettingsSaved;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMain), nameof(IsModels), nameof(IsCommands))]
    public partial SettingsSubpage Subpage { get; private set; }

    public bool IsMain => Subpage == SettingsSubpage.Main;

    public bool IsModels => Subpage == SettingsSubpage.Models;

    public bool IsCommands => Subpage == SettingsSubpage.Commands;

    /// <summary>gap2/StatesA loading: "Checking your saved keys", while the first read runs.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsFirstRun))]
    public partial bool IsLoading { get; private set; }

    /// <summary>gap2/SettingsStates C: "No AI service yet", once the read is done and the file is not damaged.</summary>
    public bool ShowsFirstRun => !IsLoading && !ConfigDamaged && Connections.IsEmpty;

    /// <summary>The AI services file exists but cannot be read: shown, never written over.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConfigDamaged), nameof(ShowsFirstRun), nameof(ShowsConfigNotice), nameof(ConfigNoticeTitle), nameof(ConfigNoticeBody))]
    public partial string? ConfigProblemCode { get; private set; }

    public bool ConfigDamaged => ConfigProblemCode is not null;

    /// <summary>M3-36: the damaged AI services file was copied aside and started again (until a service is saved again).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsConfigNotice), nameof(ConfigNoticeTitle), nameof(ConfigNoticeBody))]
    public partial bool ConfigWasReset { get; private set; }

    public bool ShowsConfigNotice => ConfigDamaged || ConfigWasReset;

    public string ConfigNoticeTitle => SettingsText.ConfigNoticeTitle(!ConfigDamaged && ConfigWasReset);

    public string ConfigNoticeBody => SettingsText.ConfigNoticeBody(!ConfigDamaged && ConfigWasReset);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProject), nameof(Subtitle))]
    public partial string? ProjectRoot { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Subtitle))]
    public partial string? ProjectName { get; private set; }

    public bool HasProject => ProjectRoot is not null;

    public string Subtitle => SettingsText.Subtitle(ProjectName);

    /// <summary>"Which AI does what": its line under the row (asks for a choice while a kind of work has no model).</summary>
    [ObservableProperty]
    public partial string WhichAiLine { get; private set; } = SettingsText.WhichAiDoesWhatBody;

    /// <summary>"12 commands".</summary>
    [ObservableProperty]
    public partial string CommandsLine { get; private set; } = SettingsText.CommandCount(0);

    /// <summary>The catalog refresh the last open started (tests await it).</summary>
    public Task CatalogRefresh { get; private set; } = Task.CompletedTask;

    /// <summary>The last open (tests await it).</summary>
    public Task Loading { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Opens the page on its main view for the open project (or none): the AI services file, the keys' states, the project's
    /// limits, consent and command lists are read off the UI thread, then shown together. The catalog refresh runs behind.
    /// </summary>
    public Task OpenAsync(ProjectView? project)
    {
        var generation = ++_generation;
        Subpage = SettingsSubpage.Main;
        ProjectRoot = project?.Root;
        ProjectName = project?.Name;
        Hints(project);
        IsLoading = true;
        Changed?.Invoke();
        var root = project?.Root;
        var host = _deps.Services.Host;
        Loading = Task.Run(() =>
        {
            var shown = false;
            try
            {
                Read(generation, root, host);
                shown = true;
            }
            finally
            {
                // Review note 3: an unexpected failure still ends "Checking your saved keys" (the error reaches the task).
                if (!shown)
                    _deps.Dispatcher.Post(() =>
                    {
                        if (generation != _generation)
                            return;
                        IsLoading = false;
                        Changed?.Invoke();
                    });
            }
        });
        CatalogRefresh = RefreshCatalogAsync();
        return Loading;
    }

    /// <summary>The page's reads (off the UI thread), then one post that shows them together.</summary>
    private void Read(int generation, string? root, HostContext host)
    {
        _deps.Services.Catalog.Prime(); // review F-03: prices and model lists from disk before any fetch
        Intake.IntakeRebuild.Guard("settings repair", () => SettingsRepair.Repair(host, _deps.Services.ConfigPath, root, _deps.Time.GetUtcNow())); // M3-36
        _config.Load();
        var configReset = SettingsRepair.WasReset(_config.Path ?? SettingsRepair.ConfigFile(host, _deps.Services.ConfigPath));

        var states = Connections.ReadStates();
        var commands = CommandsViewModel.Read(host, root);
        Result<LoadedProjectSettings, Core.Binding.BindingError>? settings = root is null ? null : (Result<LoadedProjectSettings, Core.Binding.BindingError>?)ProjectSettingsStore.Load(host, root);
        var consent = root is null ? null : AutonomyConsents.ForProject(new DeliveryPaths(root));
        _deps.Dispatcher.Post(() =>
        {
            if (generation != _generation)
                return;
            ConfigProblemCode = _config.Problem?.Code;
            ConfigWasReset = configReset;
            Connections.Show(states);
            Tiers.Load();
            Commands.Show(root, commands.File, commands.Load);
            ShowProject(settings, consent);
            RefreshAdvanced();
            IsLoading = false;
            Changed?.Invoke();
        });
    }

    /// <summary>Fetches the catalog when it is stale (once per app run; failures keep the cached one, M3-27).</summary>
    private async Task RefreshCatalogAsync()
    {
        try
        {
            var before = _deps.Services.Catalog.Last;
            var fresh = await _deps.Services.Catalog.EnsureFreshAsync(CancellationToken.None).ConfigureAwait(false);
            if (!ReferenceEquals(fresh, before))
                _deps.Dispatcher.Post(Tiers.RefreshCatalog); // review F-03: the rows follow the catalog that landed
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or TaskCanceledException or UnauthorizedAccessException)
        {
            // The catalog is advisory here: prices show "as of" the cached copy, and a missing price shows $0 with its line.
        }
    }

    [RelayCommand]
    private void OpenModels()
    {
        Tiers.Load();
        Subpage = SettingsSubpage.Models;
        Changed?.Invoke();
    }

    [RelayCommand]
    private void OpenCommands()
    {
        Subpage = SettingsSubpage.Commands;
        Changed?.Invoke();
    }

    /// <summary>"Back to Settings" (and Esc on an Advanced page).</summary>
    [RelayCommand]
    public void Back()
    {
        if (Subpage == SettingsSubpage.Main)
            return;
        Subpage = SettingsSubpage.Main;
        RefreshAdvanced();
        Changed?.Invoke();
    }

    /// <summary>"Open the file": the folder of a damaged file, in Explorer (never opened as a program).</summary>
    [RelayCommand]
    private void OpenConfigFolder()
    {
        if (_config.Path is { } path && Path.GetDirectoryName(path) is { Length: > 0 } dir)
            _deps.Launcher.OpenFolder(dir);
    }

    [RelayCommand]
    private void OpenCommandsFolder()
    {
        if (Commands.File is { } path && Path.GetDirectoryName(path) is { Length: > 0 } dir)
            _deps.Launcher.OpenFolder(dir);
    }

    private void RefreshAdvanced()
    {
        WhichAiLine = Tiers.Incomplete ? SettingsText.WhichAiMissing : SettingsText.WhichAiDoesWhatBody;
        CommandsLine = SettingsText.CommandCount(Commands.AllowedCount);
    }

    /// <summary>A stable word for the scene harness (<c>settings</c>, <c>settings:loading</c>, <c>settings:models</c>, …). Not shown.</summary>
    public string SceneWord => IsLoading ? "settings:loading"
        : Consent.IsOpen ? "settings:consent"
        : Subpage == SettingsSubpage.Models ? "settings:models"
        : Subpage == SettingsSubpage.Commands ? (Commands.ShowsNotice ? "settings:commands-damaged" : "settings:commands")
        : ShowsConfigNotice ? "settings:damaged"
        : Connections.Add.IsOpen ? "settings:add-" + Connections.Add.Stage.ToString().ToLowerInvariant()
        : Connections.Rows.Count == 0 ? "settings:empty"
        : "settings";
}
