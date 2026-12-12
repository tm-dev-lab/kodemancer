using System.Text.Json;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Catalog;

/// <summary>Why a catalog could not be loaded at all (single entries are skipped instead).</summary>
public sealed record CatalogError(string Code);

/// <summary>
/// M3-27: where a loaded catalog came from: the local copy fetched from models.dev (with its URL and fetch time) or the
/// embedded snapshot (no fetch time). Data only; the fetching lives in Hosting.
/// </summary>
public sealed record CatalogProvenance(string Kind, string? SourceUrl, DateTimeOffset? FetchedAt)
{
    public const string LocalCopy = "local_copy";
    public const string Snapshot = "snapshot";

    public static CatalogProvenance EmbeddedSnapshot { get; } = new(Snapshot, null, null);

    /// <summary>A short label for receipts and the CLI: <c>models.dev (url)</c> or <c>embedded snapshot</c>.</summary>
    public string Label => Kind == LocalCopy ? $"models.dev ({SourceUrl})" : "embedded snapshot";
}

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

    /// <summary>M3-27: where this catalog came from; the embedded snapshot unless set by <see cref="WithProvenance"/>.</summary>
    public CatalogProvenance Provenance { get; private init; } = CatalogProvenance.EmbeddedSnapshot;

    public ModelCatalog WithProvenance(CatalogProvenance provenance) =>
        new(Models, Skipped, Source)
        {
            Provenance = provenance ?? throw new ArgumentNullException(nameof(provenance)),
            _fallback = _fallback,
            FallbackSource = FallbackSource,
        };

    /// <summary>The JSON options of every reader and writer of a catalog document, so they agree (trailing commas allowed).</summary>
    public static JsonDocumentOptions DocumentOptions { get; } = new() { AllowTrailingCommas = true };

    /// <summary>True when a document's <c>_source</c> note says its data is unverified (the hand-written snapshot).</summary>
    public static bool IsUnverifiedSource(string? source) =>
        source is { } s && s.Contains("unverified", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// M3-27 review F-03: the <c>_source</c> of the snapshot <see cref="WithFallback"/> took its fallback entries from, so a
    /// fallback entry still says when its prices are unverified even though the catalog's own <see cref="Source"/> is live.
    /// </summary>
    public string? FallbackSource { get; private init; }

    /// <summary>True when the limits and prices of <paramref name="model"/> come from an unverified source.</summary>
    public bool IsUnverified(CatalogModel model) => model is not null && IsUnverifiedSource(IsFallback(model) ? FallbackSource : Source);

    /// <summary>
    /// M3-27: completes a live catalog with the embedded snapshot. The live models.dev document lists no <c>lab</c>, so an
    /// entry without one takes the lab the snapshot lists for the same provider and id (nothing else is guessed: unknown
    /// stays null and fails closed). A snapshot entry the live document no longer lists (a retired id such as
    /// <c>claude-sonnet-4-5</c>) is kept as a fallback, so a working config keeps its limits, prices and lab; its prices
    /// come from the snapshot, which <see cref="IsFallback"/> tells.
    /// </summary>
    public ModelCatalog WithFallback(ModelCatalog snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var models = Models.Select(m => m.Lab is null && snapshot.Find(m.Provider, m.Id)?.Lab is { } lab ? m with { Lab = lab } : m).ToList();
        var fallback = snapshot.Models.Where(m => Find(m.Provider, m.Id) is null).ToList();
        return new ModelCatalog([.. models, .. fallback], Skipped, Source)
        {
            Provenance = Provenance,
            _fallback = fallback.Select(m => (m.Provider, m.Id)).ToHashSet(),
            FallbackSource = snapshot.Source,
        };
    }

    private HashSet<(string Provider, string Id)> _fallback = [];

    /// <summary>True when <paramref name="model"/> came from the snapshot fallback, not from the catalog's own source.</summary>
    public bool IsFallback(CatalogModel model) => model is not null && _fallback.Contains((model.Provider, model.Id));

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
            doc = JsonDocument.Parse(json ?? string.Empty, DocumentOptions);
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
            Name = DisplayName(CatalogFields.String(m, "name")), // M3-22d: display only; a bad one is dropped, never an error
        };
    }

    /// <summary>M3-22d: a display name is kept only as one short line of text (it comes from the network, PRV-070).</summary>
    internal static string? DisplayName(string? name) =>
        name?.Trim() is { Length: > 0 and <= 80 } n && !n.Any(char.IsControl) ? n : null;

    /// <summary>M3-22d: the display name of a model id on any provider that names it; null when none does.</summary>
    public string? NameOf(string id) => Models.FirstOrDefault(m => m.Id == id && m.Name is not null)?.Name;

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
