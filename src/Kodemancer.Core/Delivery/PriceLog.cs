using System.Text.Json;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Delivery;

/// <summary>
/// M3-27: the price source of one model as a run bound it: priced from the catalog (its label and date) or not
/// (<see cref="Priced"/> false: no price found, its spend counts as $0).
/// </summary>
public sealed record PriceRecord(DateTimeOffset RecordedAt, string Connection, string Model, bool Priced, string Source, DateTimeOffset? CatalogDate);

/// <summary>
/// M3-27: append-only <c>.kodemancer/state/&lt;spec&gt;.prices.jsonl</c>: each run records where the prices of its models come
/// from, so a receipt built later (or by a resumed run) states the source and date that priced the task's spend.
/// </summary>
public static class PriceLog
{
    public static Result<bool, DeliveryError> Append(string path, PriceRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return SpendLog.AppendLine(path, JsonSerializer.SerializeToUtf8Bytes(record, DeliveryJson.Line));
    }

    /// <summary>Every readable record; a missing or unreadable file is none (a cut line is skipped).</summary>
    public static IReadOnlyList<PriceRecord> Read(string path)
    {
        string text;
        try
        {
            if (!File.Exists(path))
            {
                return [];
            }
            text = System.Text.Encoding.UTF8.GetString(SharedFile.ReadAllBytes(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
        var records = new List<PriceRecord>();
        foreach (var line in text.Split('\n').Where(l => !string.IsNullOrWhiteSpace(l)))
        {
            try
            {
                if (JsonSerializer.Deserialize<PriceRecord>(line, DeliveryJson.Line) is { } r)
                {
                    records.Add(r);
                }
            }
            catch (JsonException)
            {
                // a line cut by a crash mid-write
            }
        }
        return records;
    }

    /// <summary>
    /// For each model, the records in force between <paramref name="from"/> and <paramref name="to"/>: the latest made at or
    /// before <paramref name="from"/> and every one made after it up to <paramref name="to"/> (a task that spent while
    /// unpriced and was priced later lists both); duplicates dropped, models in first-seen order.
    /// </summary>
    public static IReadOnlyList<PriceRecord> For(IReadOnlyList<PriceRecord> records, IEnumerable<string> models, DateTimeOffset from, DateTimeOffset to)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(models);
        var result = new List<PriceRecord>();
        foreach (var m in models.Where(m => !string.IsNullOrEmpty(m)).Distinct(StringComparer.Ordinal))
        {
            var mine = records.Where(r => r.Model == m).ToList();
            var inForce = mine.Where(r => r.RecordedAt <= from).MaxBy(r => r.RecordedAt);
            var during = mine.Where(r => r.RecordedAt > from && r.RecordedAt <= to).OrderBy(r => r.RecordedAt);
            result.AddRange(new[] { inForce }.OfType<PriceRecord>().Concat(during)
                .DistinctBy(r => (r.Connection, r.Priced, r.Source, r.CatalogDate)));
        }
        return result;
    }
}
