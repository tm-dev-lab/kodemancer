using System.Text;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Git;

namespace Kodemancer.Presentation.Finish;

/// <summary>"README.md, the part you both changed" (gap3/SameFile 2): each side against the version both started from.</summary>
public sealed record SameFileDiff(SideChange Mine, SideChange Ai);

/// <summary>
/// M3-39: the same-file question as the Delivery page and Needs you show it: the engine's question (<see cref="SameFileState"/>),
/// the differences of each file while it is asked, and the feature's backups (for Restore). Read off the UI thread.
/// </summary>
/// <param name="Diffs">Per path, while asked; a binary file, a file one side removed or one too large to show has none.</param>
public sealed record SameFileQuestion(SameFileState State, IReadOnlyDictionary<string, SameFileDiff> Diffs)
{
    /// <summary>The largest file whose differences are shown.</summary>
    public const int MaxShownBytes = 512 * 1024;

    /// <summary>The question with its differences; reading a version that is gone leaves that file without them (never an error).</summary>
    public static SameFileQuestion Read(GitRepository git, string root, SameFileState q)
    {
        ArgumentNullException.ThrowIfNull(git);
        ArgumentNullException.ThrowIfNull(q);
        var diffs = new Dictionary<string, SameFileDiff>(StringComparer.Ordinal);
        if (q.Stage != SameFileStage.Asked)
            return new SameFileQuestion(q, diffs);
        var start = q.Source == SameFileSource.Committed && GitSameFile.MergeBase(git, q.Tip, q.BaseTip) is { IsSuccess: true } mb ? mb.Value : q.BaseTip;
        foreach (var f in q.Files.Where(f => f.CanJoin))
        {
            var mine = q.Source == SameFileSource.Uncommitted ? Working(root, f.Path) : Committed(git, q.BaseTip, f.Path);
            var ai = Committed(git, q.Tip, f.Path);
            var before = start is null ? string.Empty : Committed(git, start, f.Path) ?? string.Empty;
            if (mine is null || ai is null)
                continue;
            if (LineDiff.Side(before, mine) is { } m && LineDiff.Side(before, ai) is { } a)
                diffs[f.Path] = new SameFileDiff(m, a);
        }
        return new SameFileQuestion(q, diffs);
    }

    private static string? Working(string root, string path)
    {
        if (FileBackups.Target(root, path) is not { } full || !File.Exists(full))
            return null;
        try
        {
            var info = new FileInfo(full);
            return info.Length > MaxShownBytes ? null : Text(File.ReadAllBytes(full));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null; // being written right now: shown without its differences, the next read has them
        }
    }

    private static string? Committed(GitRepository git, string commit, string path) =>
        GitSameFile.Read(git, commit, path) is { IsSuccess: true, Value: { } file } && file.Bytes.Length <= MaxShownBytes ? Text(file.Bytes) : null;

    private static string? Text(byte[] bytes) => GitSameFile.IsBinary(bytes) ? null : new UTF8Encoding(false).GetString(bytes).TrimStart((char)0xFEFF);
}
