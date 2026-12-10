using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Kodemancer.Core.Permissions;

/// <summary>
/// Redacts known secret shapes from command text before it reaches events, logs or prompts
/// (LTP-077, LTP-072 <c>secret</c>). Heuristic: provider key prefixes, bearer tokens, URL
/// credentials and <c>key=value</c> pairs whose name looks secret; plus exact values registered at runtime
/// (<see cref="Register"/>: the keys a process resolved), whatever their shape.
/// </summary>
public static partial class SecretRedactor
{
    public const string Mask = "[REDACTED]";

    /// <summary>LTP-077: events carry at most 2 KiB of command text.</summary>
    public const int MaxEventBytes = 2048;

    public const string TruncationMarker = "...[truncated]";

    /// <summary>Registered values shorter than this are ignored (too likely to match ordinary text).</summary>
    public const int MinRegisteredLength = 8;

    /// <summary>Characters of a secret-looking name kept after its keyword (<c>token_for_ci</c>); see <see cref="SecretAssignment"/>.</summary>
    public const int MaxNameTail = 64;

    private static readonly ConcurrentDictionary<string, byte> Registered = new(StringComparer.Ordinal);

    /// <summary>
    /// Adds an exact value to redact from now on in this process (a resolved API key), so a key without a known
    /// prefix is still masked in logs, stderr and errors. Values under <see cref="MinRegisteredLength"/> are ignored.
    /// </summary>
    public static void Register(string? secret)
    {
        var value = secret?.Trim();
        if (value is { Length: >= MinRegisteredLength })
        {
            Registered.TryAdd(value, 0);
        }
    }

    public static bool ContainsSecret(string? text) => !string.IsNullOrEmpty(text) && Redact(text) != text;

    public static string Redact(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }
        var r = text;
        if (!Registered.IsEmpty)
        {
            foreach (var secret in Registered.Keys.OrderByDescending(k => k.Length))
            {
                r = r.Replace(secret, Mask, StringComparison.Ordinal);
            }
        }
        r = KnownPrefixes().Replace(r, Mask);
        r = Bearer().Replace(r, m => m.Groups[1].Value + Mask);
        r = AuthorizationHeader().Replace(r, m => m.Groups[1].Value + Mask);
        r = DigestHeader().Replace(r, m => m.Groups[1].Value + Mask);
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

    /// <summary>
    /// M2-22: the credential after an <c>Authorization</c> or <c>Proxy-Authorization</c> scheme, of any length (the
    /// assignment rule alone masked only the scheme word, leaving <c>Basic abcdefgh</c>'s credential). Anchored on the
    /// header name, so prose such as "token bucket" is untouched. Linear: one keyword, bounded separators.
    /// </summary>
    [GeneratedRegex(@"(?i)(\b(?:proxy-)?authorization[""']?\s*[=:]\s*[""']?(?:basic|bearer|token|negotiate|ntlm)\s+)[^\s""']+", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex AuthorizationHeader();

    /// <summary>M2-22: Digest credentials are several parameters (<c>response="..."</c>); the rest of the line is masked.</summary>
    [GeneratedRegex(@"(?i)(\b(?:proxy-)?authorization[""']?\s*[=:]\s*[""']?digest\s+)[^\r\n]+", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex DigestHeader();

    [GeneratedRegex(@"(://[^/\s:@]+:)[^@\s/]+@", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex UrlCredentials();

    /// <summary>
    /// The secret-looking name followed by <c>=</c> or <c>:</c>. M2-06 review F-03: linear time. The match starts at
    /// the keyword (a name prefix like <c>MY_</c> is left as unmatched text, so the output is the same) and the rest of
    /// the name is at most <see cref="MaxNameTail"/> characters, so each position costs a bounded amount of work; the
    /// former <c>\b[...]*keyword[...]*</c> form backtracked quadratically on long <c>a-a-a-</c> or base64url runs.
    /// </summary>
    [GeneratedRegex(@"(?i)((?:password|passwd|secret|token|api[_\-]?key|apikey|access[_\-]?key|private[_\-]?key|auth)[A-Za-z0-9_\-]{0,64}\s*[=:]\s*)(?!\[REDACTED\]|(?:basic|bearer|token|digest|negotiate|ntlm)\s+\[REDACTED\])[^\s""']+", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex SecretAssignment();
}
