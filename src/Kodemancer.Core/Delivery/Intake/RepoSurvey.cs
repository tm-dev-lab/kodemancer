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
/// M3-23, M3-35 (owner, 2026-12-11: show only what was spent, never an estimate): how big a repository is for the analysis,
/// from Git's file count only, and the person's own limit. No price is guessed before the click; the analysis has no limit
/// of its own (no limit by default), only the project's limit per feature when the person set one.
/// </summary>
public static class IntakeEstimate
{
    /// <summary>A repository over this many tracked files is analysed in parts.</summary>
    public const int LargeFiles = 5_000;

    /// <summary>A part with fewer files is not offered on its own.</summary>
    public const int MinPartFiles = 20;

    /// <summary>The parts offered for a large repository, biggest first.</summary>
    public const int MaxParts = 8;

    /// <summary>The limit of one analysis: the project's limit per feature when the person set one, else none.</summary>
    public static decimal? Cap(decimal? projectCap) => projectCap is { } c && c > 0 ? c : null;

    /// <summary>Too big to read at once: more tracked files than <see cref="LargeFiles"/>.</summary>
    public static bool IsLarge(int files) => files > LargeFiles;

    /// <summary>The parts worth offering on their own.</summary>
    public static IReadOnlyList<RepoPart> Offered(RepoSurvey survey)
    {
        ArgumentNullException.ThrowIfNull(survey);
        return survey.Parts.Where(p => p.Files >= MinPartFiles).Take(MaxParts).ToList();
    }
}
