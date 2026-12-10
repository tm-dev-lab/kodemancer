namespace Kodemancer.Core.Delivery.Review;

/// <summary>Path matching shared by the contract's demotion and the evidence check (DLV-055 suffix matching).</summary>
internal static class ReviewPaths
{
    /// <summary>Forward slashes, no leading <c>./</c>, no trailing <c>/</c>.</summary>
    public static string Normalize(string path)
    {
        var p = path.Trim().Replace('\\', '/').TrimEnd('/');
        while (p.StartsWith("./", StringComparison.Ordinal))
        {
            p = p[2..];
        }
        return p;
    }

    /// <summary><paramref name="full"/> ends with <paramref name="tail"/> on a segment boundary, ignoring case as Windows paths do.</summary>
    public static bool EndsWithSegments(string full, string tail) =>
        tail.Length > 0 && (full.Equals(tail, StringComparison.OrdinalIgnoreCase) || full.EndsWith("/" + tail, StringComparison.OrdinalIgnoreCase));
}
