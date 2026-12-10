using Kodemancer.Core.Binding;

namespace Kodemancer.Cli.Tests;

public class ConfigTests
{
    [Fact]
    public void DefaultConfigFile_OnWindows_IsUnderAppData()
    {
        using var box = new CliSandbox();
        box.Env["APPDATA"] = Path.Combine(box.Root, "AppData");

        Assert.Equal(Path.Combine(box.Root, "AppData", "Kodemancer", "config.json"), CliPaths.DefaultConfigFile(box.Host(windows: true)));
    }

    [Fact]
    public void DefaultConfigFile_WithXdg_UsesXdgConfigHome()
    {
        using var box = new CliSandbox();
        box.Env["XDG_CONFIG_HOME"] = Path.Combine(box.Root, "xdg");

        Assert.Equal(Path.Combine(box.Root, "xdg", "kodemancer", "config.json"), CliPaths.DefaultConfigFile(box.Host()));
    }

    [Fact]
    public void DefaultPaths_WithOnlyHome_UseDotConfigAndDotLocalShare()
    {
        using var box = new CliSandbox();

        Assert.Equal(box.ConfigPath, CliPaths.DefaultConfigFile(box.Host()));
        Assert.Equal(Path.Combine(box.Home, ".local", "share", "kodemancer", "sessions"), CliPaths.SessionsDirectory(box.Host()));
    }

    [Fact]
    public void SessionsDirectory_OnWindows_IsUnderLocalAppData()
    {
        using var box = new CliSandbox();
        box.Env["LOCALAPPDATA"] = Path.Combine(box.Root, "Local");

        Assert.Equal(Path.Combine(box.Root, "Local", "Kodemancer", "sessions"), CliPaths.SessionsDirectory(box.Host(windows: true)));
    }

    [Fact]
    public void Load_ConfigInsideTheRepo_IsRefused()
    {
        using var box = new CliSandbox();
        var path = box.WriteConfig(CliSandbox.AnthropicConfig, Path.Combine(box.Repo, "sub", "config.json"));

        var r = ConfigFile.Load(box.Host(), path, box.Repo);

        Assert.Equal("config_in_repo", r.Error.Code);
    }

    [Fact]
    public void Load_ConfigReachedThroughALinkIntoTheRepo_IsRefused()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // creating a symbolic link needs a privilege the Windows runner may not have
        }
        using var box = new CliSandbox();
        box.WriteConfig(CliSandbox.AnthropicConfig, Path.Combine(box.Repo, "config.json"));
        var link = Path.Combine(box.Root, "link");
        Directory.CreateSymbolicLink(link, box.Repo);

        var r = ConfigFile.Load(box.Host(), Path.Combine(link, "config.json"), box.Repo);

        Assert.Equal("config_in_repo", r.Error.Code);
    }

    [Fact]
    public void Load_ConfigOutsideTheRepo_Parses()
    {
        using var box = new CliSandbox();
        box.WriteConfig(CliSandbox.AnthropicConfig);

        var r = ConfigFile.Load(box.Host(), null, box.Repo);

        Assert.Equal(box.ConfigPath, r.Value.Path);
        Assert.Equal(2, r.Value.Config.Connections.Count);
    }

    [Fact]
    public void Load_MissingFile_IsConfigNotFound()
    {
        using var box = new CliSandbox();

        Assert.Equal("config_not_found", ConfigFile.Load(box.Host(), null, null).Error.Code);
    }

    [Fact]
    public void Resolve_DefaultTarget_ReadsKodemancerSlashConnection_M119()
    {
        using var box = new CliSandbox();
        box.SetKey("claude", "  " + CliSandbox.FakeKey + "\n");

        Assert.Equal(CliSandbox.FakeKey, new KeyResolver(box.Host()).Resolve("credman:Kodemancer/claude", "claude").Value.Reveal());
    }

    [Fact]
    public void Resolve_ExplicitCredmanTarget_IsReadAsWritten_M119()
    {
        using var box = new CliSandbox();
        box.Keys.Write("Kodemancer.Claude", CliSandbox.FakeKey);
        var keys = new KeyResolver(box.Host());

        Assert.Equal(CliSandbox.FakeKey, keys.Resolve("credman:Kodemancer.Claude", "claude").Value.Reveal());
        Assert.Equal(new BindingError("credman_missing", "claude"), keys.Resolve("credman:Other", "claude").Error);
    }

    [Fact]
    public void Resolve_NoCredentialStore_IsCredmanUnsupported()
    {
        using var box = new CliSandbox();

        Assert.Equal(new BindingError("credman_unsupported", "claude"),
            new KeyResolver(box.Host(noCredentialStore: true)).Resolve("credman:Kodemancer/claude", "claude").Error);
    }

    [Fact]
    public async Task ConfigCheck_EnvKeyRef_ExitsTwoNamingTheConnectionNotTheVariable_M119()
    {
        using var box = new CliSandbox();
        box.WriteConfig(CliSandbox.AnthropicConfig.Replace("\"protocol\": \"anthropic\"", "\"protocol\": \"anthropic\", \"keyRef\": \"env:KM_SECRET_VARNAME\"", StringComparison.Ordinal));

        var code = await CliApp.RunAsync(["config", "check"], box.Host(), CancellationToken.None);

        var all = box.Out.ToString() + box.Err.ToString();
        Assert.Equal(ExitCodes.Usage, code);
        Assert.Contains("key_env_removed: connection claude", all, StringComparison.Ordinal);
        Assert.Contains("kodemancer key set claude", all, StringComparison.Ordinal);
        Assert.DoesNotContain("KM_SECRET_VARNAME", all, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConfigCheck_KeysPresent_ReportsAvailabilityWithoutPrintingAnyKey()
    {
        using var box = new CliSandbox();
        box.WriteConfig(CliSandbox.AnthropicConfig);
        box.SetKey("claude", CliSandbox.FakeKey);
        box.SetKey("openai", CliSandbox.FakeKey + "o");

        var code = await CliApp.RunAsync(["config", "check"], box.Host(), CancellationToken.None);

        var all = box.Out.ToString() + box.Err.ToString();
        Assert.Equal(0, code);
        Assert.DoesNotContain(CliSandbox.FakeKey, all, StringComparison.Ordinal);
        Assert.Contains("key available (credman:Kodemancer/claude)", all, StringComparison.Ordinal);
        Assert.Contains("standard: claude/claude-sonnet-4-5, lab anthropic", all, StringComparison.Ordinal);
        Assert.Contains("reviewer (executor standard, different lab required): fast openai/gpt-5-mini", all, StringComparison.Ordinal);
        Assert.Contains("config OK", all, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConfigCheck_MissingKey_ExitsTwoNamingTheConnectionAndKeySet_M119()
    {
        using var box = new CliSandbox();
        box.WriteConfig(CliSandbox.AnthropicConfig);
        box.SetKey("claude", CliSandbox.FakeKey);

        var code = await CliApp.RunAsync(["config", "check"], box.Host(), CancellationToken.None);

        Assert.Equal(ExitCodes.Usage, code);
        Assert.Contains("no key stored for connection openai; run `kodemancer key set openai`", box.Out.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(CliSandbox.FakeKey, box.Out.ToString() + box.Err.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Models_ListsTheCatalogAndWarnsWhenUnverified()
    {
        using var box = new CliSandbox();

        var code = await CliApp.RunAsync(["models", "--provider", "anthropic"], box.Host(), CancellationToken.None);

        Assert.Equal(0, code);
        Assert.Contains("claude-sonnet-4-5", box.Out.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("gpt-5", box.Out.ToString(), StringComparison.Ordinal);
        Assert.Contains("unverified", box.Err.ToString(), StringComparison.Ordinal);
    }
}
