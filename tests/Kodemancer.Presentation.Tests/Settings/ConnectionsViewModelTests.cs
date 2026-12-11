using Kodemancer.Hosting;
using Kodemancer.Presentation.Settings;

namespace Kodemancer.Presentation.Tests.Settings;

/// <summary>M3-15: AI services: rows, keys straight to the key store (never to a file), tests remembered, the add flow.</summary>
public sealed class ConnectionsViewModelTests : IDisposable
{
    private readonly SettingsHarness _h = new();

    public void Dispose() => _h.Dispose();

    [Fact]
    public async Task Open_NoConfig_IsEmptyAndAsksForAService()
    {
        var vm = await _h.OpenAsync();

        Assert.True(vm.Connections.IsEmpty);
        Assert.Empty(vm.Connections.Rows);
        Assert.Equal("settings:empty", vm.SceneWord);
        Assert.False(vm.IsLoading);
    }

    [Fact]
    public async Task Open_TwoServicesNoKeys_RowsNeedAKeyAndSayWhatTheyDo()
    {
        _h.WriteConfig();

        var vm = await _h.OpenAsync();

        Assert.Equal(["claude", "openai"], vm.Connections.Rows.Select(r => r.Id));
        Assert.All(vm.Connections.Rows, r => Assert.Equal(RowStatus.NeedsKey, r.Status));
        Assert.Equal("Anthropic", vm.Connections.Rows[0].Name);
        Assert.Empty(_h.Tests); // opening the page never sends a request (each test is paid)
    }

    [Fact]
    public async Task SaveKey_Stored_GoesToTheKeyStoreOnlyThenTestsOnce()
    {
        _h.WriteConfig();
        var vm = await _h.OpenAsync();
        var row = vm.Connections.Rows[0];

        var stored = row.SaveKey(SettingsHarness.FakeKey);
        await row.Pending;

        Assert.True(stored);
        Assert.Equal(SettingsHarness.FakeKey, _h.Keys.Read(ConnectionKeys.TargetPrefix + "claude"));
        Assert.Equal(RowStatus.Works, row.Status);
        Assert.Single(_h.Tests);
        Assert.False(row.IsKeyEntryOpen);
        // Every file Settings writes (the catalog folder belongs to the catalog refresh running behind).
        foreach (var file in new[] { _h.Home, _h.DataDir, _h.Repo }.SelectMany(d => Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories)))
            Assert.DoesNotContain(SettingsHarness.FakeKey, File.ReadAllText(file), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SaveKey_Empty_InlineErrorNothingStoredNoTest()
    {
        _h.WriteConfig();
        var vm = await _h.OpenAsync();
        var row = vm.Connections.Rows[0];

        Assert.False(row.SaveKey("   "));

        Assert.NotNull(row.KeyError);
        Assert.Null(_h.Keys.Read(ConnectionKeys.TargetPrefix + "claude"));
        Assert.Empty(_h.Tests);
    }

    [Fact]
    public async Task Test_Refused_DidNotWorkWithReplaceKeyAndCode()
    {
        _h.WriteConfig();
        _h.Answer = (c, m) => new KeyTestResult(c.Id, m, KeyTestStatus.Refused, "http_401");
        var vm = await _h.OpenAsync();
        var row = vm.Connections.Rows[0];

        row.SaveKey(SettingsHarness.FakeKey);
        await row.Pending;

        Assert.Equal(RowStatus.DidNotWork, row.Status);
        Assert.Equal(ProblemAction.ReplaceKey, row.Problem!.Action);
        Assert.Contains("invalid_api_key", row.Problem.Code, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Works_IsRememberedAcrossOpens_UntilTheKeyIsReplaced()
    {
        _h.WriteConfig();
        var first = await _h.OpenAsync();
        first.Connections.Rows[0].SaveKey(SettingsHarness.FakeKey);
        await first.Connections.Rows[0].Pending;

        var second = await _h.OpenAsync();

        Assert.Equal(RowStatus.Works, second.Connections.Rows[0].Status);
        Assert.Single(_h.Tests);
    }

    [Fact]
    public async Task Test_UsesATierModelOfThatService()
    {
        _h.WriteConfig();
        var vm = await _h.OpenAsync();

        vm.Connections.Rows[1].SaveKey(SettingsHarness.FakeKey);
        await vm.Connections.Rows[1].Pending;

        Assert.Equal(("openai", "gpt-5-mini"), _h.Tests.Single());
    }

    /// <summary>The UI scenes wait for each step's word: every stage change reaches the shell through Changed.</summary>
    [Fact]
    public async Task AddService_Keyless_EachStepIsReported_M3_15()
    {
        var vm = await _h.OpenAsync();
        var add = vm.Connections.Add;
        var words = new List<string>();
        vm.Changed += () => words.Add(vm.SceneWord);

        add.OpenCommand.Execute(null);
        add.PickCommand.Execute(ServicePresets.All.Single(p => p.Key == "local"));
        add.Model = "llama3.2";
        await add.ConnectCommand.ExecuteAsync(null);
        await add.Pending;

        Assert.Equal(["settings:add-pick", "settings:add-key", "settings:add-testing", "settings:add-connected"], words.Distinct());
    }

    [Fact]
    public async Task AddService_OpenRouter_SavesConnectionAndKeyThenConnected()
    {
        var vm = await _h.OpenAsync();
        var add = vm.Connections.Add;
        add.OpenCommand.Execute(null);
        add.PickCommand.Execute(ServicePresets.All.Single(p => p.Key == "openrouter"));
        add.Model = "vendor/new-model"; // the offline catalog lists no OpenRouter model to test with

        var stored = add.SaveKey(SettingsHarness.FakeKey);
        await add.Pending;

        Assert.True(stored);
        Assert.Equal(AddStage.Connected, add.Stage);
        Assert.Contains("OpenRouter", add.ConnectedTitle, StringComparison.Ordinal);
        Assert.Equal(SettingsHarness.FakeKey, _h.Keys.Read(ConnectionKeys.TargetPrefix + "openrouter"));
        Assert.Contains("\"openrouter\"", File.ReadAllText(_h.ConfigPath), StringComparison.Ordinal);
        Assert.DoesNotContain(SettingsHarness.FakeKey, File.ReadAllText(_h.ConfigPath), StringComparison.Ordinal);
        Assert.Equal("settings:add-connected", vm.SceneWord);

        add.DoneCommand.Execute(null);
        await vm.Connections.Loading;
        Assert.Contains(vm.Connections.Rows, r => r.Id == "openrouter");
    }

    [Fact]
    public async Task AddService_Unreachable_FailedWithEditTheAddress()
    {
        _h.Answer = (c, m) => new KeyTestResult(c.Id, m, KeyTestStatus.Unreachable, "connect_failed");
        var vm = await _h.OpenAsync();
        var add = vm.Connections.Add;
        add.OpenCommand.Execute(null);
        add.PickCommand.Execute(ServicePresets.All.Single(p => p.Key == "local"));
        add.Model = "llama3";

        await add.ConnectCommand.ExecuteAsync(null);

        Assert.Equal(AddStage.Failed, add.Stage);
        Assert.Equal(ProblemAction.EditAddress, add.Problem!.Action);
    }

    [Fact]
    public async Task AddService_NameTaken_InlineErrorNothingSaved()
    {
        _h.WriteConfig();
        var vm = await _h.OpenAsync();
        var add = vm.Connections.Add;
        add.OpenCommand.Execute(null);
        add.PickCommand.Execute(ServicePresets.All.Single(p => p.Key == "anthropic"));
        add.Name = "claude";

        Assert.False(add.SaveKey(SettingsHarness.FakeKey));

        Assert.NotNull(add.NameError);
        Assert.Null(_h.Keys.Read(ConnectionKeys.TargetPrefix + "claude"));
    }

    [Fact]
    public async Task Open_DamagedConfig_CopiedAsideAndStartedAgain_M3_36()
    {
        _h.WriteConfig("{ not json");

        var vm = await _h.OpenAsync();

        Assert.False(vm.ConfigDamaged);
        Assert.True(vm.ShowsConfigNotice);
        Assert.True(vm.ShowsFirstRun); // started again with no AI service
        Assert.Equal((SettingsText.ConfigResetTitle, SettingsText.ConfigResetBody), (vm.ConfigNoticeTitle, vm.ConfigNoticeBody));
        Assert.Equal("settings:damaged", vm.SceneWord);
        vm.OpenConfigFolderCommand.Execute(null);
        Assert.Equal(Path.GetDirectoryName(_h.ConfigPath), _h.Launcher.Opened.Single());
        Assert.False(File.Exists(_h.ConfigPath));
        var copy = Assert.Single(Directory.GetFiles(Path.GetDirectoryName(_h.ConfigPath)!, "config.json" + SettingsRepair.CopyMarker + "*"));
        Assert.Equal("{ not json", File.ReadAllText(copy));
    }
}
