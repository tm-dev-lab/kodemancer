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
    /// <summary>M3-03: totals per model (the lane's tokens per model), every role and task included.</summary>
    public IReadOnlyDictionary<string, SpendTotals> PerModel { get; init; } = new Dictionary<string, SpendTotals>();

    /// <summary>M3-09: each (connection, model) that logged a call, so a missing price is named on the connection that spent.</summary>
    public IReadOnlySet<(string Connection, string Model)> Bindings { get; init; } = new HashSet<(string Connection, string Model)>();

    public SpendTotals ForTask(string taskId) => PerTask.GetValueOrDefault(taskId, SpendTotals.Zero);
}

/// <summary>M3-09: what <see cref="SpendLog.ReadTail"/> read: the length, the head and the bytes from the offset asked.</summary>
public sealed record SpendLogBytes(bool Exists, long Length, byte[] Head, byte[] Appended)
{
    public static readonly SpendLogBytes Missing = new(false, 0, [], []);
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
        return AppendLine(path, JsonSerializer.SerializeToUtf8Bytes(entry, DeliveryJson.Line));
    }

    /// <summary>Appends one JSON line (crash-safe, shared with readers); also used by <see cref="PriceLog"/>.</summary>
    internal static Result<bool, DeliveryError> AppendLine(string path, byte[] line)
    {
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
        var perModel = new Dictionary<string, SpendTotals>(StringComparer.Ordinal);
        var bindings = new HashSet<(string Connection, string Model)>();
        var spec = SpendTotals.Zero;
        var skipped = 0;
        foreach (var line in lines.Where(l => !string.IsNullOrWhiteSpace(l)))
        {
            var entry = ParseLine(line);
            if (entry is null)
            {
                skipped++;
                continue;
            }
            spec = spec.Add(entry);
            perModel[entry.Model] = perModel.GetValueOrDefault(entry.Model, SpendTotals.Zero).Add(entry);
            bindings.Add((entry.Connection, entry.Model));
            if (entry.Task is { } task)
            {
                perTask[task] = perTask.GetValueOrDefault(task, SpendTotals.Zero).Add(entry);
            }
        }
        return new SpendSummary(perTask, spec, skipped) { PerModel = perModel, Bindings = bindings };
    }

    /// <summary>
    /// M3-09: one incremental read for the app's live tail, in one open, contention retried like <see cref="Read"/>: the file's
    /// length, its first <paramref name="headLength"/> bytes (to tell a replaced file from a grown one) and every byte from
    /// <paramref name="offset"/> (none when the file is shorter). A missing file or folder is <see cref="SpendLogBytes.Missing"/>.
    /// </summary>
    public static Result<SpendLogBytes, DeliveryError> ReadTail(string path, long offset, int headLength)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegative(headLength);
        try
        {
            if (!File.Exists(path))
            {
                return SpendLogBytes.Missing;
            }
            return SharedFile.Retry(path, () =>
            {
                using var fs = SharedFile.OpenRead(path);
                var length = fs.Length;
                var head = new byte[(int)Math.Min(headLength, length)];
                fs.ReadExactly(head);
                if (length <= offset)
                {
                    return new SpendLogBytes(true, length, head, []);
                }
                fs.Seek(offset, SeekOrigin.Begin);
                using var ms = new MemoryStream();
                fs.CopyTo(ms);
                return new SpendLogBytes(true, length, head, ms.ToArray());
            });
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return SpendLogBytes.Missing; // removed between the check and the open: zero spend, as a missing file
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return SharedFile.ErrorOf(ex);
        }
    }

    /// <summary>M3-09: one line of the log, or null when it cannot be read (a cut or damaged line; the caller counts it).</summary>
    public static SpendEntry? ParseLine(string line)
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

/// <summary>Budget caps against the persisted spend (BLUEPRINT §4.1: task and feature caps).</summary>
public static class SpendCaps
{
    /// <summary>The smaller remainder of the task cap and the spec cap after what the log holds; null when neither is set.</summary>
    public static Agents.RunBudget? Remaining(Agents.RunBudget? task, Agents.RunBudget? spec, SpendSummary spend, string taskId)
    {
        ArgumentNullException.ThrowIfNull(spend);
        if (task is null && spec is null)
            return null;
        var t = Left(task, spend.ForTask(taskId));
        var s = Left(spec, spend.Spec);
        return new(Min(t?.MaxTokens, s?.MaxTokens), Min(t?.MaxUsd, s?.MaxUsd));
    }

    /// <summary>The cap is set and the totals reached it.</summary>
    public static bool Reached(Agents.RunBudget? cap, SpendTotals totals) =>
        cap is not null && (totals.InputTokens + totals.OutputTokens >= cap.MaxTokens || totals.Usd >= cap.MaxUsd);

    private static Agents.RunBudget? Left(Agents.RunBudget? cap, SpendTotals s) =>
        cap is null ? null : new(cap.MaxTokens - (s.InputTokens + s.OutputTokens), cap.MaxUsd - s.Usd);

    private static T? Min<T>(T? a, T? b)
        where T : struct, IComparable<T> => a is null ? b : b is null ? a : a.Value.CompareTo(b.Value) <= 0 ? a : b;
}
