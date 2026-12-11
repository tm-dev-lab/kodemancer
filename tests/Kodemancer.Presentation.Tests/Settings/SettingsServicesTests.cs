using Kodemancer.Core.Catalog;
using Kodemancer.Hosting;
using Kodemancer.Presentation.Settings;

namespace Kodemancer.Presentation.Tests.Settings;

public sealed class SettingsServicesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "km-scene-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    /// <summary>
    /// M3-15 scenes: keys live in memory (a remembered test gets a fake key, so its row reads "Works"), and every Test is
    /// answered with the scene's word: no Credential Manager, no provider.
    /// </summary>
    [Fact]
    public async Task ForScene_SeedsKeysForRememberedTestsAndCannedAnswers_M3_15()
    {
        var home = Path.Combine(_root, "home");
        var data = Path.Combine(_root, "data");
        // The scene's host follows the real OS (APPDATA on Windows, HOME on Linux), so the test gives both and writes the
        // config where that host looks (CI on Windows: M3-15).
        string? Env(string name) => name switch { "HOME" => home, "APPDATA" => Path.Combine(home, "roaming"), _ => null };
        var probe = new HostContext { GetEnv = Env };
        var config = HostPaths.DefaultConfigFile(probe)!;
        Directory.CreateDirectory(Path.GetDirectoryName(config)!);
        Directory.CreateDirectory(data);
        File.WriteAllText(config, SettingsHarness.TwoServices);
        var connections = ConfigFile.Load(probe, null, repo: null).Value.Config.Connections;
        var claude = connections.Single(c => c.Id == "claude");
        var openai = connections.Single(c => c.Id == "openai");
        Assert.True(new ConnectionTestLog(data).Record(new(claude.Id, ConnectionTestLog.Fingerprint(claude), true, "ok", SettingsHarness.Now)).IsSuccess);

        var scene = SettingsServices.ForScene("refused", data, Env);
        var test = await scene.Tester(openai, "gpt-5-mini", ModelCatalog.Empty, CancellationToken.None);

        Assert.IsType<MemoryCredentialStore>(scene.Host.Credentials);
        Assert.Equal(KeyState.Saved, ConnectionKeys.State(scene.Host, claude));
        Assert.Equal(KeyState.Missing, ConnectionKeys.State(scene.Host, openai));
        Assert.Equal(KeyTestStatus.Refused, test.Status);
    }
}
