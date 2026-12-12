using Kodemancer.Core.Delivery.Planner;

namespace Kodemancer.Presentation.Shell;

/// <summary>The Conversation page's words: everything shown, rebuilt from the snapshot and the last call (split out, M3-22c).</summary>
public sealed partial class ConversationViewModel
{
    /// <summary>Every shown word from the snapshot, the call in flight and how the last call ended.</summary>
    private void Update()
    {
        var s = _snapshot;
        NeedsService = Root is not null && _connections.Count() == 0;
        State = Root is not null && _opening && SpecId is null ? ConversationState.Loading
            : Root is null || SpecId is null ? ConversationState.Empty
            : s is null ? ConversationState.Loading
            : s.Problem is { } p && p.Code != PlannerCodes.PlanMissing ? ConversationState.Unreadable
            : ConversationState.Content;
        ReadProblem = State == ConversationState.Unreadable ? s?.Problem : null;
        IsThinking = _busySpec is not null && _busySpec == SpecId;
        IsApproving = _approving is not null && _approving == SpecId;
        var request = s?.Request ?? _pendingRequest;
        Title = FirstLine(s?.Plan?.Spec.Title ?? request ?? string.Empty);
        IsApproved = s?.Approved == true;
        Eyebrow = IsApproved ? ConversationText.ApprovedEyebrow : ConversationText.PlanningEyebrow;
        Request = request ?? string.Empty;
        SyncQuestions(s);
        AwaitsAnswers = s?.AwaitsAnswers == true;
        Intro = Questions.Count == 0 ? string.Empty : ConversationText.QuestionsFirst(Questions.Count);
        Changes = s?.Changes ?? [];
        var pane = s is null ? null : ConversationDisplay.Pane(s);
        if (pane is not null && s?.Approved == true && _boardActive.SpecId is { } active && active == SpecId)
            pane = pane with { Eyebrow = ConversationText.ActivePaneEyebrow(_boardActive.Kind) }; // M3-28 (review note 6): honest about the lane
        if (pane?.RowsDigest != Pane?.RowsDigest && pane is not null)
            _dispatcher.Post(() => RowsChanged?.Invoke()); // after the rows are bound
        Pane = pane;
        IsAutonomous = s?.Consent is not null;
        PlanLine = pane is { HasErrors: false } ? ConversationText.PlanOnTheRight(pane.Tasks.Count) : string.Empty;
        ProblemsTitle = pane is { HasErrors: true } ? ConversationText.ThingsToFix(pane.Errors.Count) : string.Empty;
        ThinkingSpend = ConversationText.SpentSoFar(ShellText.Usd(s?.PlanningUsd ?? 0m));
        PlanningCost = s is null ? string.Empty : ConversationText.PlanningCost(ShellText.Usd(s.PlanningUsd));
        Panel = IsThinking || s is null ? null : PanelFor(s, pane);
        CanApprove = pane is { HasErrors: false } && !IsApproved && !AwaitsAnswers && !IsBusy;
        PanelIsPrimary = pane is not { HasErrors: false } || IsApproved;
        ApproveReason = IsApproving ? ConversationText.CheckingPlan
            : pane is { HasErrors: true } ? ConversationText.FixFirst(pane.Errors.Count)
            : IsBusy && !IsThinking && !IsApproved ? ConversationText.WaitsForOtherPlan
            : string.Empty;
        ActReason = IsApproving ? ConversationText.CheckingPlan : IsBusy && !IsThinking ? ConversationText.WaitsForOtherPlan : string.Empty;
        var started = s?.Phase is not null;
        ReplyPlaceholder = IsThinking ? ConversationText.ReplyWhileThinking
            : IsApproving ? ConversationText.ReplyWhileChecking
            : AwaitsAnswers ? ConversationText.ReplyWhileQuestions
            : IsApproved ? ConversationText.ReplyApproved
            : NeedsService ? ConversationText.ReplyNeedsService
            : ConversationText.ReplyPlaceholder;
        CanReply = started && !IsApproved && !AwaitsAnswers && !NeedsService && !IsBusy;
        AnswersHint = AwaitsAnswers && Questions.Any(q => q.Answer is null) ? ConversationText.ChooseEach : string.Empty;
        NotifyCommands();
        OnPropertyChanged(nameof(Scene));
        if (_wasBusy != IsBusy)
        {
            _wasBusy = IsBusy;
            OnPropertyChanged(nameof(IsBusy)); // the shell turns Start planning and "Plan this" off and on with it
        }
    }

    private StatePanel? PanelFor(PlanSnapshot s, PlanPane? pane)
    {
        if (s.Problem is { Code: PlannerCodes.PlanMissing } missing)
            return new(ConversationText.MissingTitle, ConversationText.MissingBody, PanelAction.PlanAgain, ConversationText.PlanItAgain, true, missing.Code, missing.Detail, false);
        if (_modeProblem is { } mode)
            return new(AutonomyText.NotWithdrawn, string.Empty, PanelAction.None, string.Empty, true, mode.Code, mode.Detail, false);
        if (_notApproved is { } refused)
            return new(ConversationText.NotApprovedTitle, ConversationText.NotApproved(refused.Code), PanelAction.None, string.Empty, true, refused.Code, refused.Detail, false);
        if (_last is { End: PlannerEnd.PlanHasErrors } && pane is null)
            return new(ConversationText.IncompleteTitle, ConversationText.IncompleteBody, PanelAction.FixIt, ConversationText.AskToFixIt, false, _last.Code, _last.Detail ?? string.Empty, false);
        // M3-22c: "Planning stopped before the plan was ready" never stands beside a plan that is ready to approve; a stop that
        // predates it (or a stopped change to it) leaves the ready plan as it is.
        if (_last is { End: PlannerEnd.Cancelled } && pane is { HasErrors: false })
            return null;
        if (_last is { End: PlannerEnd.Failed or PlannerEnd.Cancelled or PlannerEnd.BudgetExceeded } last)
        {
            var (title, body) = ConversationText.Failure(last.End, last.Code);
            var stopped = last.End == PlannerEnd.Cancelled;
            return new(title, body, stopped ? PanelAction.Continue : PanelAction.TryAgain, stopped ? ConversationText.ContinuePlanning : ConversationText.TryAgain,
                !stopped, last.Code, last.Detail ?? string.Empty, last.Code is PlannerCodes.PlannerUnavailable or PlannerCodes.PlannerStopped);
        }
        // Reopened after a stop (the app closed mid-planning): the request is kept; nothing runs until the user continues.
        // M3-22c: not while the disk is read again after a call ended (the snapshot is still the one from mid-call).
        if (s.Phase == PlannerPhase.Planning && pane is null && !s.AwaitsAnswers && _starting != s.SpecId && _rereading != s.SpecId)
            return new(ConversationText.StoppedTitle, ConversationText.StoppedBody, PanelAction.Continue, ConversationText.ContinuePlanning, false,
                PlannerCodes.PlannerStopped, string.Empty, false);
        return null;
    }

    /// <summary>Keeps the question view models (and the choices being made) while the same questions are read again.</summary>
    private void SyncQuestions(PlanSnapshot? s)
    {
        var questions = s?.Questions ?? [];
        PlanAnswer? AnswerOf(PlanQuestion q) => s!.Answers.FirstOrDefault(a => a.QuestionId == q.Id);
        if (questions.Count == Questions.Count && questions.Select((q, i) => Questions[i].Matches(q, AnswerOf(q))).All(m => m))
            return;
        var wasWaiting = Questions.Any(q => !q.Answered);
        Questions = questions.Select((q, i) => new QuestionViewModel(SpecId!, q, i + 1, questions.Count, AnswerOf(q), Update)).ToList();
        if (wasWaiting && Questions.Count > 0 && Questions.All(q => q.Answered))
            _dispatcher.Post(() => AnswersConfirmed?.Invoke(Questions.Select(q => q.Id).ToList()));
    }
}
