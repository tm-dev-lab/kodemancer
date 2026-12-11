using CommunityToolkit.Mvvm.ComponentModel;
using Kodemancer.Core.Delivery.Planner;
using Kodemancer.Presentation.Session;
using Kodemancer.Presentation.Shell;

namespace Kodemancer.Presentation.Fix;

/// <summary>Where the fix conversation stands.</summary>
public enum FixState
{
    Closed,
    Loading,

    /// <summary>The planner is looking at what went wrong (no proposal yet, or a change asked for).</summary>
    Thinking,

    /// <summary>A proposal waits for Approve fix or Ask for changes.</summary>
    Proposed,

    /// <summary>The fix was approved: its tasks belong to the feature, which is built again.</summary>
    Approved,

    /// <summary>Something stopped it (no AI service, the planning stopped, nothing proposed, not held, unreadable): words, then the code.</summary>
    Problem,
}

/// <summary>What the fix conversation needs from the shell.</summary>
/// <param name="SettingsCap">Settings' "For each feature" limit of a project (null: none), with the covering consent's.</param>
public sealed record FixDeps(IFixPlanner Planner, IUiDispatcher Dispatcher, Func<string, decimal?> SettingsCap, AutonomyConsentViewModel Consent);

/// <summary>
/// M3-33 (gap3/HeldPlanFix 3): Plan the fix. Conversation opens on the held feature with its context card; the planner explains
/// what went wrong and proposes a small fix for the same feature; Approve fix adds its tasks to that feature (the shell then
/// starts the run: <see cref="Approved"/>), Ask for changes sends a change. The proposal is read from the feature's fix plan
/// file, so reopening never calls the model again. Results, never exceptions; the planner runs off the UI thread.
/// </summary>
public sealed partial class FixViewModel : ObservableObject
{
    private readonly FixDeps _deps;
    private CancellationTokenSource? _cts;
    private int _generation;

    public FixViewModel(FixDeps deps)
    {
        _deps = deps ?? throw new ArgumentNullException(nameof(deps));
        Consent.Closed += accepted =>
        {
            if (accepted)
                _ = ReloadAsync();
        };
    }

    /// <summary>The Autonomous consent of the fix's "How it runs" switch (M3-24's, for this feature).</summary>
    public AutonomyConsentViewModel Consent => _deps.Consent;

    public string? Root { get; private set; }

    public string? SpecId { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOpen), nameof(IsThinking), nameof(IsProposed), nameof(Scene), nameof(HasProblem))]
    [NotifyCanExecuteChangedFor(nameof(ApproveCommand), nameof(SendCommand), nameof(AskForChangesCommand))]
    public partial FixState State { get; private set; }

    public bool IsOpen => State != FixState.Closed;

    public bool IsThinking => State == FixState.Thinking;

    public bool IsProposed => State == FixState.Proposed;

    public bool HasProblem => State == FixState.Problem;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    public partial FixPage? Page { get; private set; }

    public string Title => Page?.Title ?? string.Empty;

    [ObservableProperty]
    public partial FixFacts? Facts { get; private set; }

    /// <summary>The plain problem or outcome line ("Fix approved. …", "No AI service is ready …").</summary>
    [ObservableProperty]
    public partial string Message { get; private set; } = string.Empty;

    /// <summary>"Code: …" behind details.</summary>
    [ObservableProperty]
    public partial string MessageCode { get; private set; } = string.Empty;

    /// <summary>The problem is that no AI service is ready: Settings is offered.</summary>
    [ObservableProperty]
    public partial bool NeedsService { get; private set; }

    [ObservableProperty]
    public partial bool IsAutonomous { get; private set; }

    [ObservableProperty]
    public partial bool DetailsOpen { get; set; }

    /// <summary>The message's code is shown (behind "Show details", as on the other pages).</summary>
    [ObservableProperty]
    public partial bool CodeOpen { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    public partial string ReplyText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ApproveText))]
    [NotifyCanExecuteChangedFor(nameof(ApproveCommand), nameof(SendCommand), nameof(AskForChangesCommand))]
    public partial bool IsApproving { get; private set; }

    public string ApproveText => IsApproving ? FixText.Approving : FixText.ApproveFix;

    /// <summary>What a screen reader is told once, on a real change: a proposal arrived, the fix was approved, a problem.</summary>
    [ObservableProperty]
    public partial string Announcement { get; private set; } = string.Empty;

    /// <summary>The scene word of the UI harness.</summary>
    public string Scene => Consent.IsOpen ? "autonomous-consent" : State.ToString().ToLowerInvariant();

    /// <summary>The fix was approved (on the UI thread): the shell starts the run when nothing else is building.</summary>
    public Action<string>? Approved { get; set; }

    /// <summary>"Open the report" on the context card.</summary>
    public Action<string>? OpenReport { get; set; }

    /// <summary>"Add an AI service" when none is ready.</summary>
    public Action? OpenSettings { get; set; }

    /// <summary>Ask for changes: the reply box takes the focus.</summary>
    public event Action? ReplyRequested;

    /// <summary>The planning runs: one plan at a time (the shell turns Start planning off meanwhile).</summary>
    public bool IsBusy => State == FixState.Thinking || IsApproving;

    /// <summary>
    /// Plan the fix on <paramref name="specId"/>: the proposal saved for it is shown as it is; with none, the planner starts.
    /// </summary>
    public async Task OpenAsync(string root, string specId)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        ArgumentException.ThrowIfNullOrEmpty(specId);
        if (State != FixState.Closed && Root == root && SpecId == specId && State != FixState.Problem)
            return; // already open on it (a second Plan the fix never starts a second planning)
        Cancel();
        (Root, SpecId, Page, Facts, Message, MessageCode, NeedsService, DetailsOpen, ReplyText) = (root, specId, null, null, string.Empty, string.Empty, false, false, string.Empty);
        State = FixState.Loading;
        await ReloadAsync(planIfEmpty: true).ConfigureAwait(false);
    }

    /// <summary>Leaves the fix conversation (another feature opened in Conversation, the project closed); a running planning stops.</summary>
    public void Close()
    {
        Cancel();
        Consent.Cancel();
        (Root, SpecId, Page, Facts) = (null, null, null, null);
        State = FixState.Closed;
        OnPropertyChanged(nameof(IsBusy));
    }

    private void Cancel()
    {
        _generation++;
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
    }

    /// <summary>Reads the fix again (after a call, an approval, a consent); with <paramref name="planIfEmpty"/>, starts the planner when nothing was proposed.</summary>
    public async Task ReloadAsync(bool planIfEmpty = false)
    {
        if (Root is not { } root || SpecId is not { } spec)
            return;
        var generation = _generation;
        var read = await Task.Run(() => FixReader.Read(root, spec, _deps.SettingsCap(root))).ConfigureAwait(false);
        var plan = false;
        await OnUi(() =>
        {
            if (generation != _generation)
                return;
            if (!read.TryGetValue(out var facts))
            {
                Fail(FixText.NotReadable, read.Error.Code, service: false);
                return;
            }
            Apply(facts);
            plan = planIfEmpty && facts.Hold is { CanPlanFix: true } && !facts.HasDraft && !facts.IsApproved;
        }).ConfigureAwait(false);
        if (plan)
            await CallAsync(change: null).ConfigureAwait(false);
    }

    private void Apply(FixFacts facts)
    {
        var before = State;
        Facts = facts;
        Page = FixDisplay.Page(facts);
        IsAutonomous = facts.Autonomous;
        if (facts.IsApproved)
        {
            State = FixState.Approved;
            Message = FixText.Approved;
        }
        else if (facts.Hold is not { CanPlanFix: true })
        {
            Fail(FixText.NotHeld, Core.Delivery.Fix.FixCodes.NotHeld, service: false);
        }
        else if (facts.HasDraft)
        {
            State = FixState.Proposed;
            if (before is FixState.Thinking)
                Announcement = FixText.OnTheRight(facts.DraftTasks.Count);
        }
        else if (State is FixState.Loading)
        {
            State = FixState.Thinking; // the planner starts at once
        }
        OnPropertyChanged(nameof(IsBusy));
    }

    private void Fail(string message, string code, bool service)
    {
        (Message, MessageCode, NeedsService) = (message, FixText.Code(code), service);
        State = FixState.Problem;
        Announcement = message;
        OnPropertyChanged(nameof(IsBusy));
    }

    /// <summary>One planner call: thinking while it runs, then how it ended, then the files read again.</summary>
    private async Task CallAsync(string? change)
    {
        if (Root is not { } root || SpecId is not { } spec)
            return;
        var generation = _generation;
        var cts = new CancellationTokenSource();
        await OnUi(() =>
        {
            _cts = cts;
            State = FixState.Thinking;
            OnPropertyChanged(nameof(IsBusy));
        }).ConfigureAwait(false);
        PlanCallResult result;
        try
        {
            result = await _deps.Planner.PlanAsync(new FixCall(root, spec) { Change = change, CapUsd = Facts?.CapUsd }, cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            var error = PlannerCallCodes.Internal(ex);
            result = new PlanCallResult(PlannerEnd.Failed, error.Code, error.Detail);
        }
        if (generation != _generation)
            return; // closed or opened on another feature meanwhile
        await ReloadAsync().ConfigureAwait(false);
        await OnUi(() =>
        {
            if (generation != _generation || State == FixState.Proposed && result.End == PlannerEnd.Planned)
                return;
            if (result.End != PlannerEnd.Planned || Facts?.HasDraft != true)
            {
                var service = result.Code == PlannerCodes.PlannerUnavailable;
                var message = service ? FixText.NoService
                    : result.End == PlannerEnd.BudgetExceeded ? FixText.OverLimit
                    : result.Code == Core.Delivery.Fix.FixCodes.SpendUnknown ? FixText.SpendUnknown
                    : result.Code == Hosting.ProjectSettingsStore.LimitsLostCode ? Shell.RunText.LimitsLost // M3-36 review F-01
                    : result.End == PlannerEnd.Cancelled ? FixText.NotStarted : FixText.NoFix;
                Fail(message, result.Code, service);
            }
        }).ConfigureAwait(false);
    }

    private Task OnUi(Action action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _deps.Dispatcher.Post(() =>
        {
            try
            {
                action();
            }
            finally
            {
                done.TrySetResult();
            }
        });
        return done.Task;
    }

    private void RequestReply() => ReplyRequested?.Invoke();
}
