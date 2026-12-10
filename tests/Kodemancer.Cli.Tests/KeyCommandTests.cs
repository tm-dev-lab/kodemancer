using Kodemancer.Core.Binding;

namespace Kodemancer.Cli.Tests;

/// <summary>M1-19: <c>kodemancer key set|list|remove</c> against the fake Credential Manager.</summary>
public sealed class KeyCommandTests
{
    private static CliSandbox Box()
    {
        var box = new CliSandbox();
        box.WriteConfig(CliSandbox.AnthropicConfig);
        return box;
    }

    private static string All(CliSandbox box) => box.Out.ToString() + box.Err.ToString();

    [Fact]
    public async Task KeySet_Interactive_ReadsHiddenTrimsStoresAndNeverPrintsTheKey()
    {
        using var box = Box();
        var input = new ScriptedInput(true, "  " + CliSandbox.FakeKey + "  ");

        var code = await CliApp.RunAsync(["key", "set", "claude"], box.Host(input), CancellationToken.None);

        Assert.Equal(ExitCodes.Done, code);
        Assert.Equal(1, input.SecretReads);
        Assert.Equal(0, input.Reads);
        Assert.Equal(CliSandbox.FakeKey, box.Keys.Items["Kodemancer/claude"]);
        Assert.Contains("key stored for connection claude (Kodemancer/claude)", box.Out.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(CliSandbox.FakeKey, All(box), StringComparison.Ordinal);
        Assert.DoesNotContain(CliSandbox.FakeKey, Kodemancer.Core.Permissions.SecretRedactor.Redact("log: " + CliSandbox.FakeKey), StringComparison.Ordinal);
    }

    [Fact]
    public async Task KeySet_RedirectedStdin_ReadsOneLine()
    {
        using var box = Box();
        var input = new ScriptedInput(false, CliSandbox.FakeKey + "o", "ignored");

        var code = await CliApp.RunAsync(["key", "set", "openai"], box.Host(input), CancellationToken.None);

        Assert.Equal(ExitCodes.Done, code);
        Assert.Equal(CliSandbox.FakeKey + "o", box.Keys.Items["Kodemancer/openai"]);
        Assert.DoesNotContain(CliSandbox.FakeKey, All(box), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("   ")]
    [InlineData("")]
    public async Task KeySet_EmptyKey_IsRefusedAndStoresNothing(string typed)
    {
        using var box = Box();

        var code = await CliApp.RunAsync(["key", "set", "claude"], box.Host(new ScriptedInput(true, typed)), CancellationToken.None);

        Assert.Equal(ExitCodes.Usage, code);
        Assert.Empty(box.Keys.Items);
        Assert.Contains("error: key_empty: the key is empty", box.Err.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task KeySet_UnexpectedShapeForAKnownLab_WarnsStoresAndNeverEchoes_M325()
    {
        using var box = Box();
        var odd = "sk-" + "test" + Guid.NewGuid().ToString("N")[..8];

        var code = await CliApp.RunAsync(["key", "set", "claude"], box.Host(new ScriptedInput(false, odd)), CancellationToken.None);

        Assert.Equal(ExitCodes.Done, code);
        Assert.Equal(odd, box.Keys.Items["Kodemancer/claude"]);
        Assert.Contains("warning: key_shape_unexpected", box.Err.ToString(), StringComparison.Ordinal);
        Assert.Contains("\"sk-ant-\"", box.Err.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(odd, All(box), StringComparison.Ordinal);
    }

    [Fact]
    public async Task KeySet_ExpectedShape_NoWarning_M325()
    {
        using var box = Box();

        var code = await CliApp.RunAsync(["key", "set", "claude"], box.Host(new ScriptedInput(false, CliSandbox.FakeKey)), CancellationToken.None);

        Assert.Equal(ExitCodes.Done, code);
        Assert.DoesNotContain("warning", box.Err.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task KeySet_UnknownConnection_ExitsTwo()
    {
        using var box = Box();
        var input = new ScriptedInput(true, CliSandbox.FakeKey);

        var code = await CliApp.RunAsync(["key", "set", "nope"], box.Host(input), CancellationToken.None);

        Assert.Equal(ExitCodes.Usage, code);
        Assert.Equal(0, input.SecretReads);
        Assert.Empty(box.Keys.Items);
        Assert.Contains("no connection `nope`", box.Err.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task KeySet_ExplicitForeignTarget_IsRefused()
    {
        using var box = new CliSandbox();
        box.WriteConfig(CliSandbox.AnthropicConfig.Replace("\"protocol\": \"anthropic\"", "\"protocol\": \"anthropic\", \"keyRef\": \"credman:Mine.Claude\"", StringComparison.Ordinal));

        var code = await CliApp.RunAsync(["key", "set", "claude"], box.Host(new ScriptedInput(true, CliSandbox.FakeKey)), CancellationToken.None);

        Assert.Equal(ExitCodes.Usage, code);
        Assert.Empty(box.Keys.Items);
        Assert.Contains("Mine.Claude", box.Err.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task KeySet_NoCredentialStore_IsUnsupported()
    {
        using var box = Box();

        var code = await CliApp.RunAsync(["key", "set", "claude"], box.Host(new ScriptedInput(true, CliSandbox.FakeKey), noCredentialStore: true), CancellationToken.None);

        Assert.Equal(ExitCodes.Usage, code);
        Assert.Contains("credman_unsupported", box.Err.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task KeyList_ShowsTargetAndStateNeverValues()
    {
        using var box = Box();
        box.SetKey("claude", CliSandbox.FakeKey);

        var code = await CliApp.RunAsync(["key", "list"], box.Host(), CancellationToken.None);

        Assert.Equal(ExitCodes.Done, code);
        Assert.Contains("claude  Kodemancer/claude  set", box.Out.ToString(), StringComparison.Ordinal);
        Assert.Contains("openai  Kodemancer/openai  missing", box.Out.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(CliSandbox.FakeKey, All(box), StringComparison.Ordinal);
    }

    [Fact]
    public async Task KeyRemove_RemovedThenNotSet()
    {
        using var box = Box();
        box.SetKey("claude", CliSandbox.FakeKey);

        Assert.Equal(ExitCodes.Done, await CliApp.RunAsync(["key", "remove", "claude"], box.Host(), CancellationToken.None));
        Assert.Equal(ExitCodes.Done, await CliApp.RunAsync(["key", "remove", "claude"], box.Host(), CancellationToken.None));

        Assert.Empty(box.Keys.Items);
        Assert.Contains("removed: claude", box.Out.ToString(), StringComparison.Ordinal);
        Assert.Contains("not set: claude", box.Out.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Claude Opus")]
    [InlineData("openrouter:claude")]
    public async Task KeySetListRemove_IdOutsideKeyRefCharset_UseTheDefaultTargetAndResolve_M119(string id)
    {
        using var box = new CliSandbox();
        box.WriteConfig($$$"""{"connections":[{"id":"{{{id}}}","protocol":"anthropic"}],"tiers":{}}""");
        var target = "Kodemancer/" + id;

        Assert.Equal(ExitCodes.Done, await CliApp.RunAsync(["key", "set", id], box.Host(new ScriptedInput(false, CliSandbox.FakeKey)), CancellationToken.None));
        Assert.Equal(CliSandbox.FakeKey, box.Keys.Items[target]);
        var keyRef = ModelConfigLoader.Parse(File.ReadAllText(box.ConfigPath)).Value.Connections[0].KeyRef!;
        Assert.Equal(CliSandbox.FakeKey, new KeyResolver(box.Host().Context).Resolve(keyRef, id).Value.Reveal());
        Assert.Equal(ExitCodes.Done, await CliApp.RunAsync(["key", "list"], box.Host(), CancellationToken.None));
        Assert.Contains($"{id}  {target}  set", box.Out.ToString(), StringComparison.Ordinal);
        Assert.Equal(ExitCodes.Done, await CliApp.RunAsync(["key", "remove", id], box.Host(), CancellationToken.None));
        Assert.Empty(box.Keys.Items);
        Assert.DoesNotContain(CliSandbox.FakeKey, All(box), StringComparison.Ordinal);
    }

    [Fact]
    public async Task KeyList_IdWithControlCharacter_IsInvalidConnectionIdNotKeyRef_M119()
    {
        using var box = new CliSandbox();
        box.WriteConfig("""{"connections":[{"id":"bad\u0001id","protocol":"anthropic"}],"tiers":{}}""");

        Assert.Equal(ExitCodes.Usage, await CliApp.RunAsync(["key", "list"], box.Host(), CancellationToken.None));

        Assert.Contains("invalid_connection_id", box.Err.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("invalid_key_ref", box.Err.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("\u0001", box.Err.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("key")]
    [InlineData("key", "set")]
    [InlineData("key", "frob")]
    [InlineData("key", "remove", "a", "b")]
    public async Task Key_BadUsage_ExitsTwo(params string[] args)
    {
        using var box = Box();

        Assert.Equal(ExitCodes.Usage, await CliApp.RunAsync(args, box.Host(), CancellationToken.None));
    }

    [Fact]
    public async Task Help_DocumentsKeyCommands()
    {
        using var box = new CliSandbox();

        await CliApp.RunAsync(["--help"], box.Host(), CancellationToken.None);

        Assert.Contains("kodemancer key set <connection>", box.Out.ToString(), StringComparison.Ordinal);
    }

    /// <summary>The real Credential Manager: write, read, list and delete a throwaway target (Windows CI only).</summary>
    [Fact]
    public async Task WindowsCredentialStore_RealRoundTrip()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // Credential Manager exists only on Windows; windows-latest CI runs this
        }
        var connection = "test-" + Guid.NewGuid().ToString("N");
        var target = "Kodemancer/" + connection;
        var key = "sk-" + "test-" + Guid.NewGuid().ToString("N");
        var store = new WindowsCredentialStore();
        using var box = new CliSandbox();
        // The real host is IsWindows, so the default config dir is %APPDATA%, which the sandbox env lacks
        // (config_location_unknown, exit 2): pass the file explicitly.
        var config = box.WriteConfig("""{"connections":[{"id":"CONN","protocol":"anthropic"}],"tiers":{}}""".Replace("CONN", connection, StringComparison.Ordinal));
        var host = new CliHost
        {
            Out = box.Out, Err = box.Err, Input = new ScriptedInput(false, key), GetEnv = n => box.Env.GetValueOrDefault(n),
            Credentials = store, CurrentDirectory = box.Root,
        };
        try
        {
            Assert.True(ExitCodes.Done == await CliApp.RunAsync(["key", "set", connection, "--config", config], host, CancellationToken.None), box.Err.ToString());
            Assert.Equal(key, store.Read(target));
            Assert.Equal(key, new KeyResolver(host.Context).Resolve("credman:" + target, connection).Value.Reveal());
            Assert.True(ExitCodes.Done == await CliApp.RunAsync(["key", "list", "--config", config], host, CancellationToken.None), box.Err.ToString());
            Assert.Contains($"{connection}  {target}  set", box.Out.ToString(), StringComparison.Ordinal);
            Assert.True(ExitCodes.Done == await CliApp.RunAsync(["key", "remove", connection, "--config", config], host, CancellationToken.None), box.Err.ToString());
            Assert.Null(store.Read(target));
            Assert.False(store.Delete(target));
            Assert.DoesNotContain(key, All(box), StringComparison.Ordinal);
        }
        finally
        {
            store.Delete(target);
        }
    }
}
