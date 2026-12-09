namespace Kodemancer.Core.Providers.Transport;

/// <summary>Request and token ceilings per pacing window.</summary>
public sealed record PaceCeilings(long Requests, long Tokens);

/// <summary>
/// Ceilings learned from throttles (PRV-021): 70% of what the last window held, minimum 1. Every
/// 5 min without a new throttle they grow 25% (rounded up); once both exceed twice the observation
/// they are discarded. A new throttle recalculates them. Not thread-safe; the pacer locks.
/// </summary>
internal sealed class LearnedCeilings(TransportOptions options)
{
    private PaceCeilings? _base;
    private PaceCeilings? _observed;
    private DateTimeOffset _learnedAt;

    public void Learn(DateTimeOffset now, long requests, long tokens)
    {
        _observed = new PaceCeilings(requests, tokens);
        _base = new PaceCeilings(Fraction(requests), Fraction(tokens));
        _learnedAt = now;
    }

    /// <summary>The ceilings in force at <paramref name="now"/>, or null when none are learned.</summary>
    public PaceCeilings? Current(DateTimeOffset now)
    {
        if (_base is null || _observed is null)
        {
            return null;
        }
        var steps = options.LearnedRelaxInterval > TimeSpan.Zero
            ? (long)Math.Floor((now - _learnedAt) / options.LearnedRelaxInterval)
            : 0;
        var requests = _base.Requests;
        var tokens = _base.Tokens;
        for (var i = 0L; i < steps; i++)
        {
            requests = Grow(requests);
            tokens = Grow(tokens);
            if (requests > options.LearnedDiscardMultiple * _observed.Requests
                && tokens > options.LearnedDiscardMultiple * _observed.Tokens)
            {
                _base = null;
                _observed = null;
                return null;
            }
        }
        return new PaceCeilings(requests, tokens);
    }

    private long Fraction(long observed) => Math.Max(1, (long)Math.Floor(observed * options.LearnedCeilingFraction));

    private long Grow(long value) => (long)Math.Ceiling(value * options.LearnedRelaxFactor);
}
