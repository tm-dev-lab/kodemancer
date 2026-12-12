using CommunityToolkit.Mvvm.Input;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Planner;
using Kodemancer.Hosting.Delivery;

namespace Kodemancer.Presentation.Shell;

/// <summary>M3-14: the Conversation's actions. One planner call at a time; its result lands only on the feature that asked.</summary>
public sealed partial class ConversationViewModel
{
    /// <summary>
    /// A planner call or an approval is in flight (for any feature): nothing else is sent until it ends. The shell turns
    /// Start planning and "Plan this" off while it holds, so a request is never dropped (it stays in the flyout).
    /// </summary>
    public bool IsBusy => _busySpec is not null || _approving is not null;

    /// <summary>
    /// New feature, "Start planning": the request on its new spec id (the flyout took the id), shown at once, then the planner
    /// (gap2/NewFeature). Called only while <see cref="IsBusy"/> is off; if a call slipped in, the request stays shown with
    /// "Planning stopped" and Continue planning sends it.
    /// </summary>
    public async Task StartNewAsync(string root, string specId, string request)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        ArgumentException.ThrowIfNullOrEmpty(specId);
        if (string.IsNullOrWhiteSpace(request))
            return;
        await OpenAsync(root, specId).ConfigureAwait(false);
        await OnUi(() =>
        {
            _pendingRequest = request.Trim();
            Update();
        }).ConfigureAwait(false);
        await CallAsync(new PlanCall(root, specId) { Request = request.Trim() }).ConfigureAwait(false);
    }

    /// <summary>An idea's "Plan this": the idea becomes a draft (its title is the request), then the planner runs on it.</summary>
    public async Task PlanIdeaAsync(string root, string specId)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        if (IsBusy)
            return; // never reached from the Board: "Plan this" is off while a call holds
        var drafted = IdeaService.ToDraft(new DeliveryPaths(root), specId);
        _starting = drafted is null ? specId : null; // the draft is not "stopped": its first call follows at once
        await OpenAsync(root, specId).ConfigureAwait(false);
        if (drafted is not null)
        {
            await OnUi(() =>
            {
                _last = new PlanCallResult(PlannerEnd.Failed, drafted.Code, drafted.Detail);
                Update();
            }).ConfigureAwait(false);
            return;
        }
        await CallAsync(new PlanCall(root, specId)).ConfigureAwait(false);
    }

    private bool CanSendAnswers() => AwaitsAnswers && !IsBusy && !NeedsService && Questions.All(q => q.Answer is not null);

    /// <summary>"Send answers": every chosen option with its note; the answered questions then stay visible.</summary>
    [RelayCommand(CanExecute = nameof(CanSendAnswers))]
    private Task SendAnswers()
    {
        if (!CanSendAnswers() || Root is not { } root || SpecId is not { } spec)
            return Task.CompletedTask;
        var answers = Questions.Select(q => q.Answer).OfType<PlanAnswer>().ToList();
        return CallAsync(new PlanCall(root, spec) { Answers = answers });
    }

    private bool CanSend() => CanReply && ReplyText.Trim().Length > 0;

    /// <summary>The reply box: a change to the plan (or to a draft that failed its checks), sent to the AI.</summary>
    [RelayCommand(CanExecute = nameof(CanSend))]
    private Task Send()
    {
        if (!CanSend() || Root is not { } root || SpecId is not { } spec)
            return Task.CompletedTask;
        var change = ReplyText.Trim();
        ReplyText = string.Empty;
        return CallAsync(new PlanCall(root, spec) { Change = change });
    }

    partial void OnReplyTextChanged(string value) => SendCommand.NotifyCanExecuteChanged();

    /// <summary>"Ask for changes": the reply box takes the focus; the plan changes only through the chat (owner Q4).</summary>
    [RelayCommand]
    private void AskForChanges() => ReplyRequested?.Invoke();

    /// <summary>
    /// "Approve plan": the checks run again (a task file edited by hand included), then the plan is committed. No AI runs:
    /// Approve says "Checking the plan…" (no thinking card, no Stop). Whatever happens, the page leaves that state.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanApprove))]
    private async Task Approve()
    {
        if (!CanApprove || Root is not { } root || SpecId is not { } spec)
            return;
        var generation = _generation;
        _approving = spec;
        _notApproved = null;
        Update();
        ApproveOutcome? outcome = null;
        try
        {
            outcome = await _planner.ApproveAsync(root, spec).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            outcome = new ApproveOutcome(PlannerCallCodes.Internal(ex));
        }
        finally
        {
            await OnUi(() =>
            {
                _approving = null;
                if (generation == _generation)
                    _notApproved = outcome?.Error;
                Update();
            }).ConfigureAwait(false);
        }
        await RefreshAsync().ConfigureAwait(false);
        if (outcome is { Error: null } && generation == _generation)
        {
            await OnUi(() =>
            {
                Approved?.Invoke(spec); // M3-28: the app builds it (now, or when its turn comes)
                _actions.OpenBoard();
            }).ConfigureAwait(false);
        }
    }

    /// <summary>Stop (PlannerStates A): the call ends at its next safe point; the request and answers are kept.</summary>
    [RelayCommand]
    private void Stop() => _cts?.Cancel();

    /// <summary>The state panel's one action (Try again, Continue planning, Ask the AI to fix it, Plan it again, Open the folder).</summary>
    private bool CanAct() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanAct))]
    private Task Act()
    {
        if (Root is not { } root || SpecId is not { } spec || IsBusy)
            return Task.CompletedTask;
        if (Panel?.Action == PanelAction.OpenFolder || State == ConversationState.Unreadable)
        {
            _launcher.OpenFolder(new DeliveryPaths(root).StateDir);
            return Task.CompletedTask;
        }
        // A new feature whose request never reached the disk is sent again; otherwise the planner goes on from its state.
        return CallAsync(new PlanCall(root, spec) { Request = _snapshot?.Phase is null ? _pendingRequest : null });
    }

    /// <summary>"Ask the AI to fix these" (PlannerStates D): a new turn; the snapshot lists the checks that fail.</summary>
    [RelayCommand(CanExecute = nameof(CanAct))]
    private Task FixProblems() => Root is { } root && SpecId is { } spec && !IsBusy ? CallAsync(new PlanCall(root, spec)) : Task.CompletedTask;

    [RelayCommand]
    private void OpenTaskFiles()
    {
        if (Root is not { } root || SpecId is not { } spec)
            return;
        var paths = new DeliveryPaths(root);
        _launcher.OpenFolder(Directory.Exists(paths.TasksDir(spec)) ? paths.TasksDir(spec) : paths.SpecDir(spec));
    }

    [RelayCommand]
    private void ToggleDetails() => ShowDetails = !ShowDetails;

    [RelayCommand]
    private void ToggleCodes() => ShowCodes = !ShowCodes;

    [RelayCommand]
    private void OpenSettings() => _actions.OpenSettings();

    [RelayCommand]
    private void OpenBoard() => _actions.OpenBoard();

    [RelayCommand]
    private void NewFeature() => _actions.NewFeature();

    /// <summary>Autonomous on the plan's switch: M3-24's consent dialog for this feature; nothing changes until it is accepted.</summary>
    [RelayCommand]
    private Task ChooseAutonomous()
    {
        if (IsAutonomous || Consent.IsOpen || IsApproved || Root is not { } root || SpecId is not { } spec)
            return Task.CompletedTask;
        return Consent.OpenAsync(root, spec, Title, _snapshot?.PlanningUsd ?? 0m, null);
    }

    /// <summary>
    /// Guided on the switch, as on the Board's lane (M3-15 review F-01): the feature's own consent is withdrawn and, under a project
    /// consent, the feature is marked Guided; a failed save keeps Autonomous.
    /// </summary>
    [RelayCommand]
    private Task ChooseGuided()
    {
        if (!IsAutonomous || IsApproved || Root is not { } root || SpecId is not { } spec)
            return Task.CompletedTask;
        var withdrawn = AutonomyConsents.ChooseGuided(new DeliveryPaths(root), spec);
        if (withdrawn is not null)
        {
            _modeProblem = new PresentationError(withdrawn.Code, withdrawn.Detail);
            Update();
            return Task.CompletedTask;
        }
        _modeProblem = null;
        return RefreshAsync();
    }

    /// <summary>One planner call: thinking while it runs, then how it ended, then the disk read again. Whatever happens, it ends.</summary>
    private async Task CallAsync(PlanCall call)
    {
        var start = new TaskCompletionSource<bool>();
        await OnUi(() =>
        {
            if (IsBusy)
            {
                _starting = null;
                // Another call holds: a new feature's request that reached no planner shows "Planning stopped" with
                // Continue planning, never a request with nothing after it.
                if (SpecId == call.SpecId && _busySpec != call.SpecId && _approving != call.SpecId && call.Request is not null)
                {
                    _last = new PlanCallResult(PlannerEnd.Cancelled, PlannerCodes.PlannerStopped, null);
                    Update();
                }
                start.SetResult(false);
                return;
            }
            _busySpec = call.SpecId;
            _starting = null;
            _cts = new CancellationTokenSource();
            _last = null;
            _notApproved = null;
            Update();
            start.SetResult(true);
        }).ConfigureAwait(false);
        if (!await start.Task.ConfigureAwait(false))
            return;
        PlanCallResult? result = null;
        try
        {
            result = await _planner.RunAsync(call, _cts!.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            result = new PlanCallResult(PlannerEnd.Cancelled, PlannerCodes.PlannerStopped, null);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            var error = PlannerCallCodes.Internal(ex);
            result = new PlanCallResult(PlannerEnd.Failed, error.Code, error.Detail);
        }
        finally
        {
            await OnUi(() =>
            {
                _busySpec = null;
                _cts?.Dispose();
                _cts = null;
                if (SpecId == call.SpecId)
                {
                    _rereading = call.SpecId; // cleared by the read below, not by one started mid-call
                    _rereadAfter = Interlocked.Read(ref _reads);
                }
                if (result is not null && SpecId == call.SpecId)
                    _last = result.End is PlannerEnd.Planned or PlannerEnd.NeedsYou && result.Code != PlannerCodes.PendingQuestions ? null : result;
                Update();
            }).ConfigureAwait(false);
        }
        await RefreshAsync().ConfigureAwait(false);
    }

    private void NotifyCommands()
    {
        SendAnswersCommand.NotifyCanExecuteChanged();
        SendCommand.NotifyCanExecuteChanged();
        ApproveCommand.NotifyCanExecuteChanged();
        ActCommand.NotifyCanExecuteChanged();
        FixProblemsCommand.NotifyCanExecuteChanged();
    }
}
