using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Kodemancer.Presentation.Shell;

/// <summary>What the Board page shows while M3-06 does not draw the lane yet.</summary>
public enum BoardHostState
{
    /// <summary>Reading for the first time; the skeleton shows only after 300 ms (S5, S10).</summary>
    Opening,

    /// <summary>A repository without <c>.kodemancer</c> (S4).</summary>
    NewProject,

    /// <summary>The project was read; the lane, queue and ideas are M3-06's. A damaged state file shows its card (S7).</summary>
    Content,

    /// <summary>Nothing could be read (the folder is no longer a repository): the coded error, no snapshot.</summary>
    Failed,
}

/// <summary>S7's card: a feature whose state file cannot be read, with the file, the parser's words and the code.</summary>
public sealed record StateErrorCard(string SpecId, string Title, string Body, string File, string Detail, string Code, string Folder)
{
    public static StateErrorCard? For(ProjectView project)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (project.StateProblem is not { } p || p.File is null)
            return null;
        var rel = Path.GetRelativePath(project.Root, p.File).Replace('\\', '/');
        return new(p.SpecId, ShellText.FeatureCantBeShown(p.SpecId), ShellText.StateDamaged(p.SpecId), rel, p.Detail, p.Code,
            Path.GetDirectoryName(p.File)!);
    }
}

/// <summary>
/// M3-05: the Board page host: its header (title, the project line, New feature) and the shell-level states S4, S5 and
/// S7. The lane, cards, queue and ideas are M3-06's (vertical slice); this host keeps their slots.
/// </summary>
public sealed partial class BoardHostViewModel(ILauncher launcher, Action newFeature) : ObservableObject
{
    [ObservableProperty]
    public partial BoardHostState State { get; private set; } = BoardHostState.Opening;

    [ObservableProperty]
    public partial bool ShowSkeleton { get; private set; }

    [ObservableProperty]
    public partial string Subtitle { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string ProjectName { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial StateErrorCard? ErrorCard { get; private set; }

    /// <summary>The coded error when nothing could be read (<see cref="BoardHostState.Failed"/>).</summary>
    [ObservableProperty]
    public partial PresentationError? Failure { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NewFeatureCommand))]
    public partial bool CanCreateFeature { get; private set; }

    public void Apply(ProjectView? project, bool skeleton)
    {
        if (project is null)
            return;
        ProjectName = project.Name;
        Subtitle = BoardHeader.Subtitle(project);
        State = project.Phase switch
        {
            ProjectPhase.Opening => BoardHostState.Opening,
            ProjectPhase.Failed when project.Snapshot is null => BoardHostState.Failed,
            _ when project.Snapshot is { HasDeliveryFolder: false } => BoardHostState.NewProject,
            _ => BoardHostState.Content,
        };
        ShowSkeleton = State == BoardHostState.Opening && skeleton;
        ErrorCard = State == BoardHostState.Content ? StateErrorCard.For(project) : null;
        Failure = State == BoardHostState.Failed ? project.Error : null;
        CanCreateFeature = State is BoardHostState.NewProject or BoardHostState.Content;
    }

    [RelayCommand(CanExecute = nameof(CanCreateFeature))]
    private void NewFeature() => newFeature();

    [RelayCommand]
    private void OpenStateFolder()
    {
        if (ErrorCard is { } card)
            launcher.OpenFolder(card.Folder);
    }
}
