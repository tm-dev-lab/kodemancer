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
    public void Resolve_EnvKey_ReturnsTheSecret()
    {
        using var box = new CliSandbox();
        box.Env["KM_TEST_ANTHROPIC"] = CliSandbox.FakeKey;

        Assert.Equal(CliSandbox.FakeKey, new KeyResolver(box.Host()).Resolve("env:KM_TEST_ANTHROPIC").Value.Reveal());
    }

    [Fact]
    public void EnvVariables_AllConnections_EnvRefsOnly_M116()
    {
        // M1-16: every env: key variable of every connection (not only the resolved tier); credman: and no key are ignored.
        var config = Kodemancer.Core.Binding.ModelConfigLoader.Parse(
            """
            {
              "connections": [
                { "id": "a", "protocol": "anthropic", "keyRef": "env:OPENROUTER" },
                { "id": "b", "protocol": "responses", "baseUrl": "https://api.openai.com/v1", "keyRef": "credman:openai" },
                { "id": "c", "protocol": "chat", "baseUrl": "http://localhost:11434/v1" },
                { "id": "d", "protocol": "chat", "baseUrl": "https://example.invalid/v1", "keyRef": "env:KM_SPARE" }
              ],
              "tiers": { "standard": { "connection": "a", "model": "m" } }
            }
            """).Value;

        Assert.Equal(["OPENROUTER", "KM_SPARE"], KeyResolver.EnvVariables(config));
    }

    [Fact]
    public void Resolve_MissingEnvVar_IsTypedAndNamesTheVariable()
    {
        using var box = new CliSandbox();

        Assert.Equal(new BindingError("key_env_missing", "KM_NOPE"), new KeyResolver(box.Host()).Resolve("env:KM_NOPE").Error);
    }

    [Fact]
    public void Resolve_CredmanOffWindows_IsCredmanUnsupported()
    {
        using var box = new CliSandbox();

        Assert.Equal(new BindingError("credman_unsupported", "Kodemancer.Claude"), new KeyResolver(box.Host()).Resolve("credman:Kodemancer.Claude").Error);
    }

    [Fact]
    public void Resolve_CredmanOnWindows_ReadsThroughTheCredentialReader()
    {
        using var box = new CliSandbox();
        var host = box.Host(windows: true);
        host = new CliHost
        {
            Out = host.Out, Err = host.Err, Input = host.Input, GetEnv = host.GetEnv, IsWindows = true,
            ReadCredential = name => name == "Kodemancer.Claude" ? CliSandbox.FakeKey : null,
        };
        var keys = new KeyResolver(host);

        Assert.Equal(CliSandbox.FakeKey, keys.Resolve("credman:Kodemancer.Claude").Value.Reveal());
        Assert.Equal("credman_missing", keys.Resolve("credman:Other").Error.Code);
    }

    [Fact]
    public void ReadGeneric_OffWindows_ReturnsNull()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Null(CredentialManager.ReadGeneric("Kodemancer.Test." + Guid.NewGuid().ToString("N"))); // no such credential
            return;
        }
        Assert.Null(CredentialManager.ReadGeneric("anything"));
    }

    [Fact]
    public async Task ConfigCheck_KeysPresent_ReportsAvailabilityWithoutPrintingAnyKey()
    {
        using var box = new CliSandbox();
        box.WriteConfig(CliSandbox.AnthropicConfig);
        box.Env["KM_TEST_ANTHROPIC"] = CliSandbox.FakeKey;
        box.Env["KM_TEST_OPENAI"] = CliSandbox.FakeKey + "o";

        var code = await CliApp.RunAsync(["config", "check"], box.Host(), CancellationToken.None);

        var all = box.Out.ToString() + box.Err.ToString();
        Assert.Equal(0, code);
        Assert.DoesNotContain(CliSandbox.FakeKey, all, StringComparison.Ordinal);
        Assert.Contains("key available (env:KM_TEST_ANTHROPIC)", all, StringComparison.Ordinal);
        Assert.Contains("standard: claude/claude-sonnet-4-5, lab anthropic", all, StringComparison.Ordinal);
        Assert.Contains("reviewer (executor standard, different lab required): fast openai/gpt-5-mini", all, StringComparison.Ordinal);
        Assert.Contains("config OK", all, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConfigCheck_MissingKey_ExitsTwoAndNamesTheVariable()
    {
        using var box = new CliSandbox();
        box.WriteConfig(CliSandbox.AnthropicConfig);
        box.Env["KM_TEST_ANTHROPIC"] = CliSandbox.FakeKey;

        var code = await CliApp.RunAsync(["config", "check"], box.Host(), CancellationToken.None);

        Assert.Equal(ExitCodes.Usage, code);
        Assert.Contains("environment variable KM_TEST_OPENAI is not set", box.Out.ToString(), StringComparison.Ordinal);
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
