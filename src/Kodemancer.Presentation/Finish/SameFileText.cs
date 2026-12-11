using System.Globalization;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Runner;

namespace Kodemancer.Presentation.Finish;

/// <summary>
/// M3-39: every word of "you and the AI changed the same file" (gap3/SameFile 1-7, as approved). The AI speaks as "I"; the person's
/// version is "yours", the feature's "mine" ("the AI's" on the buttons). Codes are behind Show details, never in a sentence.
/// </summary>
public static class SameFileText
{
    // Frames 1 and 3: the question.
    public static string Question(IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return paths.Count == 1
            ? $"You changed {paths[0]} while I was working, and I changed it too."
            : $"You changed {Count(paths.Count)} files while I was working, and I changed them too.";
    }

    public const string WhichOne = "Which version should go into your project? Nothing is lost: the version you don't keep is saved in a backup you can restore.";

    public const string WhichMany = "Which versions should go into your project? Nothing is lost: every version you don't keep is saved in a backup you can restore.";

    /// <summary>Frame 7: added under the question when the feature runs on its own.</summary>
    public const string AutonomousNever = "Autonomous never chooses this for you, because it is your work.";

    public const string JoinBoth = "Join both";

    public const string KeepMine = "Keep mine";

    public const string KeepAi = "Keep the AI's";

    public const string Recommended = "Recommended";

    /// <param name="checks">The feature has a final check (without one, nothing is checked again and the words never say so).</param>
    public static string JoinHint(int files, bool checks = true) => (files == 1
        ? "Join both: I combine your change and mine"
        : $"Join both: I combine your change and mine in all {Count(files)} files") + (checks ? ", then check every goal again." : ".");

    /// <summary>A file Join both cannot take (binary, or one side removed it): only the two versions are offered.</summary>
    public const string CannotJoin = "This file can't be joined. Keep one of the two versions.";

    /// <summary>Some file of several cannot be joined: the one choice for all is Keep mine or Keep the AI's.</summary>
    public const string SomeCannotJoin = "One of these files can't be joined, so keep one version, or choose for each file.";

    public const string SeeDifferences = "See the differences";

    public const string ShowPerFile = "Show details · choose for each file";

    public const string HidePerFile = "Hide details · choose for each file";

    public const string UseTheseChoices = "Use these choices";

    public const string ThenCheckAgain = "Then I check every goal again.";

    /// <summary>Under "Use these choices": empty when the feature has no final check.</summary>
    public static string ThenCheck(bool checks) => checks ? ThenCheckAgain : string.Empty;

    // Frame 2: the differences.
    public static string DiffHeading(string path) => $"{path}, the part you both changed";

    public const string YourChange = "Your change";

    public const string AiChange = "The AI's change";

    public const string AddedTag = "added";

    public const string RemovedTag = "removed";

    /// <summary>"Join both keeps your new line and my 3 new lines." (counts, never a guess at what they mean).</summary>
    public static string JoinKeeps(SameFileDiff diff)
    {
        ArgumentNullException.ThrowIfNull(diff);
        return $"Join both keeps your {Change(diff.Mine)} and my {Change(diff.Ai)}.";
    }

    private static string Change(SideChange side) => side.Added switch
    {
        0 => "change",
        1 => "new line",
        var n => $"{Count(n)} new lines",
    };

    // The feature's card while it waits (frames 1-4) and while the answer is applied (frame 5).
    public static string IsReady(string title) => $"{title} is ready";

    public const string WaitingForYou = "Waiting for you";

    public const string WaitingBody = "Every goal is met. It goes into your project as soon as you answer the question on the right.";

    /// <summary>The same, for a feature with no final check (no goal was checked as a whole).</summary>
    public const string WaitingBodyNoCheck = "The work is finished. It goes into your project as soon as you answer the question on the right.";

    public static string Waiting(bool checks) => checks ? WaitingBody : WaitingBodyNoCheck;

    public const string Delivering = "Delivering";

    public static string DeliveringBody(SameFileState q, bool checks = true)
    {
        ArgumentNullException.ThrowIfNull(q);
        if (!checks)
            return "The work is finished. It goes into your project with your choice.";
        var joins = q.Files.Count(f => f.Choice == SameFileChoice.Join);
        if (joins > 0)
            return joins == 1 && q.Files.Count == 1
                ? "Every goal is met. It goes into your project once the joined file passes every check."
                : "Every goal is met. It goes into your project once the joined files pass every check.";
        return q.ChecksAgain
            ? "Every goal is met. It goes into your project once your choice passes every check."
            : "Every goal is met. It goes into your project now, as it was proven.";
    }

    // Frame 5: the answer being applied.
    public static string Applying(SameFileState q, bool checks = true)
    {
        ArgumentNullException.ThrowIfNull(q);
        if (!checks)
            return OneChoice(q) switch
            {
                SameFileChoice.Join => "Joining your change with mine…",
                SameFileChoice.KeepMine => "Putting your version in…",
                SameFileChoice.KeepAi => "Putting my version into your project…",
                _ => "Using your choices…",
            };
        return OneChoice(q) switch
        {
            SameFileChoice.Join => "Joining your change with mine… then checking every goal again",
            SameFileChoice.KeepMine => "Putting your version in… then checking every goal again",
            SameFileChoice.KeepAi when q.ChecksAgain => "Putting my version in… then checking every goal again",
            SameFileChoice.KeepAi => "Putting my version into your project…",
            _ => "Using your choices… then checking every goal again",
        };
    }

    public static string YouChose(SameFileState q)
    {
        ArgumentNullException.ThrowIfNull(q);
        var chose = OneChoice(q) is { } one ? $"You chose {Label(one)} for {Names(q)}." : "You chose for each file.";
        return chose + " You can keep working; nothing else in your project is touched.";
    }

    public static string StepSaved(SameFileState q)
    {
        ArgumentNullException.ThrowIfNull(q);
        if (q.Files.Count > 1)
            return "Every version you don't keep is saved in a backup";
        return q.Files[0].Choice == SameFileChoice.KeepMine
            ? $"My version of {q.Files[0].Path} is saved in a backup"
            : $"Your version of {q.Files[0].Path} is saved in a backup";
    }

    public static string StepJoining(SameFileState q)
    {
        ArgumentNullException.ThrowIfNull(q);
        var joined = q.Files.Where(f => f.Choice == SameFileChoice.Join).ToList();
        return joined.Count == 1 ? $"Joining both changes in {joined[0].Path}" : $"Joining both changes in {Count(joined.Count)} files";
    }

    public const string StepChecking = "Checking every goal again";

    public const string StepPutting = "Putting it into your project";

    /// <summary>The answer is saved but its run did not start (one already runs, or the project is paused).</summary>
    public const string NotStartedYet = "Your answer is saved. It is used as soon as the feature can run again.";

    public const string GoOn = "Go on";

    // Frame 6: delivered with the answer.
    public static string DeliveredLede(SameFileState q, bool checks = true)
    {
        ArgumentNullException.ThrowIfNull(q);
        var what = OneChoice(q) switch
        {
            SameFileChoice.Join => $"I joined your change and mine in {Names(q)}",
            SameFileChoice.KeepMine => $"I used your version of {Names(q)}",
            SameFileChoice.KeepAi => $"I kept my version of {Names(q)}",
            _ => $"I used your choices for {Count(q.Files.Count)} files",
        };
        return what + (q.ChecksAgain && checks ? " and checked every goal again. " : ". ") + FinishText.NothingPushed;
    }

    /// <summary>"Your version of README.md is saved in a backup — " before the Restore link.</summary>
    public static string SavedInBackup(FileBackup backup)
    {
        ArgumentNullException.ThrowIfNull(backup);
        return $"{Whose(backup)} of {backup.Path} is saved in a backup — ";
    }

    public const string Restore = "Restore";

    /// <summary>Narrator's name for the Restore link.</summary>
    public static string RestoreName(FileBackup backup)
    {
        ArgumentNullException.ThrowIfNull(backup);
        return $"Restore {backup.Kind switch { BackupKind.Ai => "my", BackupKind.Staged => "your staged", _ => "your" }} version of {backup.Path}";
    }

    public static string Restored(FileBackup backup)
    {
        ArgumentNullException.ThrowIfNull(backup);
        return $"{Whose(backup)} of {backup.Path} is back in your project.";
    }

    public const string RestoreFailed = "The backup could not be put back. Nothing was changed.";

    public const string RestoreDamaged = "This backup no longer reads back exactly, so it was not put back. Nothing was changed.";

    // Asked again, and answers that were not saved.
    public static string AskedAgain(string code) => code switch
    {
        SameFileCodes.Changed => "Your files changed after you answered, so nothing was changed. Choose again.",
        SameFileCodes.JoinFailed => "I could not join the two changes, so nothing was changed. Choose again.",
        SameFileCodes.JoinUnavailable => "No AI service is ready to join the two changes, so nothing was changed. Choose again.",
        SameFileCodes.JoinWithheld => "A version seems to hold a password or key, so I did not send it to the AI and nothing was changed. Keep one version.",
        SameFileCodes.JoinTooLarge => "This file is too large to join, so nothing was changed. Keep one version.",
        SameFileCodes.JoinNotText => "This file is not plain text I can join, so nothing was changed. Keep one version.",
        _ => "Your answer could not be used, so nothing was changed. Choose again.",
    };

    public const string AnswerChanged = "Your files changed while you were choosing. Look at the question again.";

    public const string AnswerNotSaved = "Your answer was not saved. Nothing was changed.";

    // Needs you (frame 7).
    public const string NeedsYouTitle = "You and the AI changed the same file";

    public static string NeedsYouNav(IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return paths.Count == 1 ? $"Same file changed · {paths[0]}" : $"Same files changed · {Count(paths.Count)} files";
    }

    /// <summary>The row's mark before the feature and the wait (the work is finished; it is not paused).</summary>
    public const string ReadyWaits = "ready, waits for you";

    public const string DeliveryCrumb = "Delivery";

    public static string Label(SameFileChoice choice) => choice switch
    {
        SameFileChoice.Join => JoinBoth,
        SameFileChoice.KeepMine => KeepMine,
        _ => KeepAi,
    };

    /// <summary>The one choice every file got, or null when they differ.</summary>
    public static SameFileChoice? OneChoice(SameFileState q)
    {
        ArgumentNullException.ThrowIfNull(q);
        var choices = q.Files.Select(f => f.Choice).Distinct().ToList();
        return choices is [{ } one] ? one : null;
    }

    private static string Whose(FileBackup backup) => backup.Kind switch
    {
        BackupKind.Ai => "My version",
        BackupKind.Staged => "Your staged version",
        _ => "Your version",
    };

    private static string Names(SameFileState q) => q.Files.Count == 1 ? q.Files[0].Path : Count(q.Files.Count) + " files";

    private static string Count(int n) => n.ToString(CultureInfo.InvariantCulture);
}
