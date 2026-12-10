using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Kodemancer.Core.Tools.Commands;

/// <summary>
/// LTP-061: a bounded capture for one stream. It keeps the first quarter of the capacity and a
/// rolling tail of the rest; the middle is dropped as it arrives and never piles up in memory.
/// One writer (the stream's pump); readers call <see cref="ToText"/> after it is done.
/// </summary>
public sealed partial class HeadTailBuffer
{
    /// <summary>LTP-061: 64 KiB per stream, 1/4 head and 3/4 tail.</summary>
    public const int DefaultCapacity = 64 * 1024;

    private readonly byte[] _head;
    private readonly byte[] _tail;
    private int _headCount;
    private int _tailStart;
    private int _tailCount;
    private long _total;

    public HeadTailBuffer(int capacity = DefaultCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 4);
        _head = new byte[capacity / 4];
        _tail = new byte[capacity - (capacity / 4)];
    }

    /// <summary>Bytes received so far, including any dropped middle. Safe to read from any thread.</summary>
    public long TotalBytes => Interlocked.Read(ref _total);

    public void Append(ReadOnlySpan<byte> data)
    {
        Interlocked.Add(ref _total, data.Length);
        var toHead = Math.Min(_head.Length - _headCount, data.Length);
        data[..toHead].CopyTo(_head.AsSpan(_headCount));
        _headCount += toHead;
        data = data[toHead..];
        if (data.Length >= _tail.Length)
        {
            data[^_tail.Length..].CopyTo(_tail);
            _tailStart = 0;
            _tailCount = _tail.Length;
            return;
        }
        foreach (var b in data)
        {
            var index = (_tailStart + _tailCount) % _tail.Length;
            _tail[index] = b;
            if (_tailCount < _tail.Length)
            {
                _tailCount++;
            }
            else
            {
                _tailStart = (_tailStart + 1) % _tail.Length;
            }
        }
    }

    /// <summary>
    /// The capture as text: the whole stream when it fit, otherwise head, a
    /// <c>[… N bytes omitted …]</c> line and tail, cut on UTF-8 boundaries and decoded lossily.
    /// </summary>
    public string ToText()
    {
        var tail = new byte[_tailCount];
        for (var i = 0; i < _tailCount; i++)
        {
            tail[i] = _tail[(_tailStart + i) % _tail.Length];
        }
        var total = TotalBytes;
        if (total == _headCount + _tailCount)
        {
            var all = new byte[_headCount + _tailCount];
            _head.AsSpan(0, _headCount).CopyTo(all);
            tail.CopyTo(all, _headCount);
            return Encoding.UTF8.GetString(all);
        }
        var head = _head.AsSpan(0, _headCount).ToArray();
        var headEnd = CompletePrefix(head);
        var tailStart = 0;
        while (tailStart < tail.Length && (tail[tailStart] & 0xC0) == 0x80)
        {
            tailStart++;
        }
        var omitted = total - headEnd - (tail.Length - tailStart);
        return Encoding.UTF8.GetString(head, 0, headEnd)
            + OmittedLine(omitted)
            + Encoding.UTF8.GetString(tail, tailStart, tail.Length - tailStart);
    }

    /// <summary>Length of the longest prefix that does not end inside a UTF-8 sequence.</summary>
    internal static int CompletePrefix(ReadOnlySpan<byte> bytes)
    {
        var i = bytes.Length - 1;
        var back = 0;
        while (i >= 0 && back < 3 && (bytes[i] & 0xC0) == 0x80)
        {
            i--;
            back++;
        }
        if (i < 0)
        {
            return bytes.Length;
        }
        var lead = bytes[i];
        var need = lead >= 0xF0 ? 4 : lead >= 0xE0 ? 3 : lead >= 0xC0 ? 2 : 1;
        return bytes.Length - i >= need ? bytes.Length : i;
    }

    /// <summary>The marker line between kept parts (LTP-059, LTP-061).</summary>
    internal static string OmittedLine(long omitted) =>
        string.Create(CultureInfo.InvariantCulture, $"\n[… {omitted} bytes omitted …]\n");

    /// <summary>
    /// M2-06 review F-02: <see cref="ToText"/> with the partial line on each side of every omitted-bytes line removed:
    /// the head's last line and the tail's first line were cut mid-way, so a secret there may survive redaction as a
    /// fragment that no longer looks like a secret. A side with no line break is dropped whole. The marker keeps the
    /// capture's count. Text without a marker is returned as is; a forged marker in the output only costs lines.
    /// </summary>
    public static string DropCutLines(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var markers = OmittedMarker().Matches(text);
        if (markers.Count == 0)
        {
            return text;
        }
        var sb = new StringBuilder(text.Length);
        var start = 0;
        for (var i = 0; i <= markers.Count; i++)
        {
            var end = i < markers.Count ? markers[i].Index : text.Length;
            var part = text.AsSpan(start, end - start);
            if (i > 0)
            {
                var nl = part.IndexOf('\n');
                part = nl < 0 ? [] : part[(nl + 1)..];
            }
            if (i < markers.Count)
            {
                var nl = part.LastIndexOf('\n');
                part = nl < 0 ? [] : part[..nl];
                sb.Append(part).Append(markers[i].Value);
                start = markers[i].Index + markers[i].Length;
            }
            else
            {
                sb.Append(part);
            }
        }
        return sb.ToString();
    }

    [GeneratedRegex(@"\n\[… \d+ bytes omitted …\]\n", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex OmittedMarker();
}
