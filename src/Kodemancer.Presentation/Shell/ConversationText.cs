using System.Globalization;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Planner;
using Kodemancer.Core.Delivery.Skills;
using Kodemancer.Hosting.Delivery;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// M3-14: every word of Conversation and plan, as the approved frames draw them (<c>docs/design/mockups/main/Main.png</c>,
/// <c>gap2/PlannerStates.png</c>, <c>gap2/StatesA.png</c>, <c>gap2/NewFeature.png</c>), in the owner's plain vocabulary
/// (BLUEPRINT principle 10): "the AI", "try", "spending limit", "Extra know-how"; no ids, tiers, model names or codes on the
/// main path (they sit behind Show details). Words no frame draws are written in the same voice. One file, so a wording review
/// reads one place.
/// </summary>
public static class ConversationText
{
    // Header (Main).
    public const string PlanningEyebrow = "Planning a new feature";
    public const string ApprovedEyebrow = "Plan approved";

    // The plan pane (Main).
    public const string ProposedEyebrow = "Proposed feature · waiting for your approval";
    public const string ProblemsEyebrow = "Plan ready, with problems";
    // M3-28: approving queues the feature and the app builds it (the mockup's words, restored from M3-14 F-04/F-05).
    public const string ApprovedPaneEyebrow = "Approved feature · waits for its turn on the Board";
    public const string BuildingPaneEyebrow = "Approved feature · being built on the Board";
    public const string WaitingPaneEyebrow = "Approved feature · waits for you on the Board";
    public const string StoppedPaneEyebrow = "Approved feature · stopped part-way, ready to continue on the Board";

    /// <summary>Review note 6 (M3-28): the active feature's eyebrow says what its lane says: built, waiting for you, or stopped.</summary>
    public static string ActivePaneEyebrow(Board.RunningKind? kind) => kind switch
    {
        Board.RunningKind.Running => BuildingPaneEyebrow,
        Board.RunningKind.WaitingForYou or Board.RunningKind.Blocked => WaitingPaneEyebrow,
        _ => StoppedPaneEyebrow,
    };
    public const string DoneWhen = "Done when";
    public const string Tasks = "Tasks";
    public const string TasksNote = "in order · each one is proven by its own test";
    public const string StartsFirst = "Starts first";
    public const string ShowDetails = "Show details · tests, AI models and files per task";
    public const string HideDetails = "Hide details";
    public const string ShowCodes = "Show details";
    public const string HideCodes = "Hide details";
    public const string TestsLabel = "Tests the app runs";

    // M3-22d (gap4/SetupInPlan): the project's setup, the first row of Tasks (M3-22a: approving the plan approves it too).
    public const string PrepareTheProject = "Prepare the project";
    public const string RunByTheApp = "run by the app before each task's tests";
    public const string ApprovedWithPlan = "approved with the plan";

    /// <summary>"· run by the app before each task's tests", after the commands in the row.</summary>
    public const string RunByTheAppAfter = "· " + RunByTheApp;

    /// <summary>What Narrator reads for the setup row: "Prepare the project: npm ci, run by the app before each task's tests, approved with the plan".</summary>
    public static string PrepareName(string commands) => PrepareTheProject + ": " + commands + ", " + RunByTheApp + ", " + ApprovedWithPlan;

    // M3-22i (gap5 PlanTryIt, PlanTryItNothing): the planner's "How to try it", approved with the plan.
    public const string HowToTryIt = "How to try it";
    public const string NothingToRunLead = "Nothing to run:";
    public const string TryItConfirmsSteps = "The final check confirms it on the finished work; the final report shows the exact steps.";
    public const string TryItConfirms = "The final check confirms it on the finished work.";

    public const string FilesLabel = "Files it may change";
    public const string KnowHowLabel = "Extra know-how";
    public const string OpenTaskFiles = "Open task files";
    public const string SpendingLimit = "Spending limit";
    public const string NoLimit = "No limit";
    public const string ExtraKnowHow = "Extra know-how";
    public const string NoneNeeded = "None needed";

    /// <summary>
    /// M3-22k: one piece of extra know-how with whose it is and what the plan does with it: "api-rules (for the builder, new)",
    /// "review-rules (for the reviewer, improved)", "style (for the builder)" when the project's is used as it is.
    /// </summary>
    public static string Skill(string name, SkillRole role, SkillChange change, bool editedOutsidePlan)
    {
        var parts = new List<string> { role == SkillRole.Reviewer ? "for the reviewer" : "for the builder" };
        if (change == SkillChange.New)
            parts.Add("new");
        else if (change == SkillChange.Changed)
            parts.Add("improved");
        else if (change == SkillChange.Missing)
            parts.Add("not found");
        if (editedOutsidePlan)
            parts.Add("changed outside a plan");
        return name + " (" + string.Join(", ", parts) + ")";
    }
    public const string HowItRuns = "How it runs";
    public const string GuidedNote = "You approve the plan, then it runs.";
    public const string AutonomousNote = "Once you approve the plan, it runs on its own.";
    public const string PlanWillAppear = "The plan will appear here";
    public const string NoPlanYet = "The plan shows here once the AI has your answers.";

    // Actions.
    public const string ApprovePlan = "Approve plan";
    public const string AskForChanges = "Ask for changes";
    public const string OpenBoard = "Open the board";
    public const string Send = "Send";
    public const string SendAnswers = "Send answers";
    public const string Stop = "Stop";
    public const string TryAgain = "Try again";
    public const string ContinuePlanning = "Continue planning";
    public const string PlanItAgain = "Plan it again";
    public const string UseAnotherService = "Use another AI service";
    public const string ConnectService = "Connect an AI service";
    public const string OpenFolder = "Open the folder";

    // The reply box (Main, PlannerStates).
    public const string ReplyLabel = "Write to the AI, or ask for a change to the plan";
    public const string ReplyPlaceholder = "For example: make the Export button its own feature";
    public const string ReplyWhileThinking = "You can write when the AI has finished";
    public const string ReplyWhileQuestions = "Answer the questions above first";
    public const string ReplyApproved = "This plan is approved. It changes only through its task files now.";
    public const string ReplyNeedsService = "Connect an AI service to write to the AI";
    public const string ReplyWhileChecking = "You can write when the plan has been checked";

    // Questions (Main).
    public const string Recommended = "Recommended";
    public const string NotePlaceholder = "Add a note for the AI (optional)";

    // M3-22d (owner, 2026-12-11): every planning question ends with the person's own answer.
    public const string OtherOption = "Other: write your own answer";
    public const string OwnAnswerPlaceholder = "Write your answer";
    public const string OwnAnswerName = "Your own answer";
    public const string YourAnswer = "Your answer:";
    public const string ChooseEach = "Choose an answer for each question.";

    // Thinking (PlannerStates A).
    public const string Thinking = "Reading your code to plan this";

    // The planner's states (PlannerStates B, C, D; StatesA). Each: a title, one sentence, one action.
    public const string StoppedTitle = "Planning stopped before the plan was ready";
    public const string StoppedBody = "Your request and answers are kept. Nothing more is spent until you continue.";
    public const string ServiceStoppedTitle = "The AI service did not finish";
    public const string ServiceStoppedBody = "It stopped answering before the plan was ready. Your request is kept; nothing more was charged.";
    public const string NoServiceReadyTitle = "No AI service is ready to plan";
    public const string NoServiceReadyBody = "Check the AI service for planning in Settings. Your request is kept; nothing was charged.";
    public const string NoCommitsTitle = "This project has no commits yet";
    public const string NoCommitsBody = "Commit your code first, then plan. Nothing was charged.";
    public const string LimitReachedTitle = "Planning was stopped by its spending limit";
    public const string LimitReachedBody = "Nothing more is spent. Your request and answers are kept.";
    public const string CouldNotGoOnTitle = "Planning could not go on";
    public const string CouldNotGoOnBody = "Your request and answers are kept. Try again, or open the details to see why.";
    public const string IncompleteTitle = "The plan came back incomplete";
    public const string IncompleteBody = "Some tasks were missing pieces, so it is not shown yet. Kodemancer can send the problems back and ask for a fixed plan.";
    public const string AskToFixIt = "Ask the AI to fix it";
    public const string AskToFixThese = "Ask the AI to fix these";
    public const string ProblemsBody = "The AI can fix them, or you can explain what you want in the chat.";
    public const string MissingTitle = "The plan for this feature is missing";
    public const string MissingBody = "Its file was moved or deleted. The conversation is still here, and nothing was built from the missing plan.";
    public const string UnreadableTitle = "This feature's planning can't be read";
    public const string UnreadableBody = "A file Kodemancer keeps for it is damaged. Nothing was changed; open the folder to look at it.";
    public const string NotApprovedTitle = "The plan was not approved";
    public const string NotApprovedBody = "Nothing was started. The plan is checked again each time you approve it.";
    public const string NotApprovedUnexpectedBody = "Something went wrong in Kodemancer while it checked the plan. Nothing was started; try approving again.";

    // Approving (no AI runs: the checks run again and the plan is saved).
    public const string CheckingPlan = "Checking the plan…";

    // Another feature's plan is being worked on (one call at a time): Approve and the panel's action wait for it.
    public const string WaitsForOtherPlan = "Another plan is being worked on. This waits until it is done.";

    // Something nobody expected went wrong inside Kodemancer (a bug); the code and the error sit behind Show details.
    public const string UnexpectedTitle = "Something went wrong in Kodemancer";
    public const string UnexpectedBody = "Your request and answers are kept. Try again; if it happens again, Show details says what failed.";
    public const string WorthKnowing = "Worth knowing before you approve";

    /// <summary>M3-22d (gap4/SetupInPlan): the heading once the plan is approved.</summary>
    public const string WorthKnowingApproved = "Worth knowing";

    // No AI service yet (M3-05's rule: nothing is locked).
    public const string NeedsServiceTitle = "Planning needs an AI service";
    public const string NeedsServiceBody = "You can look around without one.";

    // Empty and loading (StatesA).
    public const string EmptyTitle = "Nothing being planned";
    public const string EmptyBody = "Describe what you want. The AI reads your code, may ask a few questions, then shows you a plan.";
    public const string Opening = "Opening the conversation";

    // New feature (gap2/NewFeature).
    public const string NewFeatureTitle = "New feature";
    public const string NewFeatureAsk = "What should it do, and why? Write it the way you would tell a colleague.";
    public const string NewFeatureHowItWorks = "The AI reads your code, may ask a few questions, then shows you a plan. Nothing is built until you approve it.";
    public const string NewFeatureWaits = "It waits in line. The feature being built now keeps going.";
    public const string SaveAsIdea = "Save as idea";
    public const string StartPlanning = "Start planning";
    public const string CtrlEnter = "Ctrl + Enter";
    public const string NotSaved = "It could not be saved. Nothing was changed.";
    public const string NewFeatureNeedsService = "Planning needs an AI service. Save it as an idea for now.";
    public const string PlanThis = "Plan this";
    public const string NotStarted = "Planning could not start. Nothing was changed.";

    // Another plan is being worked on (one call at a time): starting waits, and nothing typed is lost.
    public const string NewFeatureBusy = "Another plan is being worked on. Start this one when it is done; your text stays here.";
    public const string PlanThisBusy = "Another plan is being worked on. You can plan an idea when it is done.";
    public const string PlanThisNeedsService = "Planning an idea needs an AI service. Connect one in Settings.";

    /// <summary>"Two questions before I write the plan." (Main).</summary>
    public static string QuestionsFirst(int count) => count switch
    {
        1 => "One question before I write the plan.",
        _ => Capitalised(Number(count)) + " questions before I write the plan.",
    };

    /// <summary>"Question 1 of 2 · answered" (Main).</summary>
    public static string QuestionOf(int number, int total, bool answered) =>
        "Question " + N(number) + " of " + N(total) + (answered ? " · answered" : string.Empty);

    /// <summary>"Why the AI recommends it: one serializer covers both exports." (Main).</summary>
    public static string WhyRecommended(string why) => "Why the AI recommends it: " + why;

    public const string YourNote = "Your note:";

    /// <summary>"The plan is on the right: 5 tasks." (Main, without the estimate no plan carries yet).</summary>
    public static string PlanOnTheRight(int tasks) => "The plan is on the right: " + BoardText.Tasks(tasks) + ".";

    /// <summary>"Planning has cost $0.93 so far" (Main).</summary>
    public static string PlanningCost(string usd) => "Planning has cost " + usd + " so far";

    /// <summary>"$0.21 spent so far" (PlannerStates A).</summary>
    public static string SpentSoFar(string usd) => usd + " spent so far";

    /// <summary>What Narrator reads for a task row: "Task 2, Let the server send the export, After task 1" (Main).</summary>
    public static string TaskRowName(string number, string title, string after) => "Task " + number + ", " + title + ", " + after;

    /// <summary>A code and its detail behind Show details: "dependency_cycle · T02 -> T03 -> T02"; the code alone without one.</summary>
    public static string CodeLine(string code, string detail) => detail.Length == 0 ? code : code + " · " + detail;

    /// <summary>The body of "The plan was not approved", by the refusal's code.</summary>
    public static string NotApproved(string code) => code == PlannerCallCodes.InternalError ? NotApprovedUnexpectedBody : NotApprovedBody;

    /// <summary>"After task 2", "After tasks 2 and 3" (Main).</summary>
    public static string After(IReadOnlyList<int> numbers)
    {
        ArgumentNullException.ThrowIfNull(numbers);
        if (numbers.Count == 1)
            return "After task " + N(numbers[0]);
        var all = numbers.Select(N).ToList();
        return "After tasks " + string.Join(", ", all.SkipLast(1)) + " and " + all[^1];
    }

    /// <summary>"Two things to fix before you can approve" (PlannerStates D).</summary>
    public static string ThingsToFix(int count) =>
        count == 1 ? "One thing to fix before you can approve" : Capitalised(Number(count)) + " things to fix before you can approve";

    /// <summary>"Fix the two problems first" beside the disabled Approve (PlannerStates D).</summary>
    public static string FixFirst(int count) => count == 1 ? "Fix the problem first" : "Fix the " + Number(count) + " problems first";

    /// <summary>"How hard: Normal" (Show details; the tier picks the AI model class).</summary>
    public static string Difficulty(TaskTier tier) => "How hard: " + tier switch
    {
        TaskTier.Simple => "Simple",
        TaskTier.Complex => "Complex",
        _ => "Normal",
    };

    /// <summary>A Done when goal no task checks: "Nothing checks goal 2: An export of 80,000 invoices stays under 150 MB."</summary>
    public static string GoalUnchecked(int number, string goal) => "Nothing checks goal " + N(number) + ": " + goal;

    /// <summary>
    /// One plan check (M2-05) or planner problem in one plain sentence; the code and the checker's words are behind Show
    /// details. A task's problem starts with its number in delivery order ("Task 3: …").
    /// </summary>
    public static string Issue(string code, int? task)
    {
        var sentence = code switch
        {
            PlanCodes.DependencyMissing => "It waits for a task that is not in the plan.",
            PlanCodes.DependencyCycle => "Two tasks wait for each other, so neither could start.",
            PlanCodes.TooLarge => "It is too big to build in one go; it should be split.",
            PlanCodes.ScopeReserved => "It would change Kodemancer's or Git's own files.",
            PlanCodes.NoTasks => "The plan has no tasks.",
            PlanCodes.ProofShellOperator => "One check runs two commands in one line; each check must be one command.",
            PlanCodes.ProofInvalid => "One of its checks cannot be read as a command.",
            PlanCodes.ProofTooComplex => "One of its checks is too complex to run safely.",
            PlanCodes.ProofDenied => "One of its checks is a command Kodemancer never runs.",
            PlanCodes.ProofShellWrapper => "One of its checks starts another shell; it must run the command itself.",
            PlanCodes.SetupInputInvalid => "One of the files its setup reads is not a plain file in this project.",
            PlanCodes.SetupInputsWithoutSetup => "It lists files for a setup but no setup command.",
            PlanCodes.ScopeCite => "It mentions a file it is not allowed to change.", // a finding with no path; named ones use ScopeCite
            PlanCodes.Uncovered => "A goal in Done when is checked by no task.",
            PlanCodes.UnknownCover => "It points to a goal that is not in Done when.",
            PlannerCodes.PlanMissing => "The plan is missing.",
            PlannerCodes.PlanInvalid => "The plan has a part that cannot be read.",
            PlannerCodes.PlanPathRefused => "The plan tried to write outside its own folder.",
            PlannerCodes.SkillUnused => "It names extra know-how that is not part of the plan.",
            SkillCodes.Missing => "It needs extra know-how that neither the plan nor the project has.",
            SkillCodes.ChangedOnDisk => "Extra know-how the plan improves was changed in the project since; plan again so nothing is lost.",
            SkillCodes.EditedOutsidePlan => "It uses extra know-how that was changed outside a plan; approving approves that text.",
            SkillCodes.NameClash => "Its extra know-how has the name of the project's own with other capital letters.",
            SkillCodes.PathRefused => "Its extra know-how is behind a link, so it is not read.",
            SkillCodes.TooLarge => "Its extra know-how is too long; the AI gets only the start of it.",
            _ => "A task file cannot be read.",
        };
        return task is { } n ? "Task " + N(n) + ": " + Lower(sentence) : sentence;
    }

    /// <summary>
    /// M3-22c (gap4 NOTES, ScopeCite): one line per path, naming it and every task that mentions it: "Task 1 mentions docs/, a folder
    /// it is not allowed to change.", "Tasks 2 and 4 mention src/server.ts, a file they are not allowed to change."
    /// </summary>
    public static string ScopeCite(IReadOnlyList<int> tasks, string path)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        ArgumentNullException.ThrowIfNull(path);
        var kind = path.EndsWith('/') ? "a folder" : "a file";
        if (tasks.Count == 0)
            return "The plan mentions " + path + ", " + kind + " no task is allowed to change.";
        if (tasks.Count == 1)
            return "Task " + N(tasks[0]) + " mentions " + path + ", " + kind + " it is not allowed to change.";
        var list = string.Join(", ", tasks.Take(tasks.Count - 1).Select(N)) + " and " + N(tasks[^1]);
        return "Tasks " + list + " mention " + path + ", " + kind + " they are not allowed to change.";
    }

    /// <summary>The panel of a planner call that did not end with a plan (PlannerStates B), by its code.</summary>
    public static (string Title, string Body) Failure(PlannerEnd end, string code) => (end, code) switch
    {
        (PlannerEnd.Cancelled, _) => (StoppedTitle, StoppedBody),
        (PlannerEnd.BudgetExceeded, _) => (LimitReachedTitle, LimitReachedBody),
        (_, PlannerCodes.PlannerUnavailable) => (NoServiceReadyTitle, NoServiceReadyBody),
        (_, PlannerCodes.PlannerStopped) => (ServiceStoppedTitle, ServiceStoppedBody),
        (_, PlanService.NoCommits) => (NoCommitsTitle, NoCommitsBody),
        (_, Hosting.ProjectSettingsStore.LimitsLostCode) => (CouldNotGoOnTitle, RunText.LimitsLost), // M3-36 review F-01
        (_, PlannerCallCodes.InternalError) => (UnexpectedTitle, UnexpectedBody),
        _ => (CouldNotGoOnTitle, CouldNotGoOnBody),
    };

    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);

    private static string Number(int n) => n switch
    {
        2 => "two",
        3 => "three",
        4 => "four",
        5 => "five",
        _ => N(n),
    };

    private static string Capitalised(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    private static string Lower(string s) => s.Length == 0 || s.StartsWith("Kodemancer", StringComparison.Ordinal) ? s : char.ToLowerInvariant(s[0]) + s[1..];
}
