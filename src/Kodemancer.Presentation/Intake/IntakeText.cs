using System.Globalization;
using Kodemancer.Core.Delivery.Intake;
using Kodemancer.Core.Git;
using Kodemancer.Presentation.Settings;
using Kodemancer.Presentation.Shell;

namespace Kodemancer.Presentation.Intake;

/// <summary>
/// M3-23: every word of the project intake, as gap2/Intake, IntakeResult and IntakeEdges draw them, in the owner's plain
/// vocabulary (AI service, the AI, spending limit). Codes are not here; they sit behind Show details as they are.
/// </summary>
public static class IntakeText
{
    // Offer (gap2/Intake).
    public static string OfferTitle(string project) => "Let Kodemancer get to know " + project + " first";

    public const string OfferBody =
        "It reads your code once and writes a short summary: what the project is, how to build and test it, and the habits it follows. "
        + "Every plan uses that summary. Your code is not changed.";

    // M3-35 (owner, 2026-12-11): no time or cost is guessed before the click; only what was spent is shown, while it reads.
    public const string StopAnyTime = "You can stop it at any time";
    public const string SpendShown = "you see what it spends while it reads";
    public const string SpendShownLimit = "it stops at your spending limit of ";

    public static string StopSub(decimal? limit) => limit is { } l ? SpendShownLimit + ShellText.Usd(l) : SpendShown;

    public const string PriceUnknown = "Cost not known";
    public const string PriceUnknownSub = "this AI service has no price list";
    public const string PriceNoServiceSub = "it needs an AI service first";

    public const string NotesTile = "Also reads your notes for other AI tools";
    public const string NotesTileNone = "No notes for other AI tools here";
    public const string NotesTileNoneSub = "it reads the project's own guides";

    public static string NotesTileSub(IReadOnlyList<AgentNote> notes) => Names(notes) + ", as they are";

    public const string Analyze = "Analyze project";
    public const string Skip = "Skip, plan a feature";
    public const string ShowDetails = "Show details";
    public const string HideDetails = "Hide details";
    public const string OfferDetails = "Show details · model, files and steps";

    public static string DetailModel(string? model, string? connection) =>
        model is null ? "No AI service is ready to analyze yet." : "Reads with " + model + (connection is null ? "" : " (" + connection + ")") + ", the AI used for planning.";

    public static string DetailFiles(int files) => N(files) + (files == 1 ? " file" : " files") + " tracked by Git. It writes .kodemancer/project.md and nothing else.";

    public const string DetailSteps = "Steps: list the files, find how it builds and tests, read your notes, read the code folder by folder, write the summary.";

    public static string DirtyLine(int files) =>
        N(files) + (files == 1 ? " file has" : " files have") + " changes you have not saved in Git. The analysis reads them as they are.";

    public const string NothingHereYet = "Nothing here yet. Your features will appear on this board once you plan the first one.";
    public const string NewToKodemancer = "new to Kodemancer";

    // No AI service (gap2/Intake inset).
    public const string NeedsService = "Analyzing and planning need an AI service. You can look around without one.";
    public const string ConnectService = "Connect an AI service";

    // Checklist (gap2/Intake, right).
    public const string ChecklistTitle = "Before the first feature";
    public const string StepConnect = "Connect an AI service";
    public const string StepConnectDone = "Ready to use";
    public const string StepConnectNeeded = "Needed to analyze and plan";

    public static string StepConnectWorks(string connection) => connection + " works";

    public const string StepOpen = "Open a project folder";

    public static string StepOpenSub(string name, string root) => name + " · " + root;

    public const string StepAnalyze = "Analyze the project or plan a feature";
    public const string StepAnalyzeSub = "Recommended for a project that already has code.";
    public const string StepCheck = "Check what Kodemancer learned";
    public const string StepCheckSub = "Then plan the first feature.";
    public const string OpenSummary = "Open the summary";

    // A summary is written and waits to be checked (no frame: the checklist's third step, opened from the Board).
    public const string ReviewTitle = "Kodemancer wrote a summary of this project";
    public const string ReviewBody = "Check it before the first plan uses it. You can ask for changes in your own words.";

    /// <summary>
    /// What the ended analysis cost (review F-03). A model with no price says the cost is not known (M3-27; M3-35: the model is
    /// named behind Show details, by <see cref="EndedNoPrice"/>); a run that ended without telling its spend says so, with the least
    /// it reported; only a priced run that reported nothing says nothing was spent.
    /// </summary>
    public static string EndedCost(decimal? usd, bool unpriced, decimal reported)
    {
        if (unpriced)
            return CostNotKnown + ".";
        if (usd is not { } spent)
            return reported > 0m ? "At least " + ShellText.Usd(reported) + " was spent; the full amount is not known." : "What was spent is not known.";
        return spent > 0m ? "Spent " + ShellText.Usd(spent) + "." : "Nothing was spent.";
    }

    /// <summary>M3-35 review F2: the ended analysis' details name the model with no price ("No price found for m on c; …").</summary>
    public static string? EndedNoPrice(bool unpriced, string? model, string? connection) =>
        unpriced && model is { } m ? ModelsText.NoPriceFound(m, connection ?? "this AI service") : null;

    /// <summary>"Cost not known: this AI service has no price list" (the offer's own words, as one line).</summary>
    public const string CostNotKnown = PriceUnknown + ": " + PriceUnknownSub;

    // Progress (gap2/Intake inset).
    public static string RunTitle(string project) => "Getting to know " + project;

    /// <summary>"1:52 · $0.41 spent", with ", limit $15.00" only when the person set a limit (M3-35).</summary>
    public static string RunStatus(TimeSpan elapsed, decimal usd, decimal? cap, bool priced) =>
        Clock(elapsed) + " · " + (priced ? ShellText.Usd(usd) + " spent" + (cap is { } c ? ", limit " + ShellText.Usd(c) : "") : "price not known");

    public const string RunFoot = "You can keep working. If you stop, what was read is kept.";
    public const string Stop = "Stop";

    public static string Step(IntakeStep step, bool done) => step switch
    {
        IntakeStep.ListFiles => done ? "Listed the project's files" : "Listing the project's files",
        IntakeStep.FindBuild => done ? "Found how it builds and tests" : "Finding how it builds and tests",
        IntakeStep.ReadNotes => done ? "Read your notes for other AI tools" : "Reading your notes for other AI tools",
        IntakeStep.ReadCode => done ? "Read the code, folder by folder" : "Reading the code, folder by folder",
        _ => done ? "Wrote the summary for you to check" : "Write the summary for you to check",
    };

    // The analysis ended without a summary (no frame: the state panel's words).
    public const string StoppedTitle = "The analysis was stopped";
    public const string StoppedBody = "What was read is kept. Analyze again to finish the summary.";
    public const string LimitTitle = "The analysis was stopped by your spending limit";
    public const string LimitBody = "What was read is kept. Analyze again to go on, or raise the limit in Settings.";
    public const string FailedTitle = "The analysis did not finish";
    public const string FailedBody = "Nothing in your project changed. Try again, or use another AI service in Settings.";

    /// <summary>M3-35: the analysis ran out of steps before writing the summary, on a project that offers parts.</summary>
    public const string OutOfStepsBody = "Nothing in your project changed. The project may be too big to read at once: analyze one part at a time, or try again.";
    public const string AnalyzeAgain = "Analyze again";

    // Large repository (gap2/IntakeEdges B).
    public static string LargeTitle(int files, int parts) => "This is a big project: " + N(files) + " files in " + N(parts) + " parts";

    public const string LargeBody = "Choose the part you want to work on. The rest is read only when a task needs it.";

    public static string PartFiles(int files) => N(files) + " files";

    public const string Everything = "Everything";

    public static string EverythingParts(int parts) => N(parts) + " parts";

    public static string AnalyzePart(string part) => "Analyze " + part;

    // Git states (gap2/IntakeEdges C).
    public static string GitTitle(string code) => code switch
    {
        GitHealthCodes.NoCommits => "This project has no saved versions yet",
        GitHealthCodes.DetachedHead => "You are not on a branch",
        GitHealthCodes.MergeInProgress => "A merge is not finished in this project",
        GitHealthCodes.RebaseInProgress => "A rebase is not finished in this project",
        _ => "A Git operation is not finished in this project",
    };

    // M3-35: plain words, no "your Git tool"; Kodemancer still never changes the person's history for them.
    public static string GitBody(string code) => code switch
    {
        GitHealthCodes.NoCommits => "Save a first version of your code, then press Check again. Kodemancer does not change your project's history for you.",
        GitHealthCodes.DetachedHead => "Go back to a branch of your project, then press Check again. Kodemancer does not change your project's history for you.",
        _ => "Your project is in the middle of another change. Finish it where you started it, then press Check again.",
    };

    public const string CheckAgain = "Check again";

    // Already a Kodemancer project (gap2/IntakeEdges A).
    public static string RebuiltTitle(string project) => project + " already uses Kodemancer";

    public const string RebuiltBody = "It was set up on another computer. Kodemancer read where things stand from the project itself.";

    public static string RebuiltSummary(int delivered, IReadOnlyList<(int Done, int Total)> halfDone, int ready = 0)
    {
        var parts = new List<string>();
        if (delivered > 0)
            parts.Add(N(delivered) + (delivered == 1 ? " feature delivered" : " features delivered"));
        if (halfDone.Count == 1)
            parts.Add($"1 half done ({N(halfDone[0].Done)} of {N(halfDone[0].Total)} tasks)");
        else if (halfDone.Count > 1)
            parts.Add(N(halfDone.Count) + " half done");
        if (ready > 0)
            parts.Add(N(ready) + " with every task done, not delivered yet");
        return parts.Count == 0 ? "Nothing was in progress there" : string.Join(", ", parts);
    }

    public const string RebuiltRestart = "The task that was in progress on the other computer starts again here. Nothing runs until you say so.";
    public const string RebuiltNothingRuns = "Nothing runs until you say so.";
    public const string RebuiltProblem = "Part of it could not be read from Git. It is listed under Show details.";
    public const string OpenTheBoard = "Open the board";

    // Agent-instruction notes (gap2/IntakeEdges D).
    public const string NotesTitle = "Notes for other AI tools are already here";
    public const string NotesBody = "Kodemancer reads them as they are and never changes, moves or copies them.";

    public static string NoteFiles(AgentNote note) => note.IsFolder ? N(note.Files.Count) + (note.Files.Count == 1 ? " file" : " files") : "";

    /// <summary>"AGENTS.md, CLAUDE.md and 3 rule files in .cursor/rules".</summary>
    public static string Names(IReadOnlyList<AgentNote> notes) => And(notes.Select(n => n.IsFolder ? $"{N(n.Files.Count)} rule files in {n.Path}" : n.Path).ToList());

    public static string And(IReadOnlyList<string> items) => items.Count switch
    {
        0 => "",
        1 => items[0],
        _ => string.Join(", ", items.Take(items.Count - 1)) + " and " + items[^1],
    };

    public static string N(int n) => n.ToString("N0", CultureInfo.InvariantCulture);

    public static string Clock(TimeSpan t) => ((int)t.TotalMinutes).ToString(CultureInfo.InvariantCulture) + ":" + t.Seconds.ToString("00", CultureInfo.InvariantCulture);

    public static string CodeLine(string code, string? detail) => detail is { Length: > 0 } ? code + " · " + detail : code;
}
