namespace Kodemancer.Core.Providers.Transport;

/// <summary>
/// Structured notices the transport sends to the consumer while it waits (PRV-016, PRV-018,
/// PRV-020). They carry a code and parameters only, never remote text; the UI words them.
/// None of them marks output as delivered (PRV-055).
/// </summary>
public abstract record TransportNotice
{
    private protected TransportNotice()
    {
    }

    /// <summary>PRV-016: discard what was shown so far; bad-response retry <paramref name="Attempt"/> of <paramref name="Total"/>.</summary>
    public sealed record Retry(string ReasonCode, int Attempt, int Total) : TransportNotice;

    /// <summary>
    /// PRV-018: a throttle wait step. <paramref name="Label"/> is the sanitized provider code or
    /// <c>HTTP 429</c>; <paramref name="RemainingSeconds"/> is rounded up.
    /// </summary>
    public sealed record ThrottleWait(string Label, int RemainingSeconds, int Attempt, int Total) : TransportNotice;

    /// <summary>PRV-020: the pacer holds this request; shown only for waits over the notice threshold.</summary>
    public sealed record PaceWait(int Seconds) : TransportNotice;

    /// <summary>
    /// PRV-025: a 400 named an optional field and the request is resent without it. <paramref name="Step"/>
    /// is a stable step name (<c>cache_key</c>, <c>web_search</c>, <c>reasoning_summary</c>, <c>stream_usage</c>,
    /// <c>stream</c>, <c>effort</c>, <c>thinking</c>, <c>thinking_display</c>, <c>thinking_summary</c>,
    /// <c>max_tokens</c>, or <c>reasoning_include</c>).
    /// </summary>
    public sealed record Relaxed(string Step) : TransportNotice;
}
