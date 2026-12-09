using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Kodemancer.Core.Permissions;

/// <summary>
/// Redacts known secret shapes from command text before it reaches events, logs or prompts
/// (LTP-077, LTP-072 <c>secret</c>). Heuristic: provider key prefixes, bearer tokens, URL
/// credentials and <c>key=value</c> pairs whose name looks secret.
/// </summary>
public static partial class SecretRedactor
{
    public const string Mask = "[REDACTED]";

    /// <summary>LTP-077: events carry at most 2 KiB of command text.</summary>
    public const int MaxEventBytes = 2048;

    public const string TruncationMarker = "...[truncated]";

    public static bool ContainsSecret(string? text) => !string.IsNullOrEmpty(text) && Redact(text) != text;

    public static string Redact(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }
        var r = KnownPrefixes().Replace(text, Mask);
        r = Bearer().Replace(r, m => m.Groups[1].Value + Mask);
        r = UrlCredentials().Replace(r, m => m.Groups[1].Value + Mask + "@");
        r = SecretAssignment().Replace(r, m => m.Groups[1].Value + Mask);
        return r;
    }

    /// <summary>Redacts, then truncates on a character boundary to <see cref="MaxEventBytes"/> plus the marker.</summary>
    public static string ForEvent(string? text)
    {
        var redacted = Redact(text);
        if (Encoding.UTF8.GetByteCount(redacted) <= MaxEventBytes)
        {
            return redacted;
        }
        var sb = new StringBuilder();
        var bytes = 0;
        var e = StringInfo.GetTextElementEnumerator(redacted);
        while (e.MoveNext())
        {
            var element = e.GetTextElement();
            var n = Encoding.UTF8.GetByteCount(element);
            if (bytes + n > MaxEventBytes)
            {
                break;
            }
            sb.Append(element);
            bytes += n;
        }
        return sb.Append(TruncationMarker).ToString();
    }

    [GeneratedRegex(@"\b(?:sk-[A-Za-z0-9_\-]{8,}|sk-ant-[A-Za-z0-9_\-]{8,}|gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}|AKIA[0-9A-Z]{16}|AIza[0-9A-Za-z_\-]{30,}|xox[abprs]-[A-Za-z0-9\-]{10,}|glpat-[A-Za-z0-9_\-]{16,}|npm_[A-Za-z0-9]{30,})", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex KnownPrefixes();

    [GeneratedRegex(@"(?i)(\bbearer\s+)[A-Za-z0-9._~+/=\-]{8,}", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Bearer();

    [GeneratedRegex(@"(://[^/\s:@]+:)[^@\s/]+@", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex UrlCredentials();

    [GeneratedRegex(@"(?i)(\b[A-Za-z0-9_\-]*(?:password|passwd|secret|token|api[_\-]?key|apikey|access[_\-]?key|private[_\-]?key|auth)[A-Za-z0-9_\-]*\s*[=:]\s*)(?!\[REDACTED\])[^\s""']+", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex SecretAssignment();
}
