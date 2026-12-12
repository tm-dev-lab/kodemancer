using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Hosting.Delivery;
using Kodemancer.Presentation.Board;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// Applies one of a waiting or stuck task's code-generated options (Q12; the CLI's <c>unblock --option</c>), under the feature's
/// run lock; no model is called. A seam so the Linux tests need no runner; the app's is <see cref="DecisionPanelViewModel.Unblock"/>.
/// </summary>
/// <param name="shown">M3-34 review F-01: for <c>allow_files</c>, the paths the panel showed; null for every other answer.</param>
public delegate DeliveryError? AnswerWait(string root, string specId, string taskId, string option, string? note, IReadOnlyList<string>? shown);

/// <summary>One of the panel's buttons: the runner's option it applies, its words, and whether it sends the note.</summary>
public sealed record WaitChoice(string Option, string Text, bool SendsNote);

/// <summary>
/// M3-10: the panel of a task waiting in the files: stuck (main/BoardLight, gap1/BlockedRetry), a change outside the plan, a
/// question and weakened checks (gap1/Escalations B, C, D), and any other wait. One plain sentence, the reason, the thing to
/// decide, one primary, and a closed Show details (tries with their tier and model, the finding's id, severity and place, the
/// engine's own words). Every button applies one of the runner's options (<see cref="WaitFacts.Options"/>, Q12), so the panel
/// never offers what the engine cannot do: Retry one tier up appears only when offered (never after a try on Deep), and the
/// frame's "Allow these 2 files" (M3-34) is the engine's grant of those exact paths to the task. Results, never exceptions; answering runs off the UI thread and then the shell starts what can run.
/// </summary>
public sealed partial class DecisionPanelViewModel : ObservableObject
{
    private readonly AnswerWait _answer;
    private readonly ILauncher _launcher;
    private readonly string _root;

    public DecisionPanelViewModel(WaitItem item, string root, AnswerWait answer, ILauncher launcher)
    {
        Item = item ?? throw new ArgumentNullException(nameof(item));
        ArgumentException.ThrowIfNullOrEmpty(root);
        _root = root;
        _answer = answer ?? throw new ArgumentNullException(nameof(answer));
        _launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));
        var facts = item.Item?.Facts;
        Facts = facts;
        var offered = facts?.Options.Select(o => o.Id).ToHashSet(StringComparer.Ordinal) ?? [];
        var finding = facts is { OpenFindings: [var first, ..] } ? first : null;
        switch (item.Kind)
        {
            case WaitKind.Stuck:
                Title = NeedsYouText.Stuck(NeedsYouList.Rejected(facts));
                Stuck = StuckDisplay.For(facts, finding); // M3-22d: a plain reason from codes and facts (gap4/StuckPanel)
                Body = Stuck.Reason;
                Primary = Offer(offered, "retry", NeedsYouText.TryAgainWithNote, note: true);
                Secondary = Offer(offered, "revise_task", NeedsYouText.ChangeTheTask, note: false);
                // M3-36: no "stronger AI" choice: the app already tried once more, on a stronger model where one is configured.
                Aside = NeedsYouText.EverythingKept;
                NoteLabel = NeedsYouText.YourNote;
                NoteHint = NeedsYouText.NewTryNote;
                NoteOnRequest = true;
                break;
            case WaitKind.Scope:
                // M3-34 (gap1/Escalations B): "Allow these N files" grants the exact paths to this task; "Don't allow" goes on
                // without them; "Change the task" stays, behind More choices. N is the engine's own count of what it can allow.
                Title = item.Title;
                Files = NeedsYouList.AskedFiles(facts);
                var refused = facts?.ScopeOffer?.Refused.Select(r => r.Path).ToList() ?? [];
                Body = (NeedsYouList.ScopeReason(facts?.Detail) is { Length: > 0 } why ? why.TrimEnd('.') + ". " : string.Empty) + NeedsYouText.NotWrittenYet
                    + (refused.Count > 0 ? " " + NeedsYouText.CannotAllow(refused) : string.Empty);
                Grantable = facts?.ScopeOffer?.Grantable ?? [];
                Primary = Offer(offered, Core.Delivery.Runner.Unblock.AllowFilesId, NeedsYouText.AllowFiles(Grantable.Count), note: false);
                Secondary = Offer(offered, "continue", NeedsYouText.DontAllow, note: false);
                Third = Offer(offered, "revise_task", NeedsYouText.ChangeTheTask, note: false);
                if (Primary is null) // nothing the engine can allow: going on without the files is the one primary
                    (Primary, Secondary) = (Secondary, null);
                break;
            case WaitKind.Question:
                Title = NeedsYouText.HasQuestion;
                Quote = facts?.Detail ?? string.Empty;
                Primary = Offer(offered, "continue", NeedsYouText.SendAnswer, note: true);
                Secondary = Offer(offered, "revise_task", NeedsYouText.ChangeTheTask, note: false);
                NoteLabel = NeedsYouText.YourAnswer;
                NoteHint = NeedsYouText.AnswerKept;
                break;
            case WaitKind.WeakenedChecks:
                Title = NeedsYouText.WeakenedChecks;
                Body = NeedsYouText.NothingGoesToMain;
                // M3-36: weakened checks are never accepted (no "Accept anyway"); only a wait saved by an earlier version shows
                // here, and the next run redoes it by itself.
                Primary = Offer(offered, "retry", NeedsYouText.SendBackWithNote, note: true);
                NoteLabel = NeedsYouText.WhatShouldItDo;
                break;
            case WaitKind.HostSetup:
                // M3-11: the step has its own page (gap1/HostSetupCopy); the panel says what is needed and opens it.
                Title = item.Title;
                Body = facts?.HostSetup is { } setup ? HostSetupText.NeedLine(setup.What) : string.Empty;
                Primary = new WaitChoice(OpenSetupOption, HostSetupText.PageTitle, false);
                break;
            case WaitKind.Held: // M3-33 (gap3/HeldPlanFix 4): Plan the fix, or Check again when the check could not run
                (Title, Body, Primary, Secondary) = HeldChoices(item);
                break;
            case WaitKind.SameFile: // M3-39 (gap3/SameFile 7): the same question and choices as the Delivery page
                (Title, Body, Primary, Secondary, Third) = SameFileChoices(facts);
                Aside = facts?.SameFileCanJoin == true ? Finish.SameFileText.JoinHint(facts.SameFiles.Count, facts.SameFileChecks) : string.Empty;
                break;
            case WaitKind.Identity: // M3-38: the form, on the feature's Delivery page
                Title = item.Title;
                Body = IdentityText.NeedsYouBody;
                Primary = new WaitChoice(AddIdentityOption, IdentityText.Title, false);
                break;
            default:
                Title = item.Title;
                Body = string.Empty; // M3-35 (audit B16): only dictionary text on the main path; the engine's detail is in Details
                var choices = facts?.Options.Select(o => Generic(o)).ToList() ?? [];
                Primary = choices.ElementAtOrDefault(0);
                Secondary = choices.ElementAtOrDefault(1);
                Third = choices.ElementAtOrDefault(2);
                NoteLabel = choices.Any(c => c.SendsNote) ? NeedsYouText.YourNote : string.Empty;
                break;
        }
        // The note box shows at once where the decision is the note itself (a question, weakened checks); the stuck panel opens
        // it with its primary ("Try again with a note", gap1/BlockedRetry).
        NoteOpen = !NoteOnRequest && NoteLabel.Length > 0;
        Details = DetailLines(item, facts, Stuck);
    }

    public WaitItem Item { get; }

    public WaitFacts? Facts { get; }

    public string Key => Item.Key;

    public WaitKind Kind => Item.Kind;

    public string Title { get; } = string.Empty;

    public string Body { get; } = string.Empty;

    public bool HasBody => Body.Length > 0;

    /// <summary>The AI's question, quoted (gap1/Escalations C).</summary>
    public string Quote { get; } = string.Empty;

    public bool HasQuote => Quote.Length > 0;

    /// <summary>The files a scope request names (gap1/Escalations B).</summary>
    public IReadOnlyList<string> Files { get; } = [];

    public bool HasFiles => Files.Count > 0;

    /// <summary>M3-34: the exact paths "Allow these N files" grants, as shown; sent with the answer so a changed request is refused.</summary>
    public IReadOnlyList<string> Grantable { get; } = [];

    public WaitChoice? Primary { get; }

    public WaitChoice? Secondary { get; }

    public WaitChoice? Third { get; }

    /// <summary>"Everything so far is kept." beside the buttons (main/BoardLight).</summary>
    public string Aside { get; } = string.Empty;

    public string NoteLabel { get; } = string.Empty;

    /// <summary>The line under the note ("This counts as a new try…").</summary>
    public string NoteHint { get; } = string.Empty;

    /// <summary>The note opens with the primary (stuck); elsewhere it is always shown when the primary sends it.</summary>
    public bool NoteOnRequest { get; }

    /// <summary>Show details: tries, the finding's id, severity and place, the engine's detail and code.</summary>
    public IReadOnlyList<string> Details { get; }

    public string PrimaryText => Primary?.Text ?? string.Empty;

    public string SecondaryText => Secondary?.Text ?? string.Empty;

    /// <summary>The secondary is "Change the task" (a pencil beside its words).</summary>
    public bool SecondaryEdits => Secondary?.Option == "revise_task";

    public string ThirdText => Third?.Text ?? string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    public partial string Note { get; set; } = string.Empty;

    /// <summary>The note box is shown (the stuck panel's "Your note for the next try").</summary>
    [ObservableProperty]
    public partial bool NoteOpen { get; private set; }

    [ObservableProperty]
    public partial bool DetailsOpen { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PrimaryActionCommand), nameof(SecondaryActionCommand), nameof(ThirdActionCommand), nameof(SendCommand))]
    public partial bool IsBusy { get; private set; }

    /// <summary>The answer went through: "Answered. It goes on when the feature runs again." (Confirm).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsResolved))]
    [NotifyCanExecuteChangedFor(nameof(PrimaryActionCommand), nameof(SecondaryActionCommand), nameof(ThirdActionCommand), nameof(SendCommand))]
    public partial string? Outcome { get; private set; }

    public bool IsResolved => Outcome is not null;

    /// <summary>The coded error of an answer that did not go through; <see cref="ProblemText"/> says it plainly.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProblemCode))]
    public partial PresentationError? Problem { get; private set; }

    [ObservableProperty]
    public partial string ProblemText { get; private set; } = string.Empty;

    /// <summary>"Change the task" opened the task file: one line says what comes next.</summary>
    [ObservableProperty]
    public partial string Opened { get; private set; } = string.Empty;

    /// <summary>Raised once an answer went through (the shell starts what can run).</summary>
    public event Action<DecisionPanelViewModel>? Answered;

    /// <summary>An answer started: the list keeps this panel where it is until the answer settles (review F-01).</summary>
    public event Action<DecisionPanelViewModel>? AnswerStarted;

    /// <summary>The answer did not go through; the panel stays answerable with the problem shown.</summary>
    public event Action<DecisionPanelViewModel>? AnswerFailed;

    /// <summary>"Code: answer_failed" behind Show details; empty without a problem.</summary>
    public string ProblemCode => Problem is { } problem ? NeedsYouText.CodeLine(problem.Code) : string.Empty;

    private WaitChoice? _pending;

    private bool CanAct() => !IsBusy && Outcome is null;

    [RelayCommand(CanExecute = nameof(CanAct))]
    private Task PrimaryAction() => Choose(Primary);

    [RelayCommand(CanExecute = nameof(CanAct))]
    private Task SecondaryAction() => Choose(Secondary);

    [RelayCommand(CanExecute = nameof(CanAct))]
    private Task ThirdAction() => Choose(Third);

    /// <summary>The note card's own button ("Try again"): sends the choice that opened it.</summary>
    [RelayCommand(CanExecute = nameof(CanSend))]
    private Task Send() => _pending is { } choice ? ApplyAsync(choice) : Task.CompletedTask;

    private bool CanSend() => CanAct() && _pending is not null && Note.Trim().Length > 0;

    [RelayCommand]
    private void CancelNote()
    {
        _pending = null;
        NoteOpen = false;
        SendCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void ToggleDetails() => DetailsOpen = !DetailsOpen;

    /// <summary>A held feature's "Open the report" (a page, not one of the runner's options).</summary>
    public const string OpenReportOption = "open_report";

    /// <summary>A held feature's "See the final check" (a page, not one of the runner's options).</summary>
    public const string SeeCheckOption = "see_final_check";

    /// <summary>M3-38: "Add your name and email" (the form on the Delivery page, not one of the runner's options).</summary>
    public const string AddIdentityOption = "add_identity";

    /// <summary>A held feature's page link was chosen: the spec and <see cref="OpenReportOption"/> or <see cref="SeeCheckOption"/>.</summary>
    public event Action<string, string>? OpenPage;

    private Task Choose(WaitChoice? choice)
    {
        if (choice is null || !CanAct())
            return Task.CompletedTask;
        if (choice.Option is OpenReportOption or SeeCheckOption or PlanFixOption or CheckFinalOption or SettingsOption or AddIdentityOption
            or SameFileJoinOption or SameFileKeepMineOption or SameFileKeepAiOption or SameFileDifferencesOption)
        {
            OpenPage?.Invoke(Item.SpecId, choice.Option);
            return Task.CompletedTask;
        }
        if (choice.Option == OpenSetupOption)
        {
            OpenSetup?.Invoke(Key); // M3-11: not one of the runner's options; the page answers the wait
            return Task.CompletedTask;
        }
        if (choice.Option == "revise_task")
        {
            // The task file is the user's to edit (gap1/BlockedEditTask); the changed file is checked again before it runs (DLV-005).
            if (Facts?.TaskFile is { } file)
                _launcher.OpenFile(file);
            Opened = NeedsYouText.TaskFileOpened;
            return Task.CompletedTask;
        }
        if (NoteOnRequest && choice.SendsNote)
        {
            _pending = choice;
            NoteOpen = true;
            SendCommand.NotifyCanExecuteChanged();
            return Task.CompletedTask;
        }
        if (choice.SendsNote && Note.Trim().Length == 0)
        {
            ProblemText = NoteLabel + ": " + NeedsYouText.WriteFirst;
            return Task.CompletedTask;
        }
        return ApplyAsync(choice);
    }

    private async Task ApplyAsync(WaitChoice choice)
    {
        if (Item.TaskId is not { } task)
            return;
        var note = choice.SendsNote ? Note.Trim()
            : Item.Kind == WaitKind.Scope && choice.Option == "continue" ? NeedsYouText.WithoutFilesNote(string.Join(", ", Files)) : null;
        IsBusy = true;
        Problem = null;
        ProblemText = string.Empty;
        AnswerStarted?.Invoke(this);
        var spec = Item.SpecId;
        DeliveryError? error;
        try
        {
            var shown = choice.Option == Core.Delivery.Runner.Unblock.AllowFilesId ? Grantable : null;
            error = await Task.Run(() => _answer(_root, spec, task, choice.Option, note, shown)).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Review round 1: a seam that throws never leaves the panel busy, and is never swallowed: words, then the code.
            error = new DeliveryError(AnswerFailedCode, ex.GetType().Name + ": " + ex.Message);
        }
        IsBusy = false;
        if (error is not null)
        {
            Problem = new PresentationError(error.Code, error.Detail);
            ProblemText = error.Code == ScopeGrants.RequestChanged ? NeedsYouText.RequestChanged : NeedsYouText.NotAnswered;
            AnswerFailed?.Invoke(this);
            return;
        }
        Outcome = Item.Kind != WaitKind.Scope ? NeedsYouText.Answered
            : choice.Option == Core.Delivery.Runner.Unblock.AllowFilesId ? NeedsYouText.AllowedForTask
            : NeedsYouText.FilesNotAllowed;
        Answered?.Invoke(this);
    }

    /// <summary>M3-11: "Set up your computer" opens the host-setup page (not a runner option).</summary>
    public const string OpenSetupOption = "open_setup";

    /// <summary>M3-11: opens the host-setup page of the item with this key; set by the list.</summary>
    public Action<string>? OpenSetup { get; init; }

    /// <summary>The code of an answer whose seam threw (an <c>unblock</c> that failed returns its own code).</summary>
    public const string AnswerFailedCode = "answer_failed";

    private static WaitChoice? Offer(HashSet<string> offered, string option, string text, bool note) =>
        offered.Contains(option) ? new WaitChoice(option, text, note) : null;

    /// <summary>Any other wait: the runner's options in plain words (the engine's labels stay in the CLI).</summary>
    private static WaitChoice Generic(UnblockOption option) => option.Id switch
    {
        "accept" => new(option.Id, NeedsYouText.AcceptAndDeliver, false),
        "retry" => new(option.Id, NeedsYouText.TryAgainWithNote, true),
        "retry_higher_tier" => new(option.Id, NeedsYouText.TryStronger, true),
        "revise_task" => new(option.Id, NeedsYouText.ChangeTheTask, false),
        Core.Delivery.Runner.Unblock.AllowFilesId => new(option.Id, NeedsYouText.AllowFiles(0), false),
        _ => new(option.Id, NeedsYouText.GoOn, false),
    };

    private static List<string> DetailLines(WaitItem item, WaitFacts? facts, StuckDisplay? stuck)
    {
        var lines = new List<string>();
        if (facts is not null)
        {
            lines.Add(NeedsYouText.TaskLine(facts.TaskTitle));
            lines.AddRange(facts.Tries.Select(t => NeedsYouText.TryLine(t.Number, TierWord(t.Tier), t.ModelName ?? t.Model, t.Effort)));
            if (stuck?.Rewrite is { } rewrite)
                lines.Add(rewrite);
            lines.AddRange(facts.OpenFindings.Select(f => ShellText.Join([f.Id, f.Severity.ToString().ToUpperInvariant(), f.Location])));
            // M3-22d: with the failure line on the main path, the block's own detail leaves the view (the log keeps it).
            if (facts.Detail is { Length: > 0 } detail && stuck?.HasFailure != true)
                lines.Add(detail);
            // M3-34: a requested file the engine cannot allow, with its code (the body says it in plain words).
            lines.AddRange(facts.ScopeOffer?.Refused.Select(r => ShellText.Join([r.Path, r.Code])) ?? []);
        }
        if (item.Item is { } waiting)
            lines.Add(stuck is null ? waiting.Code : NeedsYouText.CodeLine(waiting.Code));
        return lines;
    }

    /// <summary>The tier as Settings names it ("Fast", "Standard", "Deep").</summary>
    public static string TierWord(TaskTier tier) => tier switch
    {
        TaskTier.Simple => "Fast",
        TaskTier.Complex => "Deep",
        _ => "Standard",
    };

    /// <summary>The app's <see cref="AnswerWait"/>: Hosting's <c>unblock</c> under the feature's run lock, as the CLI does it.</summary>
    public static DeliveryError? Unblock(string root, string specId, string taskId, string option, string? note, IReadOnlyList<string>? shown)
    {
        var done = DeliveryService.Unblock(Hosting.HostContext.System(), root, new DeliverySettings(specId), taskId, option, note, shown);
        return done.IsSuccess ? null : new DeliveryError(done.Error.Code, done.Error.Message);
    }
}
