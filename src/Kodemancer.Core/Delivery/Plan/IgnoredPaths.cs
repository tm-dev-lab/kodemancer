using Kodemancer.Core.Tools.Files;

namespace Kodemancer.Core.Delivery.Plan;

/// <summary>
/// M3-22c: paths a plan may mention without them being in a task's scope, because no task writes them by hand: build and
/// package outputs (a small generic list) and whatever the project's root <c>.gitignore</c> ignores (RPL-031).
/// </summary>
public sealed class IgnoredPaths
{
    /// <summary>
    /// Stack-neutral output folder names only (BLUEPRINT principle 8: no per-stack lists); a plan for an empty repository has no
    /// .gitignore yet, and these cover the owner's case. Tool-specific output (caches, framework folders) comes from the project's
    /// .gitignore.
    /// </summary>
    private static readonly string[] GenericOutputs = ["dist", "build", "out", "bin", "obj", "node_modules", "target", "coverage"];

    private readonly IReadOnlyList<(string Pattern, bool Anchored)> _patterns;

    private IgnoredPaths(IEnumerable<string> lines) => _patterns = [.. lines.Select(Normalize).OfType<(string, bool)>()];

    /// <summary>The generic output folders only (no project file read).</summary>
    public static IgnoredPaths Generic { get; } = new(GenericOutputs);

    /// <summary>The generic list plus the lines of a <c>.gitignore</c> (comments, negations and blank lines skipped).</summary>
    public static IgnoredPaths From(IEnumerable<string> gitIgnoreLines)
    {
        ArgumentNullException.ThrowIfNull(gitIgnoreLines);
        return new([.. GenericOutputs, .. gitIgnoreLines]);
    }

    /// <summary>The generic list plus the repository's root <c>.gitignore</c>, when it can be read; an unreadable one adds nothing.</summary>
    public static IgnoredPaths ForRepository(string repoRoot)
    {
        ArgumentException.ThrowIfNullOrEmpty(repoRoot);
        var file = Path.Combine(repoRoot, ".gitignore");
        try
        {
            if (!File.Exists(file) || new FileInfo(file).Length > 256 * 1024)
                return Generic;
            return From(File.ReadAllLines(file));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Generic; // advisory only (RPL-031): the generic list still applies
        }
    }

    /// <summary>True when <paramref name="path"/> (repository-relative, <c>/</c>-joined, a folder ends in <c>/</c>) is ignored output.</summary>
    public bool Contains(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var p = path.Replace('\\', '/').Trim('/');
        if (p.Length == 0)
            return false;
        var segments = p.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var ignoreCase = OperatingSystem.IsWindows();
        foreach (var (pattern, anchored) in _patterns)
        {
            if (!anchored && segments.Any(s => Permissions.GlobPattern.IsMatch(pattern, s, ignoreCase)))
                return true;
            if (anchored && (Glob.IsMatch(pattern, p, ignoreCase) || Glob.IsMatch(pattern + "/**", p, ignoreCase)))
                return true;
        }
        return false;
    }

    private static (string, bool)? Normalize(string line)
    {
        var t = line.Trim();
        if (t.Length == 0 || t.StartsWith('#') || t.StartsWith('!'))
            return null;
        var anchored = t.TrimEnd('/').Contains('/', StringComparison.Ordinal);
        t = t.Trim('/');
        return t.Length == 0 || t == "*" || t == "**" ? null : (t, anchored);
    }
}
