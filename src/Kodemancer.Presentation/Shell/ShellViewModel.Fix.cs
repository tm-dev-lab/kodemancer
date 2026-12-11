using Kodemancer.Presentation.Fix;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// M3-33: Plan the fix from the shell. The held panels (Delivery, Final check, Needs you) open Conversation on the feature's fix;
/// one plan at a time (a fix being planned turns Start planning off, as a plan does); Approve fix kicks the run, which resumes
/// the reopened feature (it holds the project's slot); the title bar says "Planning a fix" with what was spent.
/// </summary>
public sealed partial class ShellViewModel
{
    /// <summary>The fix conversation (gap3/HeldPlanFix 3), shown on the Conversation page while it is open.</summary>
    public FixViewModel FixPlan { get; private set; } = null!;

    private void SetUpFix()
    {
        FixPlan = new FixViewModel(new FixDeps(_services.FixPlanner, _services.Dispatcher, root => SettingsCap(root)(),
            new AutonomyConsentViewModel(_services.Processes, _services.Time)))
        {
            Approved = _ =>
            {
                // The reopened feature is active: it resumes (or waits while the project is paused). M3-38: the name and email first.
                StartWithIdentity(_runs.Kick);
                ReloadSoon();
            },
            OpenReport = specId => OpenFinish(ShellPage.Report, specId),
            OpenSettings = () => Navigate(ShellPage.Settings),
        };
        FixPlan.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(FixViewModel.Scene) or nameof(FixViewModel.State):
                    OnPropertyChanged(nameof(IsModalOpen));
                    OnPropertyChanged(nameof(SceneState));
                    SyncPlanning();
                    SyncFixChip();
                    break;
                case nameof(FixViewModel.IsBusy):
                    SyncPlanning();
                    break;
                case nameof(FixViewModel.Facts):
                    SyncFixChip();
                    break;
            }
        };
        FixPlan.Consent.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AutonomyConsentViewModel.IsOpen))
            {
                OnPropertyChanged(nameof(IsModalOpen));
                OnPropertyChanged(nameof(SceneState));
            }
        };
        Finish.PlanFix = OpenFixPlan;
        Finish.OpenSettings = () => Navigate(ShellPage.Settings);
    }

    /// <summary>Plan the fix: Conversation on the held feature's fix (the saved proposal, or the planner starts).</summary>
    private void OpenFixPlan(string specId)
    {
        if (Project is not { } project || Conversation.IsBusy)
            return; // one plan at a time: a feature being planned keeps the planner
        NewFeature.Close();
        Navigate(ShellPage.Conversation);
        _ = FixPlan.OpenAsync(project.Root, specId);
    }

    /// <summary>Conversation leaves the fix for a feature's plan (New feature, Open, Plan this, Start planning).</summary>
    private void LeaveFix()
    {
        if (FixPlan.IsOpen && !FixPlan.IsBusy)
            FixPlan.Close();
    }

    /// <summary>The fix the title bar names: open, not approved, on a held feature; null otherwise.</summary>
    private FixingChip? Fixing() => FixPlan is { IsOpen: true, Facts: { Hold: not null, IsApproved: false } facts } && FixPlan.State != FixState.Approved
        ? new FixingChip(facts.SpentUsd, facts.CapUsd) : null;

    private void SyncFixChip()
    {
        if (Project is { } project)
            Chip = TitleChip.For(project with { Fixing = Fixing() });
    }
}
