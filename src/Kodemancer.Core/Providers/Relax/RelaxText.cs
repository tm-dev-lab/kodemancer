using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Kodemancer.Core.Providers.Relax;

/// <summary>
/// The body of a 400, lowercased for the substring matching PRV-025 prescribes, plus the PRV-038 number logic.
/// </summary>
public sealed partial class RelaxText
{
    /// <summary>PRV-038: values below this are never used or stored.</summary>
    public const int MinLearnedMaxTokens = 1024;

    /// <summary>PRV-038: the reduction used when the body cites no usable number.</summary>
    public const int FallbackMaxTokens = 8192;

    private RelaxText(string text) => Text = text;

    public string Text { get; }

    public static RelaxText From(ReadOnlySpan<byte> body) => new(Encoding.UTF8.GetString(body).ToLowerInvariant());

    /// <summary>
    /// True when the body contains any of <paramref name="needles"/> (lowercase) as a field-name-shaped match
    /// (PRV-025 substring matching): the needle must not continue a word on its left, so <c>upstream</c> does
    /// not name <c>stream</c>, while <c>reasoning_effort</c>, <c>thinking.display</c> or <c>streaming</c> still match.
    /// </summary>
    public bool Mentions(params string[] needles) => needles.Any(StartsAWord);

    /// <summary>PRV-027: a 400 mentioning context never relaxes anything (plain substring: the guard stays wide).</summary>
    public bool MentionsContext => Text.Contains("context", StringComparison.Ordinal);

    private bool StartsAWord(string needle)
    {
        var from = 0;
        while (from <= Text.Length - needle.Length)
        {
            var at = Text.IndexOf(needle, from, StringComparison.Ordinal);
            if (at < 0)
            {
                return false;
            }
            if (at == 0 || !char.IsLetter(Text[at - 1]))
            {
                return true;
            }
            from = at + 1;
        }
        return false;
    }

    /// <summary>
    /// PRV-038: the reduced <c>max_tokens</c> for a refusal: the largest number of the body in
    /// [1024, current) (remembered), else 8192 when below current (not remembered), else null.
    /// </summary>
    public (int Value, bool Remember)? ReducedMaxTokens(int current)
    {
        var cited = Numbers().Matches(Text)
            .Select(m => long.TryParse(m.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : -1)
            .Where(n => n >= MinLearnedMaxTokens && n < current)
            .DefaultIfEmpty(-1)
            .Max();
        if (cited > 0)
        {
            return ((int)cited, true);
        }
        return FallbackMaxTokens < current ? (FallbackMaxTokens, false) : null;
    }

    [GeneratedRegex(@"\d{1,9}")]
    private static partial Regex Numbers();
}
