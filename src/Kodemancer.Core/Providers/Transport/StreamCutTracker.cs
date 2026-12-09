using System.Text;
using System.Text.RegularExpressions;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Providers.Transport;

/// <summary>An event name and how many times it arrived.</summary>
public sealed record EventKindCount(string Kind, int Count);

/// <summary>
/// What is known about a cut stream (PRV-056). Holds no full response: only counts, bounded and
/// redacted head and tail of the generated text, and usage (reported, or estimated when
/// <see cref="UsageEstimated"/>; null when nothing can be billed).
/// </summary>
public sealed record CutDiagnosis(
    string Reason,
    long ElapsedMs,
    long BytesReceived,
    int EventsReceived,
    EquatableList<EventKindCount> TopEventKinds,
    long GeneratedChars,
    string Head,
    string Tail,
    Usage? Usage,
    bool UsageEstimated);

/// <summary>
/// Follows one streaming attempt with bounded memory and diagnoses it when it is cut (PRV-055,
/// PRV-056). The protocol adapter reports events, generated text and usage; the tracker knows
/// whether visible output was delivered (PRV-015). Not thread-safe; one per attempt.
/// </summary>
public sealed partial class StreamCutTracker
{
    private const string OtherKind = "other";

    private readonly TransportOptions _options;
    private readonly TimeProvider _time;
    private readonly SecretRedactor _redactor;
    private readonly long _promptEstimate;
    private readonly long _startedAt;
    private readonly Dictionary<string, int> _kinds = new(StringComparer.Ordinal);
    private readonly StringBuilder _head = new();
    private readonly StringBuilder _tail = new();
    private int _pieces;

    /// <param name="promptTokenEstimate">The request's cost estimate, used as prompt tokens when no usage is reported.</param>
    public StreamCutTracker(TransportOptions options, TimeProvider time, SecretRedactor redactor, long promptTokenEstimate)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(redactor);
        _options = options;
        _time = time;
        _redactor = redactor;
        _promptEstimate = promptTokenEstimate;
        _startedAt = time.GetTimestamp();
    }

    /// <summary>True once a non-empty text or reasoning delta reached the consumer (PRV-015, PRV-055).</summary>
    public bool DeliveredOutput { get; private set; }

    /// <summary>True once the protocol's terminal event arrived; a clean close without it is <c>no_final</c>.</summary>
    public bool FinalSeen { get; private set; }

    public long BytesReceived { get; private set; }

    public int EventsReceived { get; private set; }

    public long GeneratedChars { get; private set; }

    public Usage? ReportedUsage { get; private set; }

    public void OnBytes(long totalBytes) => BytesReceived = totalBytes;

    /// <summary>Counts an event by kind; names are sanitized and at most 64 distinct are kept.</summary>
    public void OnEvent(string? kind)
    {
        EventsReceived++;
        var name = SanitizeKind(kind);
        if (!_kinds.ContainsKey(name) && _kinds.Count >= _options.CutMaxEventKinds)
        {
            name = OtherKind;
        }
        _kinds[name] = _kinds.GetValueOrDefault(name) + 1;
    }

    /// <summary>
    /// Records generated text. <paramref name="visible"/> marks text and reasoning deltas shown to
    /// the user; tool-call argument fragments count as generated but not as delivered.
    /// </summary>
    public void OnGenerated(string text, bool visible)
    {
        if (string.IsNullOrEmpty(text))
        {
            return; // PRV-055: empty deltas are not emitted and do not count.
        }
        _pieces++;
        GeneratedChars += text.Length;
        DeliveredOutput |= visible;
        var keep = _options.CutSnippetBytes + _options.CutRedactionMargin;
        if (_head.Length < keep)
        {
            _head.Append(text.AsSpan(0, Math.Min(text.Length, keep - _head.Length)));
        }
        _tail.Append(text);
        if (_tail.Length > keep)
        {
            _tail.Remove(0, _tail.Length - keep);
        }
    }

    public void OnUsage(Usage usage) => ReportedUsage = usage;

    public void OnFinal() => FinalSeen = true;

    /// <summary>
    /// PRV-056: a cut is a timeout, a transport failure or a bad response other than
    /// provider_error/throttled. HTTP errors, config errors and limits are not cuts.
    /// </summary>
    public static bool IsCut(ProviderError error) => error switch
    {
        ProviderError.Timeout or ProviderError.ConnectFailed => true,
        ProviderError.BadResponse { Kind: BadResponseKind.ProviderError or BadResponseKind.Throttled } => false,
        ProviderError.BadResponse => true,
        _ => false,
    };

    /// <summary>The diagnosis to emit before <paramref name="error"/> propagates, or null when it is not a cut.</summary>
    public CutDiagnosis? Diagnose(ProviderError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        if (!IsCut(error))
        {
            return null;
        }
        var top = _kinds.OrderByDescending(k => k.Value).ThenBy(k => k.Key, StringComparer.Ordinal)
            .Take(_options.CutTopEventKinds).Select(k => new EventKindCount(k.Key, k.Value)).ToArray();
        var (usage, estimated) = UsageForCost();
        return new CutDiagnosis(
            Reason(error),
            (long)_time.GetElapsedTime(_startedAt).TotalMilliseconds,
            BytesReceived,
            EventsReceived,
            top,
            GeneratedChars,
            // Redaction runs on the margin-wide buffers first; only then the edge is trimmed.
            _redactor.RedactAndTrim(_head.ToString(), _options.CutSnippetBytes, keepEnd: false),
            _redactor.RedactAndTrim(_tail.ToString(), _options.CutSnippetBytes, keepEnd: true),
            usage,
            estimated);
    }

    private (Usage? Usage, bool Estimated) UsageForCost()
    {
        if (ReportedUsage is not null)
        {
            return (ReportedUsage, false);
        }
        if (EventsReceived == 0)
        {
            return (null, false); // nothing arrived: no cost is recorded.
        }
        var perToken = Math.Max(1, _options.EstimateCharsPerToken);
        var completion = Math.Max((GeneratedChars + perToken - 1) / perToken, _pieces);
        return (new Usage(Clamp(_promptEstimate), Clamp(completion), 0, 0, null), true);
    }

    private static string Reason(ProviderError error) => error switch
    {
        ProviderError.Timeout => "timeout",
        ProviderError.ConnectFailed => BadResponseKind.Transport.ToCode(),
        ProviderError.BadResponse bad => bad.Kind.ToCode(),
        _ => "other",
    };

    private static string SanitizeKind(string? kind)
    {
        if (string.IsNullOrEmpty(kind))
        {
            return "message";
        }
        var clean = UnsafeKindChars().Replace(kind, string.Empty);
        if (clean.Length > 64)
        {
            clean = clean[..64];
        }
        return clean.Length == 0 ? OtherKind : clean;
    }

    private static uint Clamp(long value) => (uint)Math.Clamp(value, 0, uint.MaxValue);

    [GeneratedRegex("[^A-Za-z0-9_.-]")]
    private static partial Regex UnsafeKindChars();
}
