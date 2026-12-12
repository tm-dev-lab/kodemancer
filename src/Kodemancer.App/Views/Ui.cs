using Kodemancer.Presentation;
using Kodemancer.Presentation.Review;
using Kodemancer.Presentation.Settings;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;

namespace Kodemancer.App.Views;

/// <summary>Small x:Bind functions the views share (visibility from view-model state). No logic beyond the mapping.</summary>
public static partial class Ui
{
    public static Visibility Show(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility Hide(bool value) => value ? Visibility.Collapsed : Visibility.Visible;

    public static Visibility ShowIf(object? value) => value is null ? Visibility.Collapsed : Visibility.Visible;

    public static Visibility ShowIfText(string? value) => string.IsNullOrEmpty(value) ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>A row shown when either of its two texts is there (the card's chip row: the badge or "Decided alone").</summary>
    public static Visibility ShowIfAnyText(string? first, string? second) => string.IsNullOrEmpty(first) && string.IsNullOrEmpty(second)
        ? Visibility.Collapsed : Visibility.Visible;

    // x:Bind function arguments take paths and literals, not enum members, so each case has its own function.
    public static Visibility Attention(RecentStatusTone tone) => Show(tone == RecentStatusTone.Attention);

    public static Visibility Missing(RecentStatusTone tone) => Show(tone == RecentStatusTone.Missing);

    public static Visibility Plain(RecentStatusTone tone) => Show(tone == RecentStatusTone.Plain);

    public static Visibility NewProject(BoardHostState state) => Show(state == BoardHostState.NewProject);

    /// <summary>The lane area: the active lane, or "No feature is running" (S7 leaves both out instead of guessing).</summary>
    public static Visibility LaneArea(bool hasLane, bool noFeature) => Show(hasLane || noFeature);

    /// <summary>Text for a binding whose value may be absent (a card's try, spend or badge).</summary>
    public static string Text(string? value) => value ?? string.Empty;

    /// <summary>M3-22j: how many decisions as digits ("3"), for the compact Decided alone mark (its link keeps the whole name).</summary>
    public static string DecisionCount(IReadOnlyList<DecisionRow>? rows) => (rows?.Count ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture);

    public static Visibility CardWaiting(CardTone tone) => Show(tone == CardTone.Waiting);

    public static Visibility CardStuck(CardTone tone) => Show(tone == CardTone.Stuck);

    public static Visibility CardInfo(CardTone tone) => Show(tone == CardTone.Info);

    /// <summary>The running line in the text colour with a dot: working (success dot) or waiting (warning dot).</summary>
    public static Visibility RunningPlain(RunningTone tone) => Show(tone is RunningTone.Working or RunningTone.Waiting);

    public static Visibility RunningWorking(RunningTone tone) => Show(tone == RunningTone.Working);

    public static Visibility RunningWaiting(RunningTone tone) => Show(tone == RunningTone.Waiting);

    public static Visibility RunningStuck(RunningTone tone) => Show(tone == RunningTone.Stuck);

    public static Visibility RunningStopped(RunningTone tone) => Show(tone == RunningTone.Stopped);

    public static Visibility Failed(BoardHostState state) => Show(state == BoardHostState.Failed);

    public static Visibility Skeleton(BoardHostState state, bool skeleton) => Show(state == BoardHostState.Opening && skeleton);

    public static Visibility NeedsAttention(NeedsYouTone tone) => Show(tone == NeedsYouTone.Attention);

    public static Visibility NeedsError(NeedsYouTone tone) => Show(tone == NeedsYouTone.Error);

    public static Visibility NeedsPlain(NeedsYouTone tone) => Show(tone == NeedsYouTone.Plain);

    public static Visibility ChipVisible(ChipKind kind) => Show(kind != ChipKind.Hidden);

    public static Visibility ChipSpinner(ChipKind kind) => Show(kind == ChipKind.Spinner);

    public static Visibility ChipLive(ChipKind kind) => Show(kind == ChipKind.Live);

    public static Visibility ChipError(ChipKind kind) => Show(kind == ChipKind.Error);

    /// <summary>M3-24 (gap3/Paused): the chip's grey dot once paused, its info dot while the current step finishes.</summary>
    public static Visibility ChipPaused(ChipKind kind) => Show(kind == ChipKind.Paused);

    public static Visibility ChipPausing(ChipKind kind) => Show(kind == ChipKind.Pausing);

    /// <summary>The spend bar's fill: the brand colour, amber from 80% (gap3/SpendingWarning), grey while paused.</summary>
    public static Visibility BarBrand(bool warn, ChipKind kind) => Show(!warn && kind is not (ChipKind.Paused or ChipKind.Pausing));

    public static Visibility BarWarn(bool warn, ChipKind kind) => Show(warn && kind is not (ChipKind.Paused or ChipKind.Pausing));

    public static Visibility BarMuted(ChipKind kind) => Show(kind is ChipKind.Paused or ChipKind.Pausing);

    /// <summary>The lane's spend bar: the brand colour, amber from 80%.</summary>
    public static Visibility LaneBarBrand(bool warn) => Show(!warn);

    public static Visibility LaneBarWarn(bool warn) => Show(warn);

    /// <summary>The title bar Pause's glyph: pause, a clock while the current step finishes, play to resume (Segoe Fluent Icons).</summary>
    public static string PauseGlyph(PauseState state) => state switch
    {
        PauseState.Pausing => "\uE823",
        PauseState.Resume => "\uE768",
        _ => "\uE769",
    };

    public static Visibility RunningPaused(RunningTone tone) => Show(tone == RunningTone.Paused);

    /// <summary>The paused banner's area: the banner, or the line saying a pause or resume was not saved.</summary>
    public static Visibility PausedArea(bool paused, PresentationError? problem) => Show(paused || problem is not null);

    // M3-24 (gap3/Parked): a stopped row's icon and edge by why it stopped.
    public static Visibility ParkedBudget(ParkedTone tone) => Show(tone == ParkedTone.Budget);

    public static Visibility ParkedStuck(ParkedTone tone) => Show(tone == ParkedTone.Stuck);

    public static Visibility ParkedWaiting(ParkedTone tone) => Show(tone == ParkedTone.Waiting);

    /// <summary>The amber edge of a row that still waits for the user (an answered row goes quiet).</summary>
    public static Visibility ParkedWarnEdge(ParkedTone tone, bool hasAction) => Show(hasAction && tone != ParkedTone.Stuck);

    public static Visibility HasCount(int count) => Show(count > 0);

    public static Visibility NoCount(int count) => Show(count == 0);

    public static string Count(int count) => count.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public static Visibility ShowNotGit(OpenFailure? failure) => Show(failure is { IsNotGit: true });

    public static Visibility ShowNotFound(OpenFailure? failure) => Show(failure is { IsNotGit: false });

    public static Visibility ShowStart(OpenFailure? failure) => Show(failure is null);

    public static double BarWidth(double? fraction, double width) => Math.Clamp(fraction ?? 0, 0, 1) * width;

    public static string Code(PresentationError? error) => error?.Code ?? string.Empty;

    /// <summary>M3-24: the switch segment's state for Narrator (UIA ItemStatus): "Selected" or nothing.</summary>
    public static string Selected(bool selected) => selected ? AutonomyText.Selected : string.Empty;

    /// <summary>The Guided segment: selected while the feature is not Autonomous.</summary>
    public static string SelectedUnless(bool autonomous) => Selected(!autonomous);

    public static string Detail(PresentationError? error) => error?.Detail ?? string.Empty;

    // M3-14: the Conversation page.
    public static Visibility ConversationEmpty(ConversationState state) => Show(state == ConversationState.Empty);

    public static Visibility ConversationLoading(ConversationState state, bool skeleton) => Show(state == ConversationState.Loading && skeleton);

    public static Visibility ConversationContent(ConversationState state) => Show(state == ConversationState.Content);

    public static Visibility ConversationUnreadable(ConversationState state) => Show(state == ConversationState.Unreadable);

    /// <summary>The plan pane's details toggle: "Show details · tests, AI models and files per task" or "Hide details".</summary>
    public static string DetailsLabel(bool open) => open ? ConversationText.HideDetails : ConversationText.ShowDetails;

    /// <summary>A panel's codes toggle: "Show details" or "Hide details".</summary>
    public static string CodesLabel(bool open) => open ? ConversationText.HideCodes : ConversationText.ShowCodes;

    /// <summary>The chevron of a details toggle: down when open, right when closed.</summary>
    public static string Chevron(bool open) => open ? "\uE70D" : "\uE76C";

    /// <summary>The panel's action as the page's primary button (no plan to approve is shown).</summary>
    public static Visibility PanelPrimary(StatePanel? panel, bool primary) => Show(panel is { Action: not PanelAction.None } && primary);

    /// <summary>Why the panel's action is off, beside it (only when the panel has an action).</summary>
    public static Visibility PanelReason(StatePanel? panel, string reason) =>
        Show(panel is { Action: not PanelAction.None } && !string.IsNullOrEmpty(reason));

    /// <summary>The panel's action as a plain button: Approve plan is the one primary (one primary per page).</summary>
    public static Visibility PanelPlain(StatePanel? panel, bool primary) => Show(panel is { Action: not PanelAction.None } && !primary);

    public static Visibility PanelOffersService(StatePanel? panel) => Show(panel is { OffersService: true });

    public static Visibility PanelError(StatePanel? panel) => Show(panel is { IsError: true });

    public static Visibility PanelWarning(StatePanel? panel) => Show(panel is { IsError: false });

    public static string PanelCode(StatePanel? panel) => panel?.CodeLine ?? string.Empty;

    /// <summary>The plan pane's Approve footer: a plan not yet approved.</summary>
    public static Visibility ApproveArea(bool hasPane, bool approved) => Show(hasPane && !approved);

    /// <summary>The plan pane's placeholder while nothing is planned (PlannerStates A: "The plan will appear here").</summary>
    public static Visibility NoPane(bool hasPane) => Hide(hasPane);

    public static Visibility PaneErrors(PlanPane? pane) => Show(pane is { HasErrors: true });

    public static Visibility PaneWarnings(PlanPane? pane) => Show(pane is { HasWarnings: true });

    public static string ModeNote(bool autonomous) => autonomous ? ConversationText.AutonomousNote : ConversationText.GuidedNote;

    // M3-15, Settings.

    /// <summary>A problem the person must act on (red): a refused key, an unreachable address, a key Windows did not keep.</summary>
    public static Visibility ProblemRed(SettingsProblem? problem) => Show(problem is { Warning: false });

    /// <summary>A problem that is not the person's mistake (amber): out of credit, keys this Windows session cannot keep.</summary>
    public static Visibility ProblemAmber(SettingsProblem? problem) => Show(problem is { Warning: true });

    public static Visibility ProblemAction(SettingsProblem? problem) => Show(problem?.ActionText is not null);

    public static string ProblemTitle(SettingsProblem? problem) => problem?.Title ?? string.Empty;

    public static string ProblemBody(SettingsProblem? problem) => problem?.Body ?? string.Empty;

    public static string ProblemActionText(SettingsProblem? problem) => problem?.ActionText ?? string.Empty;

    public static string ProblemCode(SettingsProblem? problem) => problem?.Code ?? string.Empty;

    /// <summary>"Show details" / "Hide details".</summary>
    public static string DetailsWord(bool shown) => shown ? SettingsText.HideDetails : SettingsText.ShowDetails;

    public static Visibility ShowBoth(bool first, bool second) => Show(first && second);

    // M3-10: Needs you (gap1/NeedsYou, ApprovalComposite, Escalations, BlockedRetry).

    /// <summary>The kind's icon: a prompt for a command, a lock for a protected file, a warning for stuck work…</summary>
    public static string WaitGlyph(WaitKind kind) => kind switch
    {
        WaitKind.Command => "\uE756",
        WaitKind.ProtectedFile => "\uE72E",
        WaitKind.Stuck => "\uE7BA",
        WaitKind.Budget => "\uE8C7",
        WaitKind.Scope => "\uE8A5",
        WaitKind.Question => "\uE8BD",
        WaitKind.WeakenedChecks => "\uEA18",
        WaitKind.HostSetup => "\uE7F4",
        WaitKind.Held => "\uE769", // M3-33: on hold (gap3/HeldPlanFix)
        WaitKind.SameFile => "\uE8F1", // M3-39: two versions of one file (gap3/SameFile 7)
        _ => "\uE946",
    };

    /// <summary>Stuck work and weakened checks are drawn in the error colour; every other wait in amber.</summary>
    public static Visibility WaitError(WaitKind kind) => Show(kind is WaitKind.Stuck or WaitKind.WeakenedChecks);

    public static Visibility WaitWarn(WaitKind kind) => Hide(kind is WaitKind.Stuck or WaitKind.WeakenedChecks);

    /// <summary>"Show details" or "Hide details" on a Needs-you panel.</summary>
    public static string WaitDetails(bool open) => open ? NeedsYouText.HideDetails : NeedsYouText.ShowDetails;

    /// <summary>M3-09: the lane's spend details button, for Narrator: "Show spend details" or "Hide spend details".</summary>
    public static string SpendDetailsName(bool open) => open ? SpendText.HideSpendDetails : SpendText.ShowSpendDetails;

    public static bool Not(bool value) => !value;

    /// <summary>The note box in the panel itself (a question, weakened checks), not the stuck panel's note card.</summary>
    public static Visibility NoteInline(bool open, bool onRequest) => Show(open && !onRequest);

    /// <summary>"Copy", then "Copied".</summary>
    public static string CopyWord(bool copied) => copied ? NeedsYouText.Copied : NeedsYouText.Copy;

    /// <summary>A choice the panel offers (null: not offered by the runner, so not shown).</summary>
    public static Visibility Offered(WaitChoice? choice) => ShowIf(choice);

    /// <summary>The stuck panel's primary as a split button: only when a stronger try is offered beside it.</summary>
    public static Visibility OfferedSplit(WaitChoice? primary, WaitChoice? third, WaitKind kind) =>
        Show(primary is not null && third is not null && kind == WaitKind.Stuck);

    /// <summary>The primary as a plain button: always, except where the split button carries it.</summary>
    public static Visibility OfferedPlain(WaitChoice? primary, WaitChoice? third, WaitKind kind) =>
        Show(primary is not null && !(third is not null && kind == WaitKind.Stuck));

    /// <summary>The third choice as its own button (not on the stuck panel, where it is in the split button's menu).</summary>
    public static Visibility OfferedThird(WaitChoice? third, WaitKind kind) => Show(third is not null && kind is not (WaitKind.Stuck or WaitKind.Scope));

    /// <summary>M3-34: the scope panel's third choice ("Change the task") is behind More choices (gap1/Escalations B: two buttons).</summary>
    public static Visibility OfferedMore(WaitChoice? third, WaitKind kind) => Show(third is not null && kind == WaitKind.Scope);

    /// <summary>The panel's buttons, until an answer went through (then the outcome line takes their place).</summary>
    public static Visibility Unanswered(string? outcome) => Show(outcome is null);

    /// <summary>The budget panel's raise row, while it can raise and the answer has not gone through.</summary>
    public static Visibility RaiseRow(bool canRaise, string? outcome) => Show(canRaise && outcome is null);

    // M3-12, the Review page.
    public static Visibility ReviewEmpty(ReviewState state) => Show(state == ReviewState.Empty);

    public static Visibility ReviewLoading(ReviewState state, bool skeleton) => Show(state == ReviewState.Loading && skeleton);

    public static Visibility ReviewFailed(ReviewState state) => Show(state == ReviewState.Failed);

    public static Visibility ReviewContent(ReviewState state) => Show(state == ReviewState.Content);

    public static Visibility DiffLoading(DiffState state) => Show(state == DiffState.Loading);

    public static Visibility DiffReady(DiffState state) => Show(state == DiffState.Ready);

    public static Visibility DiffFailed(DiffState state) => Show(state == DiffState.Failed);

    public static Visibility ToneSuccess(ReviewTone tone) => Show(tone == ReviewTone.Success);

    public static Visibility ToneError(ReviewTone tone) => Show(tone == ReviewTone.Error);

    public static Visibility ToneMuted(ReviewTone tone) => Show(tone == ReviewTone.Muted);

    public static Visibility RowAdded(DiffRowKind kind) => Show(kind == DiffRowKind.Added);

    public static Visibility RowRemoved(DiffRowKind kind) => Show(kind == DiffRowKind.Removed);

    public static Visibility RowHunk(DiffRowKind kind) => Show(kind == DiffRowKind.Hunk);

    public static Visibility RowBlank(DiffRowKind kind) => Show(kind == DiffRowKind.Blank);
}
