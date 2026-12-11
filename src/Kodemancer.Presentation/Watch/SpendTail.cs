using Kodemancer.Core.Delivery;
using Kodemancer.Core.Models;

namespace Kodemancer.Presentation.Watch;

/// <summary>
/// One read of <see cref="SpendTail"/>: the totals so far and whether this read consumed anything (or started over).
/// </summary>
public sealed record SpendTailRead(SpendSummary Summary, bool Changed);

/// <summary>
/// M3-09: the incremental reader of one <c>state/&lt;spec&gt;.spend.jsonl</c>. Each <see cref="Read"/> consumes only the bytes
/// appended since the last one and adds them to running totals, so a model call costs one short read, not the whole log.
/// A last line without its newline is held (not consumed, not counted) until it is complete; a line that cannot be parsed is
/// counted in <see cref="SpendSummary.SkippedLines"/>, never dropped silently. A file shorter than what was consumed
/// (truncated) or whose consumed head changed (rotated, replaced) is read again from the start. A missing file or folder is
/// zero spend. The file is read through <see cref="SpendLog.ReadTail"/> (one open, contention retried); a failed read changes
/// nothing, so the next one picks up where the last good one ended. Thread-safe.
/// </summary>
public sealed class SpendTail
{
    /// <summary>Bytes of the consumed head kept to tell a replaced file from a grown one.</summary>
    private const int FingerprintLength = 1024;

    private readonly string _path;
    private readonly Func<string, long, int, Result<SpendLogBytes, DeliveryError>> _read;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, SpendTotals> _perTask = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SpendTotals> _perModel = new(StringComparer.Ordinal);
    private readonly HashSet<(string Connection, string Model)> _bindings = [];
    private byte[] _head = [];
    private long _offset;
    private SpendTotals _spec = SpendTotals.Zero;
    private int _skipped;

    /// <param name="path">The spend log.</param>
    /// <param name="read">The file read (test seam); <see cref="SpendLog.ReadTail"/> by default.</param>
    public SpendTail(string path, Func<string, long, int, Result<SpendLogBytes, DeliveryError>>? read = null)
    {
        _path = path ?? throw new ArgumentNullException(nameof(path));
        _read = read ?? SpendLog.ReadTail;
    }

    public string Path => _path;

    /// <summary>Consumes what was appended; a missing file is zero spend (a read that empties known totals is a change).</summary>
    public Result<SpendTailRead, PresentationError> Read()
    {
        lock (_gate)
        {
            var read = _read(_path, _offset, FingerprintLength);
            if (!read.IsSuccess)
                return new PresentationError(PresentationCodes.SpendUnreadable, $"{_path}: {read.Error.Code}: {read.Error.Detail}");
            var bytes = read.Value;
            if (!bytes.Exists)
            {
                var emptied = _offset > 0 || _skipped > 0;
                Reset();
                return Snapshot(emptied);
            }
            var restarted = false;
            if (bytes.Length < _offset || !bytes.Head.AsSpan(0, Math.Min(_head.Length, bytes.Head.Length)).SequenceEqual(_head))
            {
                // Truncated or replaced: start over from the first byte (one more read, rare).
                Reset();
                restarted = true;
                read = _read(_path, 0, FingerprintLength);
                if (!read.IsSuccess)
                    return new PresentationError(PresentationCodes.SpendUnreadable, $"{_path}: {read.Error.Code}: {read.Error.Detail}");
                bytes = read.Value;
            }
            var fresh = bytes.Appended;
            var end = Array.LastIndexOf(fresh, (byte)'\n');
            if (end < 0)
                return Snapshot(restarted); // only a partial line: held until its newline arrives
            Consume(fresh.AsSpan(0, end + 1));
            return Snapshot(true);
        }
    }

    private void Consume(ReadOnlySpan<byte> complete)
    {
        if (_head.Length < FingerprintLength)
        {
            var take = (int)Math.Min(FingerprintLength - _head.Length, complete.Length);
            _head = [.. _head, .. complete[..take]];
        }
        _offset += complete.Length;
        foreach (var line in System.Text.Encoding.UTF8.GetString(complete).Split('\n'))
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;
            if (SpendLog.ParseLine(line) is not { } entry)
            {
                _skipped++;
                continue;
            }
            _spec = _spec.Add(entry);
            _perModel[entry.Model] = _perModel.GetValueOrDefault(entry.Model, SpendTotals.Zero).Add(entry);
            _bindings.Add((entry.Connection, entry.Model));
            if (entry.Task is { } task)
                _perTask[task] = _perTask.GetValueOrDefault(task, SpendTotals.Zero).Add(entry);
        }
    }

    private void Reset()
    {
        _perTask.Clear();
        _perModel.Clear();
        _bindings.Clear();
        _head = [];
        _offset = 0;
        _spec = SpendTotals.Zero;
        _skipped = 0;
    }

    private SpendTailRead Snapshot(bool changed) =>
        new(new SpendSummary(new Dictionary<string, SpendTotals>(_perTask, StringComparer.Ordinal), _spec, _skipped)
        {
            PerModel = new Dictionary<string, SpendTotals>(_perModel, StringComparer.Ordinal),
            Bindings = new HashSet<(string Connection, string Model)>(_bindings),
        }, changed);
}
