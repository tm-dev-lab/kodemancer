using System.Globalization;
using Kodemancer.Core.Permissions;
using Kodemancer.Presentation.Shell;

namespace Kodemancer.Presentation.Intake;

/// <summary>M3-23: the words of the result page (gap2/IntakeResult), written for a person; codes sit behind Show details.</summary>
public static class ProfileText
{
    public static string Breadcrumb(string project) => project + " › About this project";

    public const string Title = "Here is what Kodemancer learned. Does it look right?";
    public const string LooksRight = "Looks right";
    public const string AskForChanges = "Ask for changes";

    public const string WhatItIs = "What it is";
    public const string Layout = "How it is laid out";
    public const string BuildAndTest = "How to build and test it";
    public const string Habits = "Habits it follows";
    public const string NotesTitle = "Notes from other AI tools";

    /// <summary>"Read as they are and never changed: AGENTS.md, CLAUDE.md and 3 rule files in .cursor/rules."</summary>
    public static string NotesLine(IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var names = paths.GroupBy(p => p.Contains('/', StringComparison.Ordinal) ? p[..p.LastIndexOf('/')] : "")
            .SelectMany(g => g.Key.Length == 0 || g.Count() == 1 ? g.ToList() : [IntakeText.N(g.Count()) + " rule files in " + g.Key])
            .ToList();
        return "Read as they are and never changed: " + IntakeText.And(names) + ".";
    }

    public const string NoSteps = "No build or test command was found in the project's own files.";
    public const string Details = "Show details · the full file and its sources";
    public const string FileLabel = ".kodemancer/project.md";

    public static string PartLine(string folder) => "About the part in " + folder + " only.";

    /// <summary>Review F-03: an analysis on a model with no price says so, never "cost $0.00".</summary>
    public static string Finished(int seconds, decimal usd, bool priced = true) =>
        "Finished in " + Duration(seconds) + " · " + (priced ? "cost " + ShellText.Usd(usd) : "cost not known: this AI service has no price list");

    public static string Duration(int seconds) => seconds < 60
        ? seconds.ToString(CultureInfo.InvariantCulture) + " s"
        : (seconds / 60).ToString(CultureInfo.InvariantCulture) + " min " + (seconds % 60).ToString(CultureInfo.InvariantCulture) + " s";

    public const string Checked = "You checked this summary.";

    public const string OneQuestion = "One question";

    public static string Option(string text, bool recommended) => recommended ? text + " (recommended)" : text;

    // M3-35 (audit C22): one confirmation. Looks right includes the safe commands (a statement, not a second question); the
    // commands, the box to leave them out and the ones not offered (with their codes) sit behind Show the commands.
    /// <summary>M3-35: what Looks right does about the commands; review F3: it follows the (folded) box.</summary>
    public static string CommandsTitle(int count, bool allow = true) => count switch
    {
        0 => "The AI asks before it runs any command",
        _ when !allow => "Looks right does not add the commands; the AI asks before it runs them",
        1 => "Looks right also lets the AI run 1 safe command without asking",
        _ => "Looks right also lets the AI run " + IntakeText.N(count) + " safe commands without asking",
    };

    public const string CommandsBody = "Only these commands, exactly as listed. You can change this later in Settings.";

    public static string AllowThese(int count) => count == 1 ? "Yes, allow this one" : "Yes, allow these " + IntakeText.N(count);

    public const string ShowCommands = "Show the commands";

    // Review F-01: a proposed command that is not offered, said with its reason (the code sits under it).
    public const string RefusedTitle = "Not offered, the AI asks first";

    public static string Refused(string code, string program) => code switch
    {
        ProposedCommandCodes.AnyProgram => "A wildcard in the program's name would let the AI run any program.",
        ProposedCommandCodes.RunsAnyCode => "This would let " + program + " run any code.",
        ProposedCommandCodes.Privilege => "This needs administrator rights.",
        ProposedCommandCodes.AnySubcommand => "This would let the AI run any " + program + " command, publishing and installing included.",
        ProposedCommandCodes.Deletes => "This deletes files.",
        ProposedCommandCodes.Network => "This reaches the internet.",
        ProposedCommandCodes.Deploys => "This deploys, applies or deletes something outside the project.",
        _ => "This can publish, push or change settings outside the project.",
    };

    // Saving (no frame: one plain line and the code).
    public const string NotSaved = "Your answer could not be saved. Nothing else changed.";

    public static string CommandsNotSaved(int count) => count == 1
        ? "Your answer was saved, but 1 command could not be added to the project's list."
        : "Your answer was saved, but " + IntakeText.N(count) + " commands could not be added to the project's list.";

    public const string CommandsDamaged = "The project's command list cannot be read, so no command was added. Fix it in Settings.";

    // The file cannot be read.
    public const string UnreadableTitle = "This summary cannot be read";
    public const string UnreadableBody = "It may have been changed by hand. Analyze the project again from the Board to write a new one.";
    public const string MissingTitle = "There is no summary yet";
    public const string MissingBody = "Analyze the project from the Board first.";
    public const string BackToBoard = "Back to the board";

    // Ask for changes: the conversation (owner Q4: the summary is changed only by asking).
    public const string ChatTitle = "What should change?";
    public const string ChatHint = "Say it in your own words. The AI reads the project again where it needs to and rewrites the summary.";
    public const string ChatPlaceholder = "For example: the database tests also need the test server running";
    public const string Send = "Send";
    public const string Close = "Close";
    public const string Changing = "Changing the summary…";
    public const string Changed = "The summary was updated. Check it again.";
    public const string NotChanged = "The summary was not changed.";
    public const string Stop = "Stop";
}
