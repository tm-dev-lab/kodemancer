using System.Text;
using System.Text.RegularExpressions;

namespace Kodemancer.Core.Tools.Commands;

/// <summary>
/// LTP-065: the last complete, non-empty output line for a heartbeat. Both <c>\n</c> and <c>\r</c>
/// end a line; a partial line is never shown; a line over 4 KiB is discarded whole, because a cut
/// line could start in the middle of a secret that redaction would miss. Controls and ANSI escape
/// sequences are stripped. Fed by both stream pumps; safe across threads.
/// </summary>
public sealed partial class ProgressTracker
{
    public const int MaxLineBytes = 4 * 1024;

    private readonly Lock _gate = new();
    private readonly LineState[] _streams = [new(), new()];
    private string? _lastLine;

    /// <summary>The last complete line seen on either stream, or null.</summary>
    public string? LastLine
    {
        get
        {
            lock (_gate)
            {
                return _lastLine;
            }
        }
    }

    /// <summary>Feeds bytes from stream <paramref name="stream"/> (0 stdout, 1 stderr).</summary>
    public void Feed(int stream, ReadOnlySpan<byte> data)
    {
        lock (_gate)
        {
            var s = _streams[stream];
            foreach (var b in data)
            {
                if (b is (byte)'\n' or (byte)'\r')
                {
                    if (!s.Overflow && s.Line.Count > 0)
                    {
                        var line = Clean(Encoding.UTF8.GetString(s.Line.ToArray()));
                        if (line.Length > 0)
                        {
                            _lastLine = line;
                        }
                    }
                    s.Line.Clear();
                    s.Overflow = false;
                    continue;
                }
                if (s.Overflow)
                {
                    continue;
                }
                if (s.Line.Count >= MaxLineBytes)
                {
                    s.Line.Clear();
                    s.Overflow = true;
                    continue;
                }
                s.Line.Add(b);
            }
        }
    }

    private static string Clean(string line)
    {
        var noEscapes = AnsiEscape().Replace(line, string.Empty);
        var sb = new StringBuilder(noEscapes.Length);
        foreach (var c in noEscapes)
        {
            if (!char.IsControl(c))
            {
                sb.Append(c);
            }
        }
        return sb.ToString().Trim();
    }

    [GeneratedRegex(@"\x1B(\[[0-?]*[ -/]*[@-~]|\][^\x07\x1B]*(\x07|\x1B\\)|[@-Z\\-_])")]
    private static partial Regex AnsiEscape();

    private sealed class LineState
    {
        public List<byte> Line { get; } = [];

        public bool Overflow { get; set; }
    }
}
