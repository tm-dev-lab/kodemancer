using Kodemancer.Core.Binding;

namespace Kodemancer.Cli.Tests;

public class ConfigTests
{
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
    public async Task ConfigCheck_TestKeys_ReportsOkAndRefusedPerConnectionWithoutAnyKey_M325()
    {
        using var box = new CliSandbox();
        box.WriteConfig(CliSandbox.AnthropicConfig);
        box.SetKey("claude", CliSandbox.FakeKey);
        box.SetKey("openai", "sk-" + "test");
        var asked = new List<string>();
        var fake = new Kodemancer.Testing.Fakes.FakeModelBackend((request, _) =>
        {
            asked.Add(request.Model);
            return request.Model == "gpt-5-mini"
                ? Kodemancer.Testing.Fakes.ScriptedTurn.FromError(new Kodemancer.Core.Models.ProviderError.HttpStatus(401))
                : Kodemancer.Testing.Fakes.ScriptedTurn.FromText("OK");
        });

        var code = await CliApp.RunAsync(["config", "check", "--test-keys"], box.Host(backend: () => fake), CancellationToken.None);

        var all = box.Out.ToString() + box.Err.ToString();
        Assert.Equal(ExitCodes.Usage, code);
        Assert.Equal(["claude-sonnet-4-5", "gpt-5-mini"], asked);
        Assert.Contains("claude (claude-sonnet-4-5): OK", all, StringComparison.Ordinal);
        Assert.Contains("openai (gpt-5-mini): KEY REFUSED (http_401)", all, StringComparison.Ordinal);
        Assert.Contains("config has problems", all, StringComparison.Ordinal);
        Assert.DoesNotContain(CliSandbox.FakeKey, all, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConfigCheck_TestKeysUnreachable_SaysUnreachable_M325()
    {
        using var box = new CliSandbox();
        box.WriteConfig(CliSandbox.AnthropicConfig);
        box.SetKey("claude", CliSandbox.FakeKey);
        box.SetKey("openai", "sk-" + "test");

        var code = await CliApp.RunAsync(["config", "check", "--test-keys"], box.Host(backend: () => new Kodemancer.Testing.Fakes.FakeModelBackend(
            [Kodemancer.Testing.Fakes.ScriptedTurn.FromError(new Kodemancer.Core.Models.ProviderError.ConnectFailed())])), CancellationToken.None);

        Assert.Equal(ExitCodes.Usage, code);
        Assert.Contains("claude (claude-sonnet-4-5): UNREACHABLE (connect_failed)", box.Out.ToString(), StringComparison.Ordinal);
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
