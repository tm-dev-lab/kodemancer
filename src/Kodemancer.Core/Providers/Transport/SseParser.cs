using System.Text;

namespace Kodemancer.Core.Providers.Transport;

/// <summary>One dispatched server-sent event. <see cref="Name"/> is null when no <c>event:</c> field was set.</summary>
public sealed record SseEvent(string? Name, string Data, string? Id);

/// <summary>
/// Incremental SSE parser (PRV-053). Chunk boundaries may fall anywhere, even inside a UTF-8
/// sequence: lines are split on the <c>\n</c> byte (never part of a multi-byte sequence) and only
/// whole lines are decoded. Not thread-safe.
/// </summary>
public sealed class SseParser
{
    private readonly List<byte> _line = [];
    private readonly StringBuilder _data = new();
    private bool _hasData;
    private string? _name;
    private string? _id;
    private bool _atStart = true;

    /// <summary>Feeds bytes; returns the events completed by them.</summary>
    public IReadOnlyList<SseEvent> Feed(ReadOnlySpan<byte> bytes)
    {
        if (_atStart && _line.Count == 0)
        {
            bytes = StripBom(bytes);
        }
        var events = new List<SseEvent>();
        while (!bytes.IsEmpty)
        {
            var newline = bytes.IndexOf((byte)'\n');
            if (newline < 0)
            {
                _line.AddRange(bytes);
                break;
            }
            _line.AddRange(bytes[..newline]);
            bytes = bytes[(newline + 1)..];
            ProcessLine(events);
        }
        return events;
    }

    /// <summary>End of stream: a pending unterminated line is processed and pending data is flushed (PRV-053).</summary>
    public IReadOnlyList<SseEvent> Finish()
    {
        var events = new List<SseEvent>();
        if (_line.Count > 0)
        {
            ProcessLine(events);
        }
        Dispatch(events);
        return events;
    }

    private void ProcessLine(List<SseEvent> events)
    {
        _atStart = false;
        var count = _line.Count;
        if (count > 0 && _line[count - 1] == (byte)'\r')
        {
            count--; // CRLF
        }
        var line = Encoding.UTF8.GetString(_line.ToArray(), 0, count);
        _line.Clear();
        if (line.Length == 0)
        {
            Dispatch(events);
            return;
        }
        if (line[0] == ':')
        {
            return; // comment
        }
        var colon = line.IndexOf(':', StringComparison.Ordinal);
        var field = colon < 0 ? line : line[..colon];
        var value = colon < 0 ? string.Empty : line[(colon + 1)..];
        if (value.StartsWith(' '))
        {
            value = value[1..];
        }
        switch (field)
        {
            case "event":
                _name = value;
                break;
            case "data":
                if (_hasData)
                {
                    _data.Append('\n');
                }
                _data.Append(value);
                _hasData = true;
                break;
            case "id":
                _id = value;
                break;
            default:
                break; // retry and unknown fields are ignored
        }
    }

    // An event with no data is not dispatched; the name always resets.
    private void Dispatch(List<SseEvent> events)
    {
        if (_hasData)
        {
            events.Add(new SseEvent(_name, _data.ToString(), _id));
        }
        _data.Clear();
        _hasData = false;
        _name = null;
    }

    internal static ReadOnlySpan<byte> StripBom(ReadOnlySpan<byte> bytes) =>
        bytes.StartsWith(Bom) ? bytes[3..] : bytes;

    private static ReadOnlySpan<byte> Bom => [0xEF, 0xBB, 0xBF];
}
