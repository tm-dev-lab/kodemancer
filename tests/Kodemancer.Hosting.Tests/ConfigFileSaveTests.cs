using System.Text.Json.Nodes;
using Kodemancer.Core.Binding;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Models;

namespace Kodemancer.Hosting.Tests;

/// <summary>M3-02: the config's atomic save keeps every field it does not know and never writes a key (M1-19).</summary>
public class ConfigFileSaveTests
{
    private const string WithExtras =
        """
        {
          // a comment, skipped like the loader skips it
          "theme": "dark",
          "connections": [
            { "id": "claude", "protocol": "anthropic", "note": "work account" },
            { "id": "local", "protocol": "chat", "baseUrl": "http://localhost:11434/v1", "keyRef": "none", "lab": "qwen" },
            { "id": "other", "protocol": "responses", "baseUrl": "https://api.openai.com/v1", "keyRef": "credman:Mine", "thinking": "budget" },
          ],
          "tiers": {
            "Standard": { "connection": "claude", "model": "claude-sonnet-4-5", "pinned": true },
            "fast": { "connection": "local", "model": "qwen2.5-coder:32b", "effort": "low" }
          },
          "review": { "tier": "fast", "requireDifferentLab": true, "comment": "kept" }
        }
        """;

    private static ModelConfig Parse(string json) => ModelConfigLoader.Parse(json).Value;

    private static string Hash(string path) => AtomicFile.Read(path).Value.Hash!;

    /// <summary>Field by field: <see cref="ModelConfig.Tiers"/> is a dictionary, which the record compares by reference.</summary>
    private static void Same(ModelConfig expected, ModelConfig actual)
    {
        Assert.Equal(expected.Connections, actual.Connections);
        Assert.Equal(expected.Tiers, actual.Tiers);
        Assert.Equal(expected.Review, actual.Review);
    }

    [Fact]
    public void Save_Unchanged_RoundTripsAndKeepsUnknownFields()
    {
        using var box = new HostingSandbox();
        var path = box.WriteConfig(WithExtras);
        var config = Parse(WithExtras);

        var saved = ConfigFile.Save(path, config, Hash(path));

        Assert.True(saved.IsSuccess, saved.IsSuccess ? null : saved.Error.ToString());
        var text = File.ReadAllText(path);
        Same(config, Parse(text));
        var root = JsonNode.Parse(text)!.AsObject();
        Assert.Equal("dark", (string?)root["theme"]);
        Assert.Equal("work account", (string?)root["connections"]![0]!["note"]);
        Assert.True((bool)root["tiers"]!["standard"]!["pinned"]!);
        Assert.Equal("kept", (string?)root["review"]!["comment"]);
        Assert.Equal(saved.Value, Hash(path));
    }

    [Fact]
    public void Save_KeyRefs_KeepNoneDefaultAndExplicit_M119()
    {
        using var box = new HostingSandbox();
        var path = box.WriteConfig(WithExtras);

        ConfigFile.Save(path, Parse(WithExtras), Hash(path));

        var connections = JsonNode.Parse(File.ReadAllText(path))!["connections"]!.AsArray();
        Assert.Null(connections[0]!["keyRef"]); // absent: the default credman:Kodemancer/claude
        Assert.Equal("none", (string?)connections[1]!["keyRef"]);
        Assert.Equal("credman:Mine", (string?)connections[2]!["keyRef"]);
        Assert.Equal("alibaba", (string?)connections[1]!["lab"]);
    }

    [Fact]
    public void Save_EditedConfig_ChangesOnlyTheKnownFields()
    {
        using var box = new HostingSandbox();
        var path = box.WriteConfig(WithExtras);
        var config = Parse(WithExtras);
        var edited = config with
        {
            Connections = new([.. config.Connections.Where(c => c.Id != "other")]),
            Tiers = new Dictionary<Tier, TierBinding>(config.Tiers) { [Tier.Deep] = new("claude", "claude-opus-4-5", Effort.High) },
        };

        Assert.True(ConfigFile.Save(path, edited, Hash(path)).IsSuccess);

        var text = File.ReadAllText(path);
        Same(edited, Parse(text));
        Assert.Equal("dark", (string?)JsonNode.Parse(text)!["theme"]);
        Assert.DoesNotContain("credman:Mine", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Save_FileChangedSinceRead_IsRefusedAndLeavesNoTempFile()
    {
        using var box = new HostingSandbox();
        var path = box.WriteConfig(WithExtras);
        var stale = Hash(path);
        File.AppendAllText(path, "\n");

        var saved = ConfigFile.Save(path, Parse(WithExtras), stale);

        Assert.Equal(new BindingError("config_changed", path), saved.Error);
        Assert.Equal(WithExtras + "\n", File.ReadAllText(path));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!));
    }

    [Fact]
    public void Save_NewFile_NeedsNoHashAndParses()
    {
        using var box = new HostingSandbox();
        var config = Parse(HostingSandbox.AnthropicConfig);

        var saved = ConfigFile.Save(box.ConfigPath, config, expectedHash: null);

        Assert.True(saved.IsSuccess);
        Same(config, ConfigFile.Load(box.Context(), null, box.Repo).Value.Config);
    }

    [Fact]
    public void Save_WithTheHashLoadReturned_SucceedsOverAByteOrderMark()
    {
        using var box = new HostingSandbox();
        File.WriteAllBytes(box.WriteConfig(""), [0xEF, 0xBB, 0xBF, .. System.Text.Encoding.UTF8.GetBytes(WithExtras)]);
        var loaded = ConfigFile.Load(box.Context(), null, box.Repo).Value;

        var saved = ConfigFile.Save(loaded.Path, loaded.Config, loaded.Hash);

        Assert.True(saved.IsSuccess, saved.IsSuccess ? null : saved.Error.ToString());
        Same(loaded.Config, ConfigFile.Load(box.Context(), null, box.Repo).Value.Config);
        Assert.Equal((byte)'{', File.ReadAllBytes(loaded.Path)[0]);
    }

    [Fact]
    public void Save_RootNotAnObject_IsRefusedAndNotOverwritten()
    {
        using var box = new HostingSandbox();
        var path = box.WriteConfig("[1, 2]");

        var saved = ConfigFile.Save(path, Parse(HostingSandbox.AnthropicConfig), Hash(path));

        Assert.Equal(new BindingError("root_not_object", path), saved.Error);
        Assert.Equal("[1, 2]", File.ReadAllText(path));
    }

    [Fact]
    public void Save_UnreadableJson_IsRefusedAndNotOverwritten()
    {
        using var box = new HostingSandbox();
        var path = box.WriteConfig("{ not json");

        var saved = ConfigFile.Save(path, Parse(HostingSandbox.AnthropicConfig), Hash(path));

        Assert.Equal("invalid_json", saved.Error.Code);
        Assert.Equal("{ not json", File.ReadAllText(path));
    }

    private static ModelConfig WithKeyRef(ModelConfig config, string id, string? keyRef) => config with
    {
        Connections = new([.. config.Connections.Select(c => c.Id == id ? c with { KeyRef = keyRef } : c)]),
    };

    /// <summary>The save was refused before anything was written: same bytes, no temp file left.</summary>
    private static void Untouched(string path, byte[] before)
    {
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!));
    }

    [Fact]
    public void Save_KeyLikeKeyRef_IsRefusedAndNeverWrittenOrEchoed_M119()
    {
        using var box = new HostingSandbox();
        var path = box.WriteConfig(WithExtras);
        var before = File.ReadAllBytes(path);
        var key = "sk-" + "test" + Guid.NewGuid().ToString("N");

        var saved = ConfigFile.Save(path, WithKeyRef(Parse(WithExtras), "other", key), Hash(path));

        Assert.Equal(new BindingError("invalid_key_ref", "other"), saved.Error);
        Assert.DoesNotContain(key, saved.Error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(key, File.ReadAllText(path), StringComparison.Ordinal);
        Untouched(path, before);
    }

    [Fact]
    public void Save_KeyLikeKeyRefOnNewFile_CreatesNoFile_M119()
    {
        using var box = new HostingSandbox();
        var config = WithKeyRef(Parse(HostingSandbox.AnthropicConfig), "claude", "sk-" + "test" + "abcdef");

        var saved = ConfigFile.Save(box.ConfigPath, config, expectedHash: null);

        Assert.Equal("invalid_key_ref", saved.Error.Code);
        Assert.False(File.Exists(box.ConfigPath));
    }

    [Fact]
    public void Save_EnvKeyRef_IsRefused_M119()
    {
        using var box = new HostingSandbox();
        var path = box.WriteConfig(WithExtras);
        var before = File.ReadAllBytes(path);

        var saved = ConfigFile.Save(path, WithKeyRef(Parse(WithExtras), "claude", "env:OPENAI_API_KEY"), Hash(path));

        Assert.Equal(new BindingError("key_env_removed", "claude"), saved.Error);
        Assert.DoesNotContain("OPENAI_API_KEY", saved.Error.ToString(), StringComparison.Ordinal);
        Untouched(path, before);
    }

    [Fact]
    public void Save_TierOnUnknownConnection_IsRefused()
    {
        using var box = new HostingSandbox();
        var path = box.WriteConfig(WithExtras);
        var before = File.ReadAllBytes(path);
        var config = Parse(WithExtras);
        var edited = config with
        {
            Tiers = new Dictionary<Tier, TierBinding>(config.Tiers) { [Tier.Deep] = new("missing", "some-model", null) },
        };

        var saved = ConfigFile.Save(path, edited, Hash(path));

        Assert.Equal("tier_unknown_connection", saved.Error.Code);
        Untouched(path, before);
    }

    [Fact]
    public void Save_DuplicateConnectionId_IsRefused()
    {
        using var box = new HostingSandbox();
        var path = box.WriteConfig(WithExtras);
        var before = File.ReadAllBytes(path);
        var config = Parse(WithExtras);
        var edited = config with { Connections = new([.. config.Connections, config.Connections[0]]) };

        var saved = ConfigFile.Save(path, edited, Hash(path));

        Assert.Equal(new BindingError("duplicate_connection", "claude"), saved.Error);
        Untouched(path, before);
    }

    [Fact]
    public void Save_LiteralNoneKeyRef_IsRefusedAsLossy()
    {
        using var box = new HostingSandbox();
        var path = box.WriteConfig(WithExtras);
        var before = File.ReadAllBytes(path);

        // "none" in the file means a keyless connection, so it would read back as null, not as given.
        var saved = ConfigFile.Save(path, WithKeyRef(Parse(WithExtras), "claude", "none"), Hash(path));

        Assert.Equal(new BindingError("config_lossy", path), saved.Error);
        Untouched(path, before);
    }

    [Theory]
    [InlineData("""{ "theme": "dark", "theme": "light", "connections": [], "tiers": {} }""")]
    [InlineData("""{ "connections": [ { "id": "claude", "protocol": "anthropic", "note": "a", "note": "b" } ], "tiers": {} }""")]
    [InlineData("""{ "connections": [], "tiers": { "standard": { "connection": "claude", "model": "m", "model": "n" } } }""")]
    [InlineData("""{ "connections": [], "tiers": {}, "review": { "tier": "fast", "tier": "deep" } }""")]
    public void Save_DuplicatePropertyInFile_IsACodedErrorAndNotOverwritten(string existing)
    {
        using var box = new HostingSandbox();
        var path = box.WriteConfig(existing);
        var before = File.ReadAllBytes(path);

        var saved = ConfigFile.Save(path, Parse(HostingSandbox.AnthropicConfig), Hash(path));

        Assert.Equal(new BindingError("duplicate_property", path), saved.Error);
        Untouched(path, before);
    }
}
