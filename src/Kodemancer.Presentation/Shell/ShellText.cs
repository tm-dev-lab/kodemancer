using System.Globalization;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// M3-05: every word the shell shows, exactly as the approved frames draw it (frame 2, slice S1-S7; premium bar 1), in
/// the owner's plain vocabulary (Decision Log "Simple first frames"): in line, try, stuck, spending limit, AI service,
/// the AI.
/// One file, so a wording review reads one place. Ellipses are the single character "…", as in the frames' HTML.
/// Codes (<c>not_a_git_repository</c>...) are not here: they are shown as they are, behind Show details only (M3-35).
/// </summary>
public static class ShellText
{
    public const string AppName = "Kodemancer";
    public const string NoProjectOpen = "No project open";

    // M3-22h (gap5/BoardFinalCheck, DeliveredBanner): the chip while the final check runs and once it passed; the banner's ×.
    public const string FinalCheckRunning = "Final check running";
    public const string AddingToProject = "Adding to your project";
    public const string Dismiss = "Dismiss";
    public const string DismissTip = "Dismiss (Esc)";

    // Navigation (frame 2, S1).
    public const string Conversation = "Conversation";
    public const string Board = "Board";
    public const string Review = "Review";
    public const string Settings = "Settings";
    public const string NeedsYou = "Needs you";
    public const string NothingWaits = "Nothing waits for you";
    public const string Checking = "Checking…";

    // First run (S1) and the not-Git card (S3).
    public const string OpenToStart = "Open a project to start";
    public const string StartIntro = "Kodemancer works in a Git repository on this computer. It plans a feature with you, builds it task by task and delivers only work that comes with proof.";
    public const string OpenProject = "Open project…";
    public const string BeforeFirstFeature = "Before the first feature";
    public const string StepConnectTitle = "Connect an AI service";
    public const string StepConnectBody = "Kodemancer needs one AI service, like Anthropic or OpenAI, to plan and build. You can open projects and look around without one.";
    public const string OpenSettings = "Open Settings";
    public const string StepOpenTitle = "Open a project folder";
    public const string StepOpenBodyBefore = "A Git repository on this computer. Kodemancer adds a ";
    public const string StepOpenBodyCode = ".kodemancer";
    public const string StepOpenBodyAfter = " folder when you plan the first feature.";
    public const string StepPlanTitle = "Plan a feature in Conversation";
    public const string StepPlanBody = "Describe what you want. The AI asks, then proposes tasks with their proof.";
    public const string RecentProjects = "Recent projects";
    public const string RecentHint = "Up to 10, newest first";
    public const string NoRecentTitle = "No recent projects yet";
    public const string NoRecentBody = "Projects you open appear here, with what is running in each.";
    public const string FolderNotFound = "Folder not found";
    public const string RemoveFromList = "Remove from list";
    public const string NotGitSuffix = " is not a Git repository";
    public const string NotGitBody = "Kodemancer keeps a history of every change, and this folder doesn't have one yet. Nothing was written to this folder.";
    public const string NotGitOffer = "If this is the right folder, Kodemancer can start that history here. It shows you exactly what that does before anything runs.";
    public const string ChooseAnotherFolder = "Choose another folder";
    public const string CreateGitHere = "Create Git repository here…";

    // Create a Git repository (S3b) and its missing-identity state.
    public const string CreateGitPlain = "Kodemancer will start a change history in this folder. Your files are not changed.";
    public const string CreateGitDetails = "Show details · the two commands";
    public const string CreateGitFailed = "The change history could not be started. Nothing else was changed; try again.";
    public const string CreateGitIn = "In ";
    public const string CreateGitRuns = ", Kodemancer runs exactly these two commands, then opens the folder as a project.";
    public const string CreateGitStep1 = "Make the folder a repository";
    public const string CreateGitStep2 = "Make an empty first commit, so delivery has a base";
    public const string CreateGitAuthor = "The author is the name and email in your Git settings.";
    public const string CreateGitNothingElse = "Nothing else is written. Your files are not added or committed; they stay as they are, untracked. ";
    public const string CreateGitLater = " comes later, with the first plan.";
    public const string Cancel = "Cancel";
    public const string CreateRepository = "Create repository";
    public const string Copy = "Copy";
    public const string TryAgain = "Try again";

    // The first commit failed after git init worked (no frame): plain words, Git's reason and the code behind Show details.
    public const string CommitPendingTitle = "The repository was created, but it has no first commit yet";
    public const string CommitPendingBody = "Your files were not touched. Try again makes only the empty first commit.";
    public const string ShowDetails = "Show details";

    // Board host (S4, S5, S7, frames 2 and 5).
    public const string NewFeature = "New feature";
    /// <summary>Bold; a plain space and the project name follow it.</summary>
    public const string NewProjectLead = "New project.";
    public const string NewProjectHasNo = " has no ";
    public const string NewProjectRest = " folder yet. Kodemancer creates it when you plan the first feature; until then nothing in this folder changes.";
    public const string NoFeatureYet = "No feature yet";
    public const string NoFeatureBody = "Describe what you want in Conversation. The AI asks a few questions, then proposes the feature: what Done means, the tasks in order and the proof of each.";
    public const string Queue = "In line";
    public const string QueueOneAtATime = "One feature runs at a time.";
    public const string NothingQueued = "Nothing in line. Approved plans wait here and start by themselves, one at a time.";
    public const string Ideas = "Ideas";
    public const string NoIdeas = "No ideas yet. Keep one from Conversation to plan it later.";
    public const string Reading = "Reading ";
    public const string ReadingRest = " and Git history…";
    public const string StateDamagedReload = "The Board tries again by itself when it changes. If it was being saved just now, it shows again in a moment.";
    /// <summary>Behind Show details only (M3-35): the state folder is for support, not the main path.</summary>
    public const string OpenStateFolder = "Open the state folder";
    public const string NoActiveFeature = "No active feature";

    /// <summary>M3-22d (gap4/BoardStopped): the title bar chip while a feature that stopped on its own waits and none runs.</summary>
    public const string StoppedNeedsYou = "Stopped · needs you";

    /// <summary>M3-22d: the same once its wait was answered (it goes on next).</summary>
    public const string StoppedGoesOnNext = "Stopped · goes on next";

    // M3-22d (gap4/SidebarOverlay): the menu button's names for Narrator in a narrow window.
    public const string OpenNavigation = "Open navigation";
    public const string CloseNavigation = "Close navigation";

    // The active feature's state word (title bar chip and recent rows; main/Settings, frames 2 and 5).
    public const string Building = "Building";
    public const string Stopped = "Stopped";

    // M3-24 (gap3/Paused): the chip's words while the one Pause is on.
    public const string Paused = "Paused";
    public const string Pausing = "Pausing…";

    // Settings (no frame yet: the switch the M3-05 task names; M3-15 draws the page).
    public const string ReduceMotion = "Reduce motion";
    public const string ReduceMotionBody = "Fades replace movement. Windows' Animation effects setting does the same when it is off.";

    /// <summary>The seven column headers, in order (BLUEPRINT columns, frame 2).</summary>
    public static readonly IReadOnlyList<string> Columns = ["Ideas", "Planning", "Ready", "Building", "Testing", "Reviewing", "Delivered"];

    public static string Opening(string project) => "Opening " + project;

    /// <summary>"ledgerly can't be read" (a project, by its folder name).</summary>
    public static string CantBeRead(string project) => project + " can't be read";

    /// <summary>The title chip and the Needs-you card for a feature whose progress cannot be read (M3-35: never its number).</summary>
    public const string FeatureCantBeRead = "A feature can't be read";

    /// <summary>S7's title (M3-35): the feature by its title, never "Feature 012", and no file or parser words.</summary>
    public static string FeatureCantBeShown(string? title) => title is { Length: > 0 } t
        ? $"We couldn't read the progress of “{t}”"
        : "We couldn't read the progress of a feature";

    public const string StateDamaged =
        "Its tasks are left off the Board instead of guessed. Kodemancer did not change anything; the details say which file it is.";

    public static string CreateGitTitle(string folderName) => $"Create a Git repository in {folderName}?";

    public static string Connected(int count) => "Connected · " + count.ToString(CultureInfo.InvariantCulture);

    /// <summary>"$4.68" with two decimals and invariant digits (the chip and the lane use tabular figures).</summary>
    public static string Usd(decimal usd) => "$" + usd.ToString("0.00", CultureInfo.InvariantCulture);

    public static string Join(IEnumerable<string> parts) => string.Join(" · ", parts);
}
