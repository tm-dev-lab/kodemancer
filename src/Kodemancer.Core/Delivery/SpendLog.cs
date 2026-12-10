using System.Text.Json;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Delivery;

/// <summary>One model call. <see cref="Task"/> is null for spec-level calls (planner).</summary>
public sealed record SpendEntry(
    DateTimeOffset Timestamp,
    string Spec,
    string? Task,
    string Role,
    string Connection,
    string Model,
    long InputTokens,
    long OutputTokens,
    decimal Usd);

public sealed record SpendTotals(int Calls, long InputTokens, long OutputTokens, decimal Usd)
{
    public static readonly SpendTotals Zero = new(0, 0, 0, 0m);

    public SpendTotals Add(SpendEntry e) => new(Calls + 1, InputTokens + e.InputTokens, OutputTokens + e.OutputTokens, Usd + e.Usd);
}

/// <summary>Totals per task and for the whole spec; <see cref="SkippedLines"/> counts unreadable lines.</summary>
public sealed record SpendSummary(IReadOnlyDictionary<string, SpendTotals> PerTask, SpendTotals Spec, int SkippedLines)
{
    public SpendTotals ForTask(string taskId) => PerTask.GetValueOrDefault(taskId, SpendTotals.Zero);
}

/// <summary>
/// Append-only <c>.kodemancer/state/&lt;spec&gt;.spend.jsonl</c>, one line per model call, so budget caps survive a
/// kill. A line cut by a crash is skipped on read, and the next append starts on a fresh line so it is not lost.
/// </summary>
public static class SpendLog
{
    public static Result<bool, DeliveryError> Append(string path, SpendEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var line = JsonSerializer.SerializeToUtf8Bytes(entry, DeliveryJson.Line);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            // Share Read only: readers (which share ReadWrite) see every record, a second appender waits its turn.
            using var fs = SharedFile.Retry(() => new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read));
            if (fs.Length > 0)
            {
                fs.Seek(-1, SeekOrigin.End);
                if (fs.ReadByte() != '\n')
                {
                    fs.WriteByte((byte)'\n');
                }
            }
            fs.Seek(0, SeekOrigin.End);
            fs.Write(line);
            fs.WriteByte((byte)'\n');
            fs.Flush(flushToDisk: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return SharedFile.ErrorOf(ex);
        }
    }

    /// <summary>Sums the log; a missing file is zero spend.</summary>
    public static Result<SpendSummary, DeliveryError> Read(string path)
    {
        var empty = new SpendSummary(new Dictionary<string, SpendTotals>(), SpendTotals.Zero, 0);
        string[] lines;
        try
        {
            if (!File.Exists(path))
            {
                return empty;
            }
            // Shares Write: an append in flight is never refused because a reader (status, budget check) is open.
            lines = System.Text.Encoding.UTF8.GetString(SharedFile.ReadAllBytes(path)).Split('\n');
        }
        catch (FileNotFoundException)
        {
            return empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return SharedFile.ErrorOf(ex);
        }
        var perTask = new Dictionary<string, SpendTotals>(StringComparer.Ordinal);
        var spec = SpendTotals.Zero;
        var skipped = 0;
        foreach (var line in lines.Where(l => !string.IsNullOrWhiteSpace(l)))
        {
            var entry = TryParse(line);
            if (entry is null)
            {
                skipped++;
                continue;
            }
            spec = spec.Add(entry);
            if (entry.Task is { } task)
            {
                perTask[task] = perTask.GetValueOrDefault(task, SpendTotals.Zero).Add(entry);
            }
        }
        return new SpendSummary(perTask, spec, skipped);
    }

    private static SpendEntry? TryParse(string line)
    {
        try
        {
            return JsonSerializer.Deserialize<SpendEntry>(line, DeliveryJson.Line);
        }
        catch (JsonException)
        {
            return null; // A line cut by a crash mid-write; counted in SkippedLines.
        }
    }
}
