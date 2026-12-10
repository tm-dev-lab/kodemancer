using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kodemancer.Core.Binding;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Anthropic;

namespace Kodemancer.Hosting;

public static partial class ConfigFile
{
    private static readonly JsonDocumentOptions ReadOptions = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    /// <summary>
    /// M3-02: writes <paramref name="config"/> to <paramref name="path"/> atomically (temp file and replace) when the file
    /// still has <paramref name="expectedHash"/> (the hash <see cref="Load"/> returned; null: the file must not exist yet),
    /// and returns the new hash. A byte order mark is read like <see cref="Load"/> reads it and not written back. The file's
    /// JSON tree is edited in place: the fields the loader knows come from <paramref name="config"/>, every other field
    /// (at the root, in a connection, a tier or the review) is kept. Comments are not kept.
    /// The produced text is parsed back with <see cref="ModelConfigLoader.Parse"/> before anything is written: a config
    /// the loader would refuse (a keyRef that is not a valid <c>credman:</c> reference, so never a raw key, an <c>env:</c>
    /// reference, a duplicate connection, a tier on an unknown connection) gets the loader's code, and one that would not
    /// read back as given is <c>config_lossy</c>; either way the file is left untouched (M1-19). Errors name a path, a
    /// connection or a tier, never a keyRef value.
    /// </summary>
    public static Result<string, BindingError> Save(string path, ModelConfig config, string? expectedHash)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(config);
        var read = AtomicFile.Read(path);
        if (!read.TryGetValue(out var snapshot))
        {
            return new BindingError("config_unreadable", path);
        }
        var text = Render(path, snapshot.Exists ? Decode(snapshot.Bytes) : null, config);
        if (!text.TryGetValue(out var json))
        {
            return text.Error;
        }
        var check = ModelConfigLoader.Parse(json);
        if (!check.TryGetValue(out var reread))
        {
            return check.Error; // the loader's code; its subject is a connection id or a tier name, never a keyRef
        }
        if (!SameModel(config, reread))
        {
            return new BindingError("config_lossy", path);
        }
        var written = AtomicFile.Write(path, Encoding.UTF8.GetBytes(json), expectedHash);
        return written.TryGetValue(out var hash) ? hash
            : new BindingError(written.Error.Code == DeliveryCodes.ExternalEdit ? "config_changed" : "config_write_failed", path);
    }

    /// <summary>The existing file's tree (or an empty one) with the known fields taken from <paramref name="config"/>.</summary>
    private static Result<string, BindingError> Render(string path, string? existing, ModelConfig config)
    {
        try
        {
            var parsed = existing is null ? new JsonObject() : JsonNode.Parse(existing, documentOptions: ReadOptions);
            if (parsed is not JsonObject root)
            {
                return new BindingError("root_not_object", path);
            }
            root["connections"] = Connections(root["connections"] as JsonArray, config);
            root["tiers"] = Tiers(root["tiers"] as JsonObject, config);
            root["review"] = Review(root["review"] as JsonObject ?? [], config.Review);
            return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";
        }
        catch (JsonException)
        {
            return new BindingError("invalid_json", path); // never overwrite a file we cannot read back
        }
        catch (ArgumentException)
        {
            // JsonObject refuses a repeated property name when it first reads an object; the loader keeps the last one,
            // but an in-place edit cannot tell which copy the user meant.
            return new BindingError("duplicate_property", path);
        }
    }

    /// <summary>Field by field: <see cref="ModelConfig.Tiers"/> is a dictionary, which the record compares by reference.</summary>
    private static bool SameModel(ModelConfig expected, ModelConfig actual) =>
        expected.Connections.Equals(actual.Connections)
        && expected.Review.Equals(actual.Review)
        && expected.Tiers.Count == actual.Tiers.Count
        && expected.Tiers.All(t => actual.Tiers.TryGetValue(t.Key, out var other) && t.Value.Equals(other));

    private static JsonArray Connections(JsonArray? old, ModelConfig config)
    {
        var array = new JsonArray();
        foreach (var c in config.Connections)
        {
            var node = old?.OfType<JsonObject>().FirstOrDefault(o => Text(o, "id") == c.Id);
            old?.Remove(node);
            node ??= [];
            node["id"] = c.Id;
            Set(node, "protocol", ProtocolName(c.Protocol)); // an undefined value drops the field: the check says unknown_protocol
            Set(node, "baseUrl", c.BaseUrl);
            Set(node, "catalogProvider", c.CatalogProvider);
            Set(node, "lab", c.Lab);
            // Absent keyRef means the default target and "none" a keyless connection (the loader's rules, M1-19).
            Set(node, "keyRef", c.KeyRef is null ? "none" : c.KeyRef == ModelConfigLoader.DefaultKeyRef(c.Id) ? null : c.KeyRef);
            Set(node, "thinking", c.Thinking == AnthropicThinkingStyle.Adaptive && !node.ContainsKey("thinking") ? null : Lower(c.Thinking));
            array.Add(node);
        }
        return array;
    }

    private static JsonObject Tiers(JsonObject? old, ModelConfig config)
    {
        var tiers = new JsonObject();
        foreach (var (tier, binding) in config.Tiers.OrderBy(t => t.Key))
        {
            var name = Lower(tier);
            var key = old?.Select(p => p.Key).FirstOrDefault(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase));
            JsonObject? node = null;
            if (key is not null && old!.Remove(key, out var existing))
            {
                node = existing as JsonObject;
            }
            node ??= [];
            node["connection"] = binding.Connection;
            node["model"] = binding.Model;
            Set(node, "effort", binding.Effort is { } effort ? Lower(effort) : null);
            tiers[name] = node;
        }
        return tiers;
    }

    private static JsonObject Review(JsonObject node, ReviewBinding review)
    {
        node["tier"] = Lower(review.Tier);
        node["requireDifferentLab"] = review.RequireDifferentLab;
        node["fallbacks"] = new JsonArray([.. review.Fallbacks.Select(t => (JsonNode)Lower(t))]);
        return node;
    }

    private static void Set(JsonObject node, string name, string? value)
    {
        if (value is null)
        {
            node.Remove(name);
        }
        else
        {
            node[name] = value;
        }
    }

    private static string? Text(JsonObject node, string name) =>
        node[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static string Lower<T>(T value) where T : struct, Enum => value.ToString().ToLowerInvariant();

    private static string? ProtocolName(ProtocolFamily protocol) => protocol switch
    {
        ProtocolFamily.ChatCompletions => "chat",
        ProtocolFamily.OpenAIResponses => "responses",
        ProtocolFamily.AnthropicMessages => "anthropic",
        ProtocolFamily.Gemini => "gemini",
        _ => null,
    };
}
