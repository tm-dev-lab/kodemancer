using System.Globalization;
using Kodemancer.Core.Models;
using Kodemancer.Presentation.Board;

namespace Kodemancer.Presentation.Shell;

/// <summary>A project the user opened, with when (S1, S2: "Up to 10, newest first").</summary>
public sealed record RecentProject(string Path, DateTimeOffset OpenedAt);

/// <summary>M3-05: the recent projects list in the app's data folder (<c>recent.json</c>), at most 10, newest first.</summary>
public sealed class RecentProjectsStore(string dataDir)
{
    public const string FileName = "recent.json";
    public const int Max = 10;

    private readonly string _file = Path.Combine(dataDir, FileName);

    public IReadOnlyList<RecentProject> Load() =>
        AppData.Read<List<RecentProject>>(_file, () => []).Value
            .Where(r => r.Path is { Length: > 0 })
            .OrderByDescending(r => r.OpenedAt)
            .Take(Max)
            .ToList();

    /// <summary>Moves <paramref name="path"/> to the top (one entry per folder, case-insensitive like Windows paths).</summary>
    public Result<IReadOnlyList<RecentProject>, PresentationError> Add(string path, DateTimeOffset when)
    {
        var full = System.IO.Path.GetFullPath(path);
        var list = Load().Where(r => !SamePath(r.Path, full)).Prepend(new RecentProject(full, when)).Take(Max).ToList();
        return Save(list);
    }

    public Result<IReadOnlyList<RecentProject>, PresentationError> Remove(string path) =>
        Save(Load().Where(r => !SamePath(r.Path, path)).ToList());

    private Result<IReadOnlyList<RecentProject>, PresentationError> Save(List<RecentProject> list)
    {
        var saved = AppData.Write(_file, list);
        return saved.IsSuccess ? list : saved.Error;
    }

    internal static bool SamePath(string a, string b) =>
        string.Equals(System.IO.Path.TrimEndingDirectorySeparator(a), System.IO.Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);
}

public enum RecentStatusTone
{
    /// <summary>Muted text, no badge ("No active feature").</summary>
    Plain,

    /// <summary>Warning badge ("012 running · 1 needs you").</summary>
    Attention,

    /// <summary>Error badge ("Folder not found", with Remove from list).</summary>
    Missing,
}

/// <summary>One row of the recent list as the start screen draws it (S2, S3).</summary>
public sealed record RecentProjectRow(string Name, string Path, string Status, RecentStatusTone Tone, string When)
{
    public bool IsMissing => Tone == RecentStatusTone.Missing;

    /// <summary>A missing folder cannot be opened; its row offers Remove from list instead (S2).</summary>
    public bool CanOpen => !IsMissing;

    /// <summary>What Narrator reads for Remove from list: the action and which project.</summary>
    public string RemoveName => ShellText.RemoveFromList + ", " + Name;

    /// <summary>What Narrator reads for the row's open button.</summary>
    public string AutomationName => ShellText.Join([Name, Path, Status, When]);

    /// <summary>The row for a project: its folder's state from a snapshot read (null while not read yet).</summary>
    public static RecentProjectRow From(RecentProject recent, bool folderExists, ProjectSnapshot? snapshot, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(recent);
        var name = System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(recent.Path));
        var when = FormatWhen(recent.OpenedAt, now);
        if (!folderExists)
            return new(name, recent.Path, ShellText.FolderNotFound, RecentStatusTone.Missing, when);
        var (status, tone) = snapshot is null ? (string.Empty, RecentStatusTone.Plain) : StatusOf(snapshot);
        return new(name, recent.Path, status, tone, when);
    }

    /// <summary>
    /// "Stuck · 1 needs you" (attention), "Building", "No active feature": the chip's words for the active feature, without
    /// its number (Simple first).
    /// </summary>
    public static (string Text, RecentStatusTone Tone) StatusOf(ProjectSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.Active is not { } lane)
        {
            // M3-22d: the chip's words for a feature that stopped on its own (gap4/BoardStopped), never "No active feature".
            if (StoppedLaneDisplay.Pick(null, snapshot.Parked) is { } stopped)
                return stopped.Answered ? (ShellText.StoppedGoesOnNext, RecentStatusTone.Plain) : (ShellText.StoppedNeedsYou, RecentStatusTone.Attention);
            return (ShellText.NoActiveFeature, RecentStatusTone.Plain);
        }
        var feature = TitleChip.StateWord(lane);
        var needs = snapshot.NeedsYou.Count;
        return needs > 0
            ? (ShellText.Join([feature, NeedsYouCount(needs)]), RecentStatusTone.Attention)
            : (feature, lane.Running?.Kind == RunningKind.Running ? RecentStatusTone.Plain : RecentStatusTone.Attention);
    }

    public static string NeedsYouCount(int count) => count.ToString(CultureInfo.InvariantCulture) + " needs you";

    /// <summary>"Today 14:02" for today, "8 Dec" this year, "8 Dec 2025" before (frames S2, S3).</summary>
    public static string FormatWhen(DateTimeOffset when, DateTimeOffset now)
    {
        var local = when.ToOffset(now.Offset);
        if (local.Date == now.Date)
            return "Today " + local.ToString("HH:mm", CultureInfo.InvariantCulture);
        return local.Year == now.Year
            ? local.ToString("d MMM", CultureInfo.InvariantCulture)
            : local.ToString("d MMM yyyy", CultureInfo.InvariantCulture);
    }
}
