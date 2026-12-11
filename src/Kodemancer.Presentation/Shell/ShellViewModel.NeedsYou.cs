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
            OpenHeld = (spec, report) => OpenFinish(report ? ShellPage.Report : ShellPage.FinalCheck, spec), // M3-13 review round 2
        };
        Waits.Answered += () =>
        {
            _runs.Kick(); // the answered feature goes on (nothing starts while paused or while the command line holds the run)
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
}
