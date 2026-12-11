using System.Globalization;
using System.Text;

namespace Kodemancer.Core.Tools.Commands;

/// <summary>
/// LTP-061: a bounded capture for one stream. It keeps the first quarter of the capacity and a
/// rolling tail of the rest; the middle is dropped as it arrives and never piles up in memory.
/// One writer (the stream's pump); readers call <see cref="ToText"/> after it is done.
/// </summary>
public sealed class HeadTailBuffer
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
    /// <c>[… N bytes omitted …]</c> line and tail, cut on UTF-8 boundaries and decoded line by line (M3-22a, <see cref="ConsoleText"/>).
    /// </summary>
    public string ToText() => Capture().Text;

    /// <summary>
    /// <see cref="ToText"/> plus, when the middle was dropped, where in that text the cut is (M2-22): the caller drops the
    /// partial lines by position (<see cref="DropCutLines"/>), never by looking for a marker the child could print.
    /// </summary>
    public (string Text, OutputCut? Cut) Capture()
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
            return (ConsoleText.Decode(all), null);
        }
        var head = _head.AsSpan(0, _headCount).ToArray();
        var headEnd = CompletePrefix(head);
        var tailStart = 0;
        while (tailStart < tail.Length && (tail[tailStart] & 0xC0) == 0x80)
        {
            tailStart++;
        }
        var omitted = total - headEnd - (tail.Length - tailStart);
        var headText = ConsoleText.Decode(head.AsSpan(0, headEnd));
        var marker = OmittedLine(omitted);
        var text = headText + marker + ConsoleText.Decode(tail.AsSpan(tailStart));
        return (text, new OutputCut(headText.Length, headText.Length + marker.Length));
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
    /// M2-06 review F-02: the text with the partial line on each side of the capture cut removed: the head's last line
    /// and the tail's first line were cut mid-way, so a secret there may survive redaction as a fragment that no longer
    /// looks like a secret. A side with no line break is dropped whole; the marker keeps the capture's count. M2-22:
    /// the cut comes from <see cref="Capture"/>, so a marker the child printed itself is ordinary text and cannot move
    /// it. No cut (nothing was dropped) returns the text as is.
    /// </summary>
    public static string DropCutLines(string text, OutputCut? cut)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (cut is not { } c)
        {
            return text;
        }
        ArgumentOutOfRangeException.ThrowIfNegative(c.HeadEnd);
        ArgumentOutOfRangeException.ThrowIfLessThan(c.TailStart, c.HeadEnd);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(c.TailStart, text.Length);
        var head = text.AsSpan(0, c.HeadEnd);
        var tail = text.AsSpan(c.TailStart);
        var headNl = head.LastIndexOf('\n');
        var tailNl = tail.IndexOf('\n');
        return string.Concat(headNl < 0 ? [] : head[..headNl], text.AsSpan(c.HeadEnd, c.TailStart - c.HeadEnd), tailNl < 0 ? [] : tail[(tailNl + 1)..]);
    }
}

/// <summary>M2-22: char offsets in <see cref="HeadTailBuffer.Capture"/>'s text: the kept head ends at <see cref="HeadEnd"/>, the kept tail starts at <see cref="TailStart"/>, the omitted-bytes line is between.</summary>
public readonly record struct OutputCut(int HeadEnd, int TailStart);
