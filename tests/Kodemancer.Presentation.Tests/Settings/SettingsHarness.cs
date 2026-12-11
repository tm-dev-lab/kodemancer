using Kodemancer.Core.Binding;
using Kodemancer.Core.Catalog;
using Kodemancer.Hosting;
using Kodemancer.Hosting.Catalog;
using Kodemancer.Presentation.Settings;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Shell;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Presentation.Tests.Settings;

/// <summary>
/// Settings with fakes: a temporary home (config and data folders), an in-memory key store, an offline catalog served by a
/// fake handler from a temporary folder, a scripted connection test and a Git name answered by a fake runner. Nothing here
/// reaches the network, Windows Credential Manager or the user's folders.
/// </summary>
internal sealed class SettingsHarness : IDisposable
{
    public static readonly DateTimeOffset Now = new(2026, 12, 10, 14, 5, 0, TimeSpan.Zero);

    /// <summary>A fake key built at runtime (never a literal secret in the source).</summary>
    public static string FakeKey { get; } = "sk-" + "test-" + Guid.NewGuid().ToString("N")[..16];

    public const string TwoServices =
        """
        {
          "connections": [
            { "id": "claude", "protocol": "anthropic" },
            { "id": "openai", "protocol": "responses", "baseUrl": "https://api.openai.com/v1" }
          ],
          "tiers": {
            "standard": { "connection": "claude", "model": "claude-sonnet-4-5" },
            "fast": { "connection": "openai", "model": "gpt-5-mini" }
          },
          "review": { "tier": "fast", "requireDifferentLab": true }
        }
        """;

    public SettingsHarness(FakeCatalogHandler? catalog = null)
    {
        Root = Path.Combine(Path.GetTempPath(), "km-settings-" + Guid.NewGuid().ToString("N"));
        Home = Path.Combine(Root, "home");
        Repo = Path.Combine(Root, "invoicer");
        DataDir = Path.Combine(Root, "data");
        Directory.CreateDirectory(Home);
        Directory.CreateDirectory(Repo);
        Directory.CreateDirectory(DataDir);
        Env["HOME"] = Home;
        Handler = catalog ?? new FakeCatalogHandler();
        Host = new HostContext { Credentials = Keys, GetEnv = name => Env.GetValueOrDefault(name), IsWindows = false, CurrentDirectory = Root };
        Catalog = new AppCatalog(new CatalogService(Path.Combine(Root, "catalog"), Handler.Factory, Time) { MinModels = 1 });
        Services = new SettingsServices(Host, Catalog, TestAsync, ConfigPath);
        Consent = new AutonomyConsentViewModel(Runner, Time);
        Appearance = new AppearanceHooks(() => Prefs, t =>
        {
            Prefs = Prefs with { Theme = t };
            return true;
        }, r =>
        {
            Prefs = Prefs with { ReducedMotion = r };
            return true;
        });
    }

    public string Root { get; }

    public string Home { get; }

    public string Repo { get; }

    public string DataDir { get; }

    public Dictionary<string, string> Env { get; } = new(StringComparer.Ordinal);

    public MemoryCredentialStore Keys { get; } = new();

    public HostContext Host { get; }

    public ManualTimeProvider Time { get; } = new(Now);

    public FakeCatalogHandler Handler { get; }

    public AppCatalog Catalog { get; }

    public SettingsServices Services { get; }

    public RecordingRunner Runner { get; } = new();

    public FakeLauncher Launcher { get; } = new();

    public AutonomyConsentViewModel Consent { get; }

    public AppPreferences Prefs { get; set; } = new();

    public AppearanceHooks Appearance { get; }

    public string ConfigPath => Path.Combine(Home, ".config", "kodemancer", "config.json");

    /// <summary>The scripted answer of the next connection test (one minimal request in the real app).</summary>
    public Func<ConnectionConfig, string, KeyTestResult> Answer { get; set; } = (c, m) => new KeyTestResult(c.Id, m, KeyTestStatus.Ok, "ok");

    public List<(string Connection, string Model)> Tests { get; } = [];

    private Task<KeyTestResult> TestAsync(ConnectionConfig connection, string model, ModelCatalog catalog, CancellationToken ct)
    {
        lock (Tests)
            Tests.Add((connection.Id, model));
        return Task.FromResult(Answer(connection, model));
    }

    public void WriteConfig(string json = TwoServices)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
        File.WriteAllText(ConfigPath, json);
    }

    public SettingsViewModel Create() =>
        new(new SettingsDeps(Services, new InlineDispatcher(), Launcher, Time, DataDir, Consent, Appearance));

    /// <summary>Opens the page for the fixture project (or none) and waits for the off-thread read.</summary>
    public async Task<SettingsViewModel> OpenAsync(bool project = true)
    {
        var vm = Create();
        await vm.OpenAsync(project ? new ProjectView("invoicer", Repo, ProjectPhase.Ready, null, null) : null);
        await vm.CatalogRefresh;
        return vm;
    }

    public void Dispose()
    {
        Catalog.Dispose();
        try
        {
            if (Directory.Exists(Root))
                Directory.Delete(Root, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"SettingsHarness: {Root} not removed: {e.Message}");
        }
    }
}
