using CommunityToolkit.Mvvm.Input;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// M3-10: Needs you in the shell. One list (<see cref="Waits"/>) feeds the page, the panel under the Board's lane and the
/// navigation card; Ctrl+4 and the card open the page on its first item; a stopped feature's "See what's stuck" opens it on that
/// feature's item. An answer (a command allowed or refused, a wait answered, a limit raised) starts what can run, as the Board's
/// Continue does, and the Board rereads the files at once.
/// </summary>
public sealed partial class ShellViewModel
{
    /// <summary>Everything that waits for the human (gap1/NeedsYou).</summary>
    public NeedsYouViewModel Waits { get; private set; } = null!;

    private void SetUpNeedsYou()
    {
        Waits = new NeedsYouViewModel(new NeedsYouServices(_services.Time, _services.Dispatcher, _services.Clipboard, _services.Launcher,
            (request, decision) => _runs.ResolveAsync(request, decision), _services.AnswerWait, _services.ContinueWait))
        {
            OpenQuestions = OpenFeature,
            OpenHeld = OpenHeld, // M3-13 review round 2, M3-33
            OpenIdentity = OpenIdentityForm, // M3-38
        };
        Waits.Answered += () =>
        {
            StartWithIdentity(_runs.Kick); // M3-38 (Approve fix among them); the answered feature goes on (nothing starts while paused or while the command line holds the run)
            ReloadSoon();
        };
        Waits.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(NeedsYouViewModel.Word) && Page == ShellPage.NeedsYou)
                OnPropertyChanged(nameof(SceneState));
        };
        _runs.ApprovalsChanged += () =>
        {
            if (Project is { } project)
                Show(project);
        };
        Board.OpenNeedsYou = specId =>
        {
            Navigate(ShellPage.NeedsYou);
            Waits.SelectFeature(specId);
        };
    }

    /// <summary>Ctrl+4 (S11) and the navigation's card: the Needs you page, on its first item.</summary>
    [RelayCommand]
    private void GoToNeedsYou()
    {
        if (!HasProject)
        {
            Navigate(ShellPage.Start);
            return;
        }
        Navigate(ShellPage.NeedsYou);
        if (Waits.Rows is [var first, ..])
            Waits.Select(first.Key);
    }

    /// <summary>
    /// A held feature's choice in Needs you: its report or final check; M3-33's Plan the fix (Conversation on the fix), Check again
    /// (the final check once more through the app's run, then its page) or "Use another AI service" (Settings).
    /// </summary>
    private void OpenHeld(string specId, string option)
    {
        switch (option)
        {
            case DecisionPanelViewModel.PlanFixOption:
                OpenFixPlan(specId);
                break;
            case DecisionPanelViewModel.CheckFinalOption:
                // Refused (a run is live, paused): the Delivery page says why with its own Check again.
                // M3-38: the name and email first; cancelled, the Delivery page says the check did not start.
                StartWithIdentity(() =>
                    {
                        var refused = _runs.CheckFinalAgain(specId);
                        OpenFinish(refused is null ? ShellPage.FinalCheck : ShellPage.Delivery, specId);
                        Finish.ReportFinalAgain(refused); // replaces an earlier "did not start" line with what happened now
                    },
                    () => _ = FinalNotStartedAsync(specId));
                break;
            case DecisionPanelViewModel.SettingsOption:
                Navigate(ShellPage.Settings);
                break;
            case DecisionPanelViewModel.SameFileJoinOption or DecisionPanelViewModel.SameFileKeepMineOption
                or DecisionPanelViewModel.SameFileKeepAiOption or DecisionPanelViewModel.SameFileDifferencesOption:
                _ = OpenSameFileAsync(specId, option); // M3-39: answered on the feature's Delivery page (one place saves answers)
                break;
            default:
                OpenFinish(option == DecisionPanelViewModel.OpenReportOption ? ShellPage.Report : ShellPage.FinalCheck, specId);
                break;
        }
    }

    /// <summary>
    /// M3-39 (frame 7): Needs you's choice opens the feature's Delivery page and answers there (every file the same choice), or opens
    /// it on the differences. Never answered without the person's click.
    /// </summary>
    private async Task OpenSameFileAsync(string specId, string option)
    {
        if (Project is not { } project)
            return;
        Navigate(ShellPage.Delivery);
        await Finish.OpenAsync(project.Root, specId).ConfigureAwait(true);
        switch (option)
        {
            case DecisionPanelViewModel.SameFileDifferencesOption:
                Finish.OpenDifferences();
                break;
            default:
                await Finish.AnswerFromNeedsYou(option switch
                {
                    DecisionPanelViewModel.SameFileJoinOption => Core.Delivery.Runner.SameFileChoice.Join,
                    DecisionPanelViewModel.SameFileKeepMineOption => Core.Delivery.Runner.SameFileChoice.KeepMine,
                    _ => Core.Delivery.Runner.SameFileChoice.KeepAi,
                }).ConfigureAwait(true);
                break;
        }
    }

    /// <summary>The form was cancelled: the feature's Delivery page, then (once it is read, so no reload clears it) why nothing ran.</summary>
    private async Task FinalNotStartedAsync(string specId)
    {
        if (Project is not { } project)
            return;
        Navigate(ShellPage.Delivery);
        await Finish.OpenAsync(project.Root, specId).ConfigureAwait(true);
        Finish.ReportFinalNotStarted();
    }
}
