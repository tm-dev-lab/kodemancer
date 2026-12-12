using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Kodemancer.Core.Permissions;

namespace Kodemancer.Core.Agents;

/// <summary>
/// M3-22b: the bounded, redacted texts a session log keeps (an output tail, a short argument summary). The text is always
/// redacted first and cut afterwards (LTP-077, DLV-048): a key cut in half would no longer match the redactor and its start
/// would leak. A redactor timeout withholds the whole text (fail closed, as the proof evidence does).
/// </summary>
public static class LogTail
{
    /// <summary>Lines an output tail keeps.</summary>
    public const int MaxLines = 40;

    /// <summary>Bytes an output tail keeps (UTF-8).</summary>
    public const int MaxBytes = 8 * 1024;

    /// <summary>Characters of a one-line summary (tool arguments, a reason).</summary>
    public const int SummaryChars = 300;

    public const string Withheld = "[withheld: this text could not be redacted in time]";

    /// <summary>Redacts the text without throwing; a timeout withholds it.</summary>
    public static string Redacted(string? text)
    {
        try
        {
            return SecretRedactor.Redact(text);
        }
        catch (RegexMatchTimeoutException)
        {
            Trace.TraceWarning($"log text of {text?.Length ?? 0} chars withheld: redaction timed out");
            return Withheld;
        }
    }

    /// <summary>The last <paramref name="maxLines"/> lines and at most <paramref name="maxBytes"/> bytes, redacted, after a marker when cut.</summary>
    public static string Of(string? text, int maxLines = MaxLines, int maxBytes = MaxBytes)
    {
        var redacted = Redacted(text).Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n');
        if (redacted.Length == 0)
            return string.Empty;
        var lines = redacted.Split('\n');
        var dropped = Math.Max(0, lines.Length - maxLines);
        var kept = string.Join('\n', lines.Skip(dropped));
        var bytes = Encoding.UTF8.GetBytes(kept);
        var cutBytes = 0;
        if (bytes.Length > maxBytes)
        {
            var start = bytes.Length - maxBytes;
            while (start < bytes.Length && (bytes[start] & 0xC0) == 0x80)
                start++; // never start inside a UTF-8 sequence
            cutBytes = start;
            kept = Encoding.UTF8.GetString(bytes, start, bytes.Length - start);
        }
        if (dropped == 0 && cutBytes == 0)
            return kept;
        var marker = dropped > 0
            ? string.Create(CultureInfo.InvariantCulture, $"[... {dropped} earlier lines not kept in the log]")
            : string.Create(CultureInfo.InvariantCulture, $"[... {cutBytes} earlier bytes not kept in the log]");
        return marker + "\n" + kept;
    }

    /// <summary>One line, redacted, at most <paramref name="maxChars"/> characters plus the truncation marker.</summary>
    public static string Summary(string? text, int maxChars = SummaryChars)
    {
        var one = string.Join(' ', Redacted(text).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)).Trim();
        if (one.Length <= maxChars)
            return one;
        var cut = maxChars;
        if (char.IsHighSurrogate(one[cut - 1]))
            cut--;
        return one[..cut] + SecretRedactor.TruncationMarker;
    }
}
