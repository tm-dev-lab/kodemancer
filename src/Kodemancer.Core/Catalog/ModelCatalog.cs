using System.Text.Json;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Catalog;

/// <summary>Why a catalog could not be loaded at all (single entries are skipped instead).</summary>
public sealed record CatalogError(string Code);

/// <summary>An entry the loader left out, with a stable reason code (bad data or filtered).</summary>
public sealed record SkippedEntry(string Provider, string Id, string Reason);

/// <summary>
/// The model catalog: a models.dev-shaped snapshot (<c>{provider: {id, npm?, models: {id: {...}}}}</c>) filtered
/// to models an agent can drive: text output, tool calling, no media families (PRV-070's Gemini rule,
/// "not media families: image, voice, music, audio, transcription", applied to every provider), ids that
/// pass PRV-070 validation. Unknown fields are ignored and a bad entry is skipped with a reason, never an
/// exception; only an unreadable document fails the load. Top-level keys starting with <c>_</c> are metadata,
/// not providers: <c>_source</c> says where the data comes from (<see cref="Source"/>).
/// </summary>
public sealed class ModelCatalog
{
    private static readonly string[] MediaFamilies =
        ["image", "voice", "music", "audio", "transcri", "tts", "speech", "embedding", "whisper", "dall-e", "moderation", "realtime"];

    private readonly Dictionary<(string Provider, string Id), CatalogModel> _byKey;

    private ModelCatalog(IReadOnlyList<CatalogModel> models, IReadOnlyList<SkippedEntry> skipped, string? source)
    {
        Source = source;
        Models = models;
        Skipped = skipped;
        _byKey = new Dictionary<(string, string), CatalogModel>();
        foreach (var model in models)
        {
            _byKey.TryAdd((model.Provider, model.Id), model);
        }
    }

    /// <summary>
    /// The document's <c>_source</c> note (e.g. the embedded snapshot is hand-written and unverified), so a caller
    /// such as the CLI can warn; null when the document has none.
    /// </summary>
    public string? Source { get; }

    public IReadOnlyList<CatalogModel> Models { get; }

    public IReadOnlyList<SkippedEntry> Skipped { get; }

    public static ModelCatalog Empty { get; } = new([], [], null);

    public CatalogModel? Find(string provider, string id) => _byKey.GetValueOrDefault((provider, id));

    /// <summary>PRV-038/PRV-022: the known output limits of one provider's models, for an adapter's KnownMaxTokens.</summary>
    public IReadOnlyDictionary<string, int> MaxOutputTokens(string provider) =>
        Models.Where(m => m.Provider == provider && m.MaxOutputTokens is > 0)
            .GroupBy(m => m.Id, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().MaxOutputTokens!.Value, StringComparer.Ordinal);

    /// <summary>The committed snapshot embedded in the assembly (Decision Log M1-12).</summary>
    public static Result<ModelCatalog, CatalogError> LoadSnapshot()
    {
        using var stream = typeof(ModelCatalog).Assembly.GetManifestResourceStream("Kodemancer.Core.Catalog.models-snapshot.json");
        if (stream is null)
        {
            return new CatalogError("snapshot_missing");
        }
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }

    public static Result<ModelCatalog, CatalogError> Parse(string json)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json ?? string.Empty, new JsonDocumentOptions { AllowTrailingCommas = true });
        }
        catch (JsonException)
        {
            return new CatalogError("invalid_json");
        }
        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return new CatalogError("root_not_object");
            }
            var models = new List<CatalogModel>();
            var skipped = new List<SkippedEntry>();
            string? source = null;
            foreach (var provider in doc.RootElement.EnumerateObject())
            {
                if (provider.Name.StartsWith('_'))
                {
                    if (provider.Name == "_source" && provider.Value.ValueKind == JsonValueKind.String)
                    {
                        source = provider.Value.GetString();
                    }
                    continue;
                }
                ReadProvider(provider, models, skipped);
            }
            return new ModelCatalog(models, skipped, source);
        }
    }

    private static void ReadProvider(JsonProperty provider, List<CatalogModel> models, List<SkippedEntry> skipped)
    {
        var value = provider.Value;
        if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty("models", out var list) || list.ValueKind != JsonValueKind.Object)
        {
            skipped.Add(new SkippedEntry(provider.Name, string.Empty, "provider_without_models"));
            return;
        }
        var family = CatalogFields.Family(provider.Name, CatalogFields.String(value, "npm"));
        foreach (var entry in list.EnumerateObject())
        {
            var read = ReadModel(provider.Name, family, entry);
            if (read.TryGetValue(out var model))
            {
                models.Add(model);
            }
            else
            {
                skipped.Add(new SkippedEntry(provider.Name, entry.Name, read.Error));
            }
        }
    }

    private static Result<CatalogModel, string> ReadModel(string provider, ProtocolFamily family, JsonProperty entry)
    {
        var m = entry.Value;
        if (m.ValueKind != JsonValueKind.Object)
        {
            return "entry_not_object";
        }
        var id = CatalogFields.String(m, "id") ?? entry.Name;
        if (!CatalogFields.ValidId(id))
        {
            return "invalid_id"; // PRV-070: control chars, URLs or empty ids are rejected.
        }
        var limits = CatalogFields.Object(m, "limit");
        var context = CatalogFields.PositiveInt(limits, "context");
        var output = CatalogFields.PositiveInt(limits, "output");
        if (context.IsBad || output.IsBad)
        {
            return "invalid_limit";
        }
        var pricing = CatalogFields.Pricing(CatalogFields.Object(m, "cost"));
        if (pricing.IsBad)
        {
            return "invalid_cost";
        }
        if (IsMedia(id, m))
        {
            return "media_model";
        }
        var tools = CatalogFields.Bool(m, "tool_call");
        if (!tools)
        {
            return "no_tool_calls";
        }
        var images = CatalogFields.InputModalities(m).Contains("image", StringComparer.Ordinal) || CatalogFields.Bool(m, "attachment");
        var json = CatalogFields.Bool(m, "structured_output") || CatalogFields.Bool(m, "json");
        var capabilities = new ModelCapabilities(tools, CatalogFields.Bool(m, "reasoning"), images, json);
        return new CatalogModel(provider, id, family, context.Value, output.Value, pricing.Value, capabilities)
        {
            Lab = ModelLabs.Normalize(CatalogFields.String(m, "lab")), // unknown or missing: null (fails closed)
        };
    }

    // PRV-070: keep text models, drop media families by id or by output modalities without text.
    private static bool IsMedia(string id, JsonElement model)
    {
        var lower = id.ToLowerInvariant();
        if (MediaFamilies.Any(f => lower.Contains(f, StringComparison.Ordinal)))
        {
            return true;
        }
        var outputs = CatalogFields.OutputModalities(model);
        return outputs.Count > 0 && !outputs.Contains("text", StringComparer.Ordinal);
    }
}
