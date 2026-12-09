namespace Kodemancer.Core.Agents.Spill;

/// <summary>
/// LTP-031: every result is capped at 16 KiB and the results of one model response share 48 KiB.
/// Results smaller than the equal share stay whole; the rest is split again among the larger ones,
/// spare bytes to the first; each result gets at least min(1 KiB, its length). Initial values, to be
/// calibrated from spill events.
/// </summary>
public static class ResponseBudget
{
    public const int PerResultBytes = 16 * 1024;
    public const int PerResponseBytes = 48 * 1024;
    public const int MinShareBytes = 1024;

    public static int[] Allocate(IReadOnlyList<int> lengths, int perResult = PerResultBytes, int perResponse = PerResponseBytes)
    {
        ArgumentNullException.ThrowIfNull(lengths);
        var shares = new int[lengths.Count];
        var wants = lengths.Select(l => Math.Min(Math.Max(0, l), perResult)).ToArray();
        var open = Enumerable.Range(0, lengths.Count).ToList();
        long budget = perResponse;
        while (open.Count > 0)
        {
            var share = budget / open.Count;
            var small = open.Where(i => wants[i] <= share).ToList();
            if (small.Count == 0)
            {
                var spare = budget - (share * open.Count);
                foreach (var i in open)
                {
                    shares[i] = (int)share;
                }
                shares[open[0]] += (int)spare;
                break;
            }
            foreach (var i in small)
            {
                shares[i] = wants[i];
                budget -= wants[i];
                open.Remove(i);
            }
        }
        for (var i = 0; i < shares.Length; i++)
        {
            shares[i] = Math.Min(perResult, Math.Max(shares[i], Math.Min(MinShareBytes, Math.Max(0, lengths[i]))));
        }
        return shares;
    }
}
