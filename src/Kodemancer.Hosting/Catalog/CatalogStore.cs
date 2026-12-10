using System.Globalization;
using System.Text.Json;
using Kodemancer.Core.Catalog;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Models;

namespace Kodemancer.Hosting.Catalog;

/// <summary>
/// M3-27: the catalog's local copy, <c>&lt;data folder&gt;/catalog.json</c>: the fetched models.dev document with one extra
/// top-level key, <c>_kodemancer</c> (<c>fetchedAt</c>, <c>sourceUrl</c>), which the tolerant loader skips like every
/// <c>_</c> key. Written atomically (temp file and replace, as the config is).
/// </summary>
public sealed class CatalogStore(string folder)
{
    public const string FileName = "catalog.json";

    /// <summary>M3-27 review note 1: the last failed fetch (time and code), so an offline user is not made to wait on every command.</summary>
    public const string AttemptFileName = "catalog-attempt.json";

    private const string MetaKey = "_kodemancer";

    public string Folder { get; } = folder ?? throw new ArgumentNullException(nameof(folder));

    public string Path => System.IO.Path.Combine(Folder, FileName);

    public string AttemptPath => System.IO.Path.Combine(Folder, AttemptFileName);

    /// <summary>The last failed fetch, if one is recorded and readable; null otherwise.</summary>
    public (DateTimeOffset At, string Code)? LastFailure()
    {
        try
        {
            if (!File.Exists(AttemptPath))
            {
                return null;
            }
            using var doc = JsonDocument.Parse(File.ReadAllBytes(AttemptPath));
            var root = doc.RootElement;
            return root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("at", out var a) && a.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(a.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at)
                && root.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String && c.GetString() is { Length: > 0 } code
                ? (at, code) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null; // unreadable: as if none, so the next command simply tries again
        }
    }

    /// <summary>
    /// Records a failed fetch, written atomically as the copy is (temp file and replace; review round 2 note 3), so a
    /// reader never sees half a marker. Best effort: a marker that cannot be written only means the next command tries
    /// again, and a concurrent writer's marker is as good as this one.
    /// </summary>
    public void RecordFailure(DateTimeOffset at, string code)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("at", at.ToString("O", CultureInfo.InvariantCulture));
            json.WriteString("code", code);
            json.WriteEndObject();
        }
        if (AtomicFile.Read(AttemptPath).TryGetValue(out var current))
        {
            _ = AtomicFile.Write(AttemptPath, buffer.ToArray(), current.Exists ? current.Hash : null); // best effort, see above
        }
    }

    /// <summary>Forgets the failed fetch after a successful one; best effort.</summary>
    public void ClearFailure()
    {
        try
        {
            File.Delete(AttemptPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // best effort: a stale marker only delays the next automatic refresh by the backoff
        }
    }

    /// <summary>The local copy with its provenance; null when there is none or it cannot be read or parsed.</summary>
    public ModelCatalog? Load()
    {
        var read = AtomicFile.Read(Path);
        if (!read.TryGetValue(out var snapshot) || !snapshot.Exists)
        {
            return null;
        }
        var parsed = ModelCatalog.Parse(System.Text.Encoding.UTF8.GetString(snapshot.Bytes));
        if (!parsed.TryGetValue(out var catalog) || catalog.Models.Count == 0)
        {
            return null;
        }
        var (fetchedAt, url) = Meta(snapshot.Bytes);
        return catalog.WithProvenance(new CatalogProvenance(CatalogProvenance.LocalCopy, url, fetchedAt));
    }

    /// <summary>
    /// Saves a fetched document (already validated by the caller) with its fetch time and URL. Another writer (the app and
    /// the CLI) racing this one is not an error: the newer copy wins either way.
    /// </summary>
    public Result<bool, string> Save(ReadOnlySpan<byte> document, DateTimeOffset fetchedAt, string sourceUrl)
    {
        byte[] bytes;
        try
        {
            bytes = Compose(document, fetchedAt, sourceUrl);
        }
        catch (JsonException)
        {
            return "catalog_invalid";
        }
        try
        {
            Directory.CreateDirectory(Folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "catalog_save_failed";
        }
        for (var i = 0; i < 2; i++)
        {
            var current = AtomicFile.Read(Path);
            if (!current.TryGetValue(out var snapshot))
            {
                return "catalog_save_failed";
            }
            var written = AtomicFile.Write(Path, bytes, snapshot.Exists ? AtomicFile.Hash(snapshot.Bytes) : null);
            if (written.IsSuccess)
            {
                return true;
            }
            if (written.Error.Code != DeliveryCodes.ExternalEdit)
            {
                return "catalog_save_failed";
            }
        }
        return true; // another process keeps replacing it with its own fresh copy: theirs is as good
    }

    private static byte[] Compose(ReadOnlySpan<byte> document, DateTimeOffset fetchedAt, string sourceUrl)
    {
        using var doc = JsonDocument.Parse(document.ToArray(), ModelCatalog.DocumentOptions); // as Parse reads it (M3-27 review note 2)
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteStartObject(MetaKey);
            json.WriteString("fetchedAt", fetchedAt.ToString("O", CultureInfo.InvariantCulture));
            json.WriteString("sourceUrl", sourceUrl);
            json.WriteEndObject();
            foreach (var property in doc.RootElement.EnumerateObject())
            {
                if (property.Name != MetaKey)
                {
                    property.WriteTo(json);
                }
            }
            json.WriteEndObject();
        }
        return buffer.ToArray();
    }

    private static (DateTimeOffset? FetchedAt, string? Url) Meta(byte[] bytes)
    {
        try
        {
            using var doc = JsonDocument.Parse(bytes, ModelCatalog.DocumentOptions);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty(MetaKey, out var meta) || meta.ValueKind != JsonValueKind.Object)
            {
                return (null, null);
            }
            DateTimeOffset? at = meta.TryGetProperty("fetchedAt", out var f) && f.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(f.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed) ? parsed : null;
            var url = meta.TryGetProperty("sourceUrl", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString() : null;
            return (at, url);
        }
        catch (JsonException)
        {
            return (null, null);
        }
    }
}
