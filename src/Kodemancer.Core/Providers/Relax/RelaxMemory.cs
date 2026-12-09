using System.Collections.Concurrent;

namespace Kodemancer.Core.Providers.Relax;

/// <summary>
/// What a (connection, model) pair refused earlier in this process (PRV-025, PRV-038, PRV-042): relax step
/// keys and a learned output limit. A new call starts with these applied, so a known refusal costs no
/// second 400. Session-only (in memory), as the rulebook's "remember per (endpoint, model)". Thread-safe.
/// </summary>
public sealed class RelaxLearned
{
    private readonly object _gate = new();
    private readonly HashSet<string> _steps = new(StringComparer.Ordinal);
    private int? _maxTokens;

    public IReadOnlySet<string> Steps
    {
        get
        {
            lock (_gate)
            {
                return new HashSet<string>(_steps, StringComparer.Ordinal);
            }
        }
    }

    /// <summary>PRV-038: the learned output limit; null when none.</summary>
    public int? MaxTokens
    {
        get
        {
            lock (_gate)
            {
                return _maxTokens;
            }
        }
    }

    public void Remember(string stepKey)
    {
        lock (_gate)
        {
            _steps.Add(stepKey);
        }
    }

    /// <summary>PRV-038: values below 1024 are never stored, and a learned value only goes down.</summary>
    public void RememberMaxTokens(int value)
    {
        if (value < RelaxText.MinLearnedMaxTokens)
        {
            return;
        }
        lock (_gate)
        {
            if (_maxTokens is not { } current || value < current)
            {
                _maxTokens = value;
            }
        }
    }
}

/// <summary>The process-wide registry of <see cref="RelaxLearned"/> per (connection, model).</summary>
public sealed class RelaxMemory
{
    private readonly ConcurrentDictionary<(string Connection, string Model), RelaxLearned> _pairs = new();

    /// <summary>The default registry shared by every backend of the process.</summary>
    public static RelaxMemory Shared { get; } = new();

    public RelaxLearned For(string connectionId, string model) => _pairs.GetOrAdd((connectionId, model), _ => new RelaxLearned());
}
