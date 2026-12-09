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
}
