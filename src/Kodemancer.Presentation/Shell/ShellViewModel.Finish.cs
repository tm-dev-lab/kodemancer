using Kodemancer.Presentation.Finish;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// M3-13: the end of a feature behind the shell: Final check (frame 7), Delivery (frame 8) and the Final report. They follow the
/// open project (the active feature, else the one completed last); the Board's lane opens the final check, its "Last delivered"
/// line the delivery. A proposed final fix is answered through M3-10's own panel and options, and the feature then goes on.
/// </summary>
public sealed partial class ShellViewModel
{
    /// <summary>The three pages' view model.</summary>
    public FinishViewModel Finish { get; private set; } = null!;

    private void SetUpFinish()
    {
        Finish = new FinishViewModel(new FinishDeps(_services.Dispatcher, _services.Time, _services.Clipboard, _services.Launcher,
            root => Caps.RunCapUsd(root), _services.CheckHandoff, specId => Waits.FinalFixPanel(specId)))
        {
            OpenBoard = () => Navigate(ShellPage.Board),
            OpenDelivery = () => Navigate(ShellPage.Delivery),
            OpenReport = () => Navigate(ShellPage.Report),
            OpenFinalCheck = () => Navigate(ShellPage.FinalCheck),
            TryAutonomous = () => Navigate(ShellPage.Settings),
            CheckFinalAgain = specId => _runs.CheckFinalAgain(specId), // review round 2: held_not_checked runs the check once more
        };
        Finish.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(FinishViewModel.FinalCheckWord) or nameof(FinishViewModel.DeliveryWord) or nameof(FinishViewModel.ReportWord)
                && Page is ShellPage.FinalCheck or ShellPage.Delivery or ShellPage.Report)
                OnPropertyChanged(nameof(SceneState));
        };
        _runs.Delivery += Finish.OnDelivery;
        Board.OpenFinalCheck = () => OpenFinish(ShellPage.FinalCheck, null);
        Board.OpenDelivery = specId => OpenFinish(ShellPage.Delivery, specId);
    }

    /// <summary>The page's harness word while one of the three pages is shown.</summary>
    private string FinishScene => Page switch
    {
        ShellPage.FinalCheck => Finish.FinalCheckWord,
        ShellPage.Delivery => Finish.DeliveryWord,
        _ => Finish.ReportWord,
    };

    /// <summary>A Board link: the page, on the named feature (pinned) or on the one the project follows.</summary>
    private void OpenFinish(ShellPage page, string? specId)
    {
        if (Project is not { } project)
            return;
        if (specId is null)
            Finish.Unpin();
        else
            _ = Finish.OpenAsync(project.Root, specId);
        Navigate(page);
    }

    private void SeeFinishPage(ShellPage page) => Finish.Shown = page switch
    {
        ShellPage.FinalCheck => FinishPageKind.FinalCheck,
        ShellPage.Delivery => FinishPageKind.Delivery,
        ShellPage.Report => FinishPageKind.Report,
        _ => null,
    };
}
