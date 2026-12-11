using Kodemancer.Presentation.Intake;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// M3-23: the project intake in the shell. The Board's panel follows every reload (<see cref="IntakeViewModel.Follow"/>);
/// a written summary opens the result page (<see cref="ShellPage.Profile"/>); a clone without local state is rebuilt from Git
/// before the first read. None of it calls a model: only Analyze project (and Ask for changes on the result page) does.
/// </summary>
public sealed partial class ShellViewModel
{
    private IntakeViewModel? _intake;
    private ProfileViewModel? _profile;

    /// <summary>The Board's intake panel (gap2/Intake, IntakeEdges).</summary>
    public IntakeViewModel Intake => _intake ??= CreateIntake();

    /// <summary>The result page (gap2/IntakeResult).</summary>
    public ProfileViewModel Profile => _profile ??= CreateProfile();

    private IntakeViewModel CreateIntake()
    {
        var intake = new IntakeViewModel(_services.Intake, _services.Dispatcher, _services.Time,
            new IntakeActions(OpenNewFeature, () => Navigate(ShellPage.Settings), OpenSummary));
        intake.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(IntakeViewModel.Word))
            {
                IntakeSubtitle();
                OnPropertyChanged(nameof(SceneState));
            }
        };
        return intake;
    }

    private ProfileViewModel CreateProfile()
    {
        var profile = new ProfileViewModel(_services.Intake, _services.Dispatcher, () =>
        {
            Intake.CheckAgainCommand.Execute(null); // the summary was checked: the panel reads it again
            Navigate(ShellPage.Board);
        });
        profile.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(ProfileViewModel.Word) && Page == ShellPage.Profile)
                OnPropertyChanged(nameof(SceneState));
        };
        return profile;
    }

    private void FollowIntake(ProjectView? project)
    {
        Intake.Follow(project);
        if (project is null && Page == ShellPage.Profile)
            SetPage(ShellPage.Start, remember: false);
    }

    /// <summary>While the panel shows (not the rebuilt card), the Board's header says "ledgerly · new to Kodemancer".</summary>
    private void IntakeSubtitle()
    {
        if (Project is { } project)
            Board.UseSubtitle(IntakeHeader() ?? BoardHeader.Subtitle(project, Waits.Count));
    }

    /// <summary>The header the panel asks for, or null for the Board's own.</summary>
    private string? IntakeHeader() => Intake.IsVisible && !Intake.IsRebuilt && !Intake.IsReview ? Intake.Subtitle : null;

    /// <summary>A summary was written, or "Open the summary": the result page on the project's profile.</summary>
    private void OpenSummary(string root)
    {
        if (Project is not { } project || project.Root != root)
            return;
        Profile.Open(root, project.Name);
        Navigate(ShellPage.Profile);
        OnPropertyChanged(nameof(SceneState));
    }

    /// <summary>M3-23 edge A: a project set up elsewhere (specs or integration branches, no local state) is rebuilt from Git.</summary>
    private async Task RebuildAsync(string root, int generation)
    {
        var report = await _services.Intake.RebuildAsync(root, _services.Time.GetUtcNow()).ConfigureAwait(true);
        if (generation == _openGeneration && report.Any)
            Intake.ShowRebuilt(report);
    }
}
