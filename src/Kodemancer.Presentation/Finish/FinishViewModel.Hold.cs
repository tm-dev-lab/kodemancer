using CommunityToolkit.Mvvm.Input;

namespace Kodemancer.Presentation.Finish;

/// <summary>
/// M3-33 (gap3/HeldPlanFix 1, 2 and 5): the held panel's actions. Plan the fix opens the feature's fix conversation (the shell's);
/// "Use another AI service" opens Settings; Check again (the check could not run) is <see cref="CheckAgainCommand"/>.
/// </summary>
public sealed partial class FinishViewModel
{
    /// <summary>Plan the fix: Conversation opens on the feature's fix (the shell's).</summary>
    public Action<string>? PlanFix { get; set; }

    /// <summary>"Use another AI service" under Check again: Settings, where the AI services are.</summary>
    public Action? OpenSettings { get; set; }

    [RelayCommand]
    private void GoToPlanFix()
    {
        if (SpecId is { } specId && (Delivery?.Hold ?? FinalCheck?.Hold) is { CanPlanFix: true })
            PlanFix?.Invoke(specId);
    }

    [RelayCommand]
    private void GoToSettings() => OpenSettings?.Invoke();
}
