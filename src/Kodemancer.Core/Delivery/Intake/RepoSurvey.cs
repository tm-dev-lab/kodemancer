using Kodemancer.Core.Catalog;
using Kodemancer.Core.Git;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Delivery.Intake;

/// <summary>A top folder of the repository and how many tracked files it holds.</summary>
public sealed record RepoPart(string Folder, int Files);

/// <summary>
/// M3-23: the repository as Git tracks it at HEAD: the file count (without <c>.kodemancer/</c>) and its top folders by size.
/// Read from Git's file list only, never from file names that would mean a stack (principle 8): "has code" is "has tracked
/// files", and the parts of a monorepo are its top folders.
/// </summary>
public sealed record RepoSurvey(string Head, int Files, IReadOnlyList<RepoPart> Parts)
{
    /// <summary>Files in the whole repository, or in one part.</summary>
    public int FilesIn(string? focus) =>
        focus is null ? Files : Parts.FirstOrDefault(p => string.Equals(p.Folder, focus.Trim('/'), StringComparison.Ordinal))?.Files ?? 0;

    public static Result<RepoSurvey, GitError> Read(GitRepository repo)
    {
        ArgumentNullException.ThrowIfNull(repo);
        var head = GitTreeReader.Head(repo);
        if (!head.TryGetValue(out var sha))
            return head.Error;
        var files = GitTreeReader.Files(repo, sha);
        if (!files.TryGetValue(out var paths))
            return files.Error;
        var tracked = paths.Where(p => !p.StartsWith(DeliveryPaths.FolderName + "/", StringComparison.Ordinal)).ToList();
        var parts = tracked.Where(p => p.Contains('/', StringComparison.Ordinal))
            .GroupBy(p => p[..p.IndexOf('/', StringComparison.Ordinal)], StringComparer.Ordinal)
            .Select(g => new RepoPart(g.Key, g.Count()))
            .OrderByDescending(p => p.Files).ThenBy(p => p.Folder, StringComparer.Ordinal).ToList();
        return new RepoSurvey(sha, tracked.Count, parts);
    }
}

/// <summary>
/// M3-23: what an analysis is expected to cost, from the file count and the Deep model's catalog price only: no model call
/// (an open project never spends, owner). The figures are rough on purpose ("about $1"); the hard limit is the cap, enforced
/// by the loop's budget. An unpriced model has no estimate (M3-27: shown as unknown, never as $0 spent).
/// </summary>
public static class IntakeEstimate
{
    /// <summary>The analysis' own limit (gap2/Intake: "never more than $2.00"); a smaller project limit wins.</summary>
    public const decimal DefaultCapUsd = 2.00m;

    /// <summary>Input read in a session that grows with what was read: a base plus a share per tracked file.</summary>
    public const int BaseInputTokens = 120_000;

    public const int InputTokensPerFile = 100;

    public const int OutputTokens = 12_000;

    /// <summary>Without a price, a repository over this many files is analysed in parts.</summary>
    public const int LargeFiles = 5_000;

    /// <summary>The top of a range is the estimate times this (gap2/IntakeEdges B: "$5 – $8").</summary>
    public const decimal HighFactor = 1.6m;

    /// <summary>A part with fewer files is not offered on its own.</summary>
    public const int MinPartFiles = 20;

    /// <summary>The parts offered for a large repository, biggest first.</summary>
    public const int MaxParts = 8;

    public static decimal? Usd(int files, ModelPricing? pricing)
    {
        if (pricing is null)
            return null;
        var input = BaseInputTokens + (long)InputTokensPerFile * Math.Max(0, files);
        return Math.Round(pricing.Price(new Usage((uint)Math.Min(input, uint.MaxValue), OutputTokens, 0, 0, null)).Amount, 2);
    }

    /// <summary>About how long it takes, in whole minutes (at least one).</summary>
    public static int Minutes(int files) => Math.Max(1, (int)Math.Round(1 + (Math.Max(0, files) / 1000.0), MidpointRounding.AwayFromZero));

    /// <summary>The limit of one analysis: <see cref="DefaultCapUsd"/>, or the project's limit per feature when smaller.</summary>
    public static decimal Cap(decimal? projectCap) => projectCap is { } c && c > 0 && c < DefaultCapUsd ? c : DefaultCapUsd;

    /// <summary>Too big to read at once: the whole would cost more than the cap (or, unpriced, has too many files).</summary>
    public static bool IsLarge(int files, decimal? usd, decimal cap) => usd is { } u ? u > cap : files > LargeFiles;

    /// <summary>The parts worth offering on their own.</summary>
    public static IReadOnlyList<RepoPart> Offered(RepoSurvey survey)
    {
        ArgumentNullException.ThrowIfNull(survey);
        return survey.Parts.Where(p => p.Files >= MinPartFiles).Take(MaxParts).ToList();
    }
}
