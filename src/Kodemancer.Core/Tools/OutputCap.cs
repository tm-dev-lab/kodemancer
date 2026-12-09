using System.Text;

namespace Kodemancer.Core.Tools;

/// <summary>Output caps for tool results, measured in UTF-8 bytes and cut on character boundaries.</summary>
public static class OutputCap
{
    /// <summary>LTP-050: generic cap for non-command tool output.</summary>
    public const int GenericCapBytes = 64 * 1024;

    /// <summary>LTP-031: per-result share before the loop's response budget applies.</summary>
    public const int PerResultCapBytes = 16 * 1024;

    /// <summary>LTP-050: keep the first <paramref name="capBytes"/> bytes and append the truncation notice.</summary>
    public static string Truncate(string text, int capBytes)
    {
        ArgumentNullException.ThrowIfNull(text);
        var bytes = Encoding.UTF8.GetBytes(text);
        if (bytes.Length <= capBytes)
        {
            return text;
        }
        var end = BackToBoundary(bytes, capBytes);
        return Encoding.UTF8.GetString(bytes, 0, end) + $"\n[output truncated at {capBytes / 1024} KiB]";
    }

    /// <summary>
    /// LTP-032: keep the first share/5 bytes and the last share - share/5 bytes, with one marker line
    /// between them, saying the full output was not stored.
    /// </summary>
    public static string HeadTail(string text, int shareBytes) => HeadTail(text, shareBytes, storedAt: null);

    /// <summary>
    /// LTP-032 cut. With <paramref name="storedAt"/> the marker names the stored copy (the loop's
    /// spill, LTP-033) with its size and line count, so the model can read the middle by line ranges.
    /// The <c>[output cut: </c> prefix and the <see cref="StoredMarker"/> text are parsed by the
    /// compactor (LTP-025): they are a contract.
    /// </summary>
    public static string HeadTail(string text, int shareBytes, string? storedAt)
    {
        ArgumentNullException.ThrowIfNull(text);
        var bytes = Encoding.UTF8.GetBytes(text);
        if (bytes.Length <= shareBytes)
        {
            return text;
        }
        var headEnd = BackToBoundary(bytes, shareBytes / 5);
        var tailStart = ForwardToBoundary(bytes, bytes.Length - (shareBytes - (shareBytes / 5)));
        var omitted = tailStart - headEnd;
        var marker = storedAt is null
            ? $"[{CutPrefix}{omitted} of {bytes.Length} bytes omitted here; the full output was not stored]"
            : $"[{CutPrefix}{omitted} of {bytes.Length} bytes omitted here; the full output ({bytes.Length} bytes, {LineCount(text)} lines){StoredMarker}{storedAt} and can be read by line ranges]";
        return Encoding.UTF8.GetString(bytes, 0, headEnd) + "\n" + marker + "\n"
            + Encoding.UTF8.GetString(bytes, tailStart, bytes.Length - tailStart);
    }

    /// <summary>Start of every cut marker line (after the opening bracket).</summary>
    public const string CutPrefix = "output cut: ";

    /// <summary>Text right before the stored path in a cut marker.</summary>
    public const string StoredMarker = " is at ";

    /// <summary>
    /// LTP-033/LTP-034: folder (under the workspace root) of the loop's stored outputs. read_file can
    /// read it; search and list_dir skip it so old outputs never echo into results.
    /// </summary>
    public const string SpillDirectoryName = ".kodemancer-outputs";

    /// <summary>Lines of <paramref name="text"/>: newline count, plus one when the last line has no newline.</summary>
    public static int LineCount(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var lines = text.Count(c => c == '\n');
        return text.Length > 0 && text[^1] != '\n' ? lines + 1 : lines;
    }

    /// <summary>The first <paramref name="maxBytes"/> UTF-8 bytes of <paramref name="text"/>, cut on a character boundary, with no notice.</summary>
    public static string Prefix(string text, int maxBytes)
    {
        ArgumentNullException.ThrowIfNull(text);
        var bytes = Encoding.UTF8.GetBytes(text);
        return bytes.Length <= maxBytes ? text : Encoding.UTF8.GetString(bytes, 0, BackToBoundary(bytes, maxBytes));
    }

    /// <summary>Largest index ≤ <paramref name="index"/> that starts a UTF-8 character.</summary>
    internal static int BackToBoundary(byte[] bytes, int index)
    {
        var i = Math.Clamp(index, 0, bytes.Length);
        while (i > 0 && i < bytes.Length && (bytes[i] & 0xC0) == 0x80)
        {
            i--;
        }
        return i;
    }

    private static int ForwardToBoundary(byte[] bytes, int index)
    {
        var i = Math.Clamp(index, 0, bytes.Length);
        while (i < bytes.Length && (bytes[i] & 0xC0) == 0x80)
        {
            i++;
        }
        return i;
    }
}
