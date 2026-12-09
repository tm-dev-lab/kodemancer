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
    /// between them. Nothing is stored here (the loop's spill, M1-07, stores the full output).
    /// </summary>
    public static string HeadTail(string text, int shareBytes)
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
        return Encoding.UTF8.GetString(bytes, 0, headEnd)
            + $"\n[output cut: {omitted} of {bytes.Length} bytes omitted here; the full output was not stored]\n"
            + Encoding.UTF8.GetString(bytes, tailStart, bytes.Length - tailStart);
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
