using System.Text;
using System.Text.RegularExpressions;

namespace Kodemancer.Core.Providers.Transport;

/// <summary>
/// Redacts secrets from every text that may reach a log, an error snippet or a diagnosis (PRV-007).
/// The connection secrets are replaced by <c>***</c>; well-known key shapes are masked too, as a
/// second line of defense. Redaction always runs before any trimming, so a cut never leaves half a key.
/// </summary>
public sealed partial class SecretRedactor
{
    public const string Mask = "***";

    private readonly string[] _secrets;

    public SecretRedactor(IEnumerable<string> secrets)
    {
        ArgumentNullException.ThrowIfNull(secrets);
        // Longest first, so a secret that contains another one is masked whole.
        _secrets = secrets.Where(s => !string.IsNullOrEmpty(s)).Distinct(StringComparer.Ordinal)
            .OrderByDescending(s => s.Length).ToArray();
    }

    public static SecretRedactor None { get; } = new([]);

    public static SecretRedactor For(params SecretValue[] secrets) => new(secrets.Select(s => s.Reveal()));

    public string Redact(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }
        foreach (var secret in _secrets)
        {
            text = text.Replace(secret, Mask, StringComparison.Ordinal);
        }
        return KeyShape().Replace(text, Mask);
    }

    /// <summary>
    /// The internal error snippet (PRV-007): redacted first, flattened to one line, then capped at
    /// <paramref name="maxChars"/> characters. For the project log only, never the UI.
    /// </summary>
    public string Snippet(string? text, int maxChars)
    {
        var flat = Whitespace().Replace(Redact(text), " ").Trim();
        return flat.Length <= maxChars ? flat : flat[..maxChars];
    }

    /// <summary>Redacts, then keeps at most <paramref name="maxBytes"/> UTF-8 bytes from the start or the end.</summary>
    public string RedactAndTrim(string text, int maxBytes, bool keepEnd)
    {
        var redacted = Redact(text);
        return keepEnd ? Utf8Tail(redacted, maxBytes) : Utf8Head(redacted, maxBytes);
    }

    internal static string Utf8Head(string text, int maxBytes)
    {
        var bytes = 0;
        var i = 0;
        while (i < text.Length)
        {
            var width = CharWidth(text, i, out var units);
            if (bytes + width > maxBytes)
            {
                break;
            }
            bytes += width;
            i += units;
        }
        return text[..i];
    }

    internal static string Utf8Tail(string text, int maxBytes)
    {
        if (Encoding.UTF8.GetByteCount(text) <= maxBytes)
        {
            return text;
        }
        var bytes = 0;
        var start = text.Length;
        while (start > 0)
        {
            var units = start >= 2 && char.IsLowSurrogate(text[start - 1]) && char.IsHighSurrogate(text[start - 2]) ? 2 : 1;
            var width = CharWidth(text, start - units, out _);
            if (bytes + width > maxBytes)
            {
                break;
            }
            bytes += width;
            start -= units;
        }
        return text[start..];
    }

    private static int CharWidth(string text, int index, out int units)
    {
        var c = text[index];
        if (char.IsHighSurrogate(c) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
        {
            units = 2;
            return 4;
        }
        units = 1;
        return c < 0x80 ? 1 : c < 0x800 ? 2 : 3;
    }

    // Common API key shapes: OpenAI/Anthropic (sk-, sk-ant-), GitHub (ghp_), xAI (xai-), Google (AIza).
    [GeneratedRegex(@"(?:sk-|sk_|ghp_|xai-|AIza)[A-Za-z0-9_\-]{8,}")]
    private static partial Regex KeyShape();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
