namespace Kodemancer.Presentation;

/// <summary>An expected failure the app shows as a coded error state (premium bar 3: the code's text and one next action).</summary>
public sealed record PresentationError(string Code, string Detail)
{
    public override string ToString() => $"{Code}: {Detail}";
}

/// <summary>Stable codes of <see cref="PresentationError"/> and of the problems the projections report.</summary>
public static class PresentationCodes
{
    /// <summary>The folder is not a Git repository (or Git cannot open it).</summary>
    public const string NotAGitRepository = "not_a_git_repository";

    /// <summary>Git could not be read for a spec; its tasks are not shown as delivered.</summary>
    public const string GitUnreadable = "git_unreadable";

    /// <summary>DONE on disk without the integration commit (DLV-001): not delivered, the reconciler reopens it.</summary>
    public const string DoneWithoutCommit = "done_without_commit";

    /// <summary>The state names a task no task file has; it is left off the lane.</summary>
    public const string UnknownTask = "unknown_task";

    /// <summary>A planning spec folder has neither a readable spec nor planner progress.</summary>
    public const string NoSpec = "no_spec";

    /// <summary>The file watch could not start (missing or unreadable folder).</summary>
    public const string WatchFailed = "watch_failed";

    /// <summary>A reload threw; the error state shows it and the last good snapshot stays.</summary>
    public const string ReloadFailed = "reload_failed";

    /// <summary>
    /// M3-24 review F-02: a raise found the feature's recorded limit not below the new one (none, or changed since the flyout
    /// opened); nothing was saved, so a raise never lowers or adds a limit.
    /// </summary>
    public const string LimitNotRaised = "limit_not_raised";

    /// <summary>M3-09: the live spend tail could not read the spend log; the last totals stay and the code is shown.</summary>
    public const string SpendUnreadable = "spend_unreadable";
}
