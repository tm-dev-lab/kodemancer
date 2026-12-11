using CommunityToolkit.Mvvm.Input;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Hosting.Delivery;
using Kodemancer.Presentation.Shell;

namespace Kodemancer.Presentation.Fix;

/// <summary>M3-33: what the person can do in the fix conversation: Approve fix, Ask for changes, Send, Stop, the mode switch, the links.</summary>
public sealed partial class FixViewModel
{
    private bool CanApprove() => State == FixState.Proposed && !IsApproving && Facts?.HasDraft == true;

    private bool CanSend() => State == FixState.Proposed && !IsApproving && ReplyText.Trim().Length > 0;

    private bool CanAsk() => State == FixState.Proposed && !IsApproving;

    /// <summary>Approve fix: its tasks join the feature (committed on its branch), which is reopened; the shell then starts the run.</summary>
    [RelayCommand(CanExecute = nameof(CanApprove))]
    private async Task Approve()
    {
        if (Root is not { } root || SpecId is not { } spec)
            return;
        var generation = _generation;
        var shown = Facts?.Plan?.Draft?.Fingerprint();
        IsApproving = true;
        OnPropertyChanged(nameof(IsBusy));
        ApproveOutcome outcome;
        try
        {
            outcome = await _deps.Planner.ApproveAsync(root, spec, shown).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            outcome = new ApproveOutcome(PlannerCallCodes.Internal(ex));
        }
        await OnUi(() =>
        {
            IsApproving = false;
            OnPropertyChanged(nameof(IsBusy));
            if (generation != _generation)
                return;
            if (outcome.Error is { } error)
            {
                // Nothing changed: the proposal stays, with why it was not approved (another feature holds the slot, M2-29).
                var busy = error.Code is RunnerCodes.AnotherFeatureActive or DeliveryCodes.LockHeld;
                var changed = error.Code == Core.Delivery.Fix.FixCodes.DraftChanged;
                (Message, MessageCode) = (busy ? FixText.OtherFeatureActive : changed ? FixText.DraftChanged : FixText.NotApproved, FixText.Code(error.Code));
                Announcement = Message;
                if (changed)
                    _ = ReloadAsync(); // the proposal as it is now, to read before approving
                return;
            }
            State = FixState.Approved;
            Message = FixText.Approved;
            Announcement = Message;
            Approved?.Invoke(spec);
        }).ConfigureAwait(false);
    }

    /// <summary>Ask for changes: the reply box takes the focus; Send sends the change.</summary>
    [RelayCommand(CanExecute = nameof(CanAsk))]
    private void AskForChanges() => RequestReply();

    /// <summary>Send: the change goes to the planner, which proposes the fix again.</summary>
    [RelayCommand(CanExecute = nameof(CanSend))]
    private Task Send()
    {
        var change = ReplyText.Trim();
        ReplyText = string.Empty;
        (Message, MessageCode) = (string.Empty, string.Empty);
        return CallAsync(change);
    }

    /// <summary>Stop: the planning stops; nothing is changed.</summary>
    [RelayCommand]
    private void Stop() => _cts?.Cancel();

    /// <summary>Plan the fix again after a problem: the saved proposal is shown, or the planner starts once more.</summary>
    [RelayCommand]
    private async Task TryAgain()
    {
        if (Root is null || SpecId is null)
            return;
        (Message, MessageCode, NeedsService) = (string.Empty, string.Empty, false);
        State = FixState.Loading;
        await ReloadAsync(planIfEmpty: true).ConfigureAwait(false);
    }

    [RelayCommand]
    private void GoToReport()
    {
        if (SpecId is { } spec)
            OpenReport?.Invoke(spec);
    }

    [RelayCommand]
    private void GoToSettings() => OpenSettings?.Invoke();

    [RelayCommand]
    private void ToggleDetails() => DetailsOpen = !DetailsOpen;

    [RelayCommand]
    private void ToggleCode() => CodeOpen = !CodeOpen;

    /// <summary>Autonomous on the fix's switch: M3-24's consent dialog for this feature; nothing changes until it is accepted.</summary>
    [RelayCommand]
    private Task ChooseAutonomous()
    {
        if (IsAutonomous || Consent.IsOpen || State != FixState.Proposed || Root is not { } root || SpecId is not { } spec)
            return Task.CompletedTask;
        return Consent.OpenAsync(root, spec, Title, Facts?.SpentUsd ?? 0m, Facts?.CapUsd);
    }

    /// <summary>Guided on the switch, as in the plan's (M3-15 review F-01): the feature's own consent is withdrawn.</summary>
    [RelayCommand]
    private Task ChooseGuided()
    {
        if (!IsAutonomous || State != FixState.Proposed || Root is not { } root || SpecId is not { } spec)
            return Task.CompletedTask;
        if (AutonomyConsents.ChooseGuided(new DeliveryPaths(root), spec) is { } withdrawn)
        {
            (Message, MessageCode) = (AutonomyText.NotWithdrawn, FixText.Code(withdrawn.Code));
            return Task.CompletedTask;
        }
        return ReloadAsync();
    }
}
