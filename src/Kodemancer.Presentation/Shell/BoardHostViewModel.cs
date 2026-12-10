using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kodemancer.Presentation.Board;

namespace Kodemancer.Presentation.Shell;

/// <summary>What the Board page shows.</summary>
public enum BoardHostState
{
    /// <summary>Reading for the first time; the skeleton shows only after 300 ms (S5, S10).</summary>
    Opening,

    /// <summary>A repository without <c>.kodemancer</c> (S4).</summary>
    NewProject,

    /// <summary>The project was read: the lane or "No feature is running", then In line and Ideas. A damaged state file shows its card (S7).</summary>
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
/// S7. M3-06 (vertical slice, read-only): the active lane (<see cref="Lane"/>, updated in place so a card that changes
/// column can move), "No feature is running", In line and Ideas. No actions here: the approval and stuck panels are M3-10's,
/// Open on a row is M3-14's.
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

    /// <summary>The active feature's lane (frames 2 and 5); <see cref="LaneViewModel.HasLane"/> is false when none is active.</summary>
    public LaneViewModel Lane { get; } = new();

    /// <summary>Content with no active feature and nothing damaged: "No feature is running" (slice S6).</summary>
    [ObservableProperty]
    public partial bool ShowNoFeature { get; private set; }

    [ObservableProperty]
    public partial string NoFeatureBody { get; private set; } = string.Empty;

    /// <summary>Content: In line and Ideas below the lane.</summary>
    [ObservableProperty]
    public partial bool ShowLists { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasQueue))]
    public partial IReadOnlyList<QueueRow> Queue { get; private set; } = [];

    [ObservableProperty]
    public partial string QueueCaption { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasIdeas))]
    public partial IReadOnlyList<IdeaRow> Ideas { get; private set; } = [];

    /// <summary>The lane's digest for the harness's report (<see cref="LaneViewModel.Digest"/>); changes on every move.</summary>
    [ObservableProperty]
    public partial string Digest { get; private set; } = string.Empty;

    public bool HasQueue => Queue.Count > 0;

    public bool HasIdeas => Ideas.Count > 0;

    public void Apply(ProjectView? project, bool skeleton, DateTimeOffset now)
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
        ApplyContent(State == BoardHostState.Content ? project.Snapshot : null, ErrorCard is null, now);
    }

    /// <summary>
    /// The lists show whenever the project was read; the lane and the no-feature panel only without a damaged state file
    /// (S7 leaves the lane out instead of guessing).
    /// </summary>
    private void ApplyContent(ProjectSnapshot? snapshot, bool laneReadable, DateTimeOffset now)
    {
        var active = laneReadable ? snapshot?.Active : null;
        Lane.Apply(active is null ? null : BoardDisplay.Lane(active));
        ShowNoFeature = laneReadable && snapshot is { Active: null };
        NoFeatureBody = snapshot is null ? string.Empty : BoardDisplay.NoFeatureBody(snapshot.Queue);
        ShowLists = snapshot is not null;
        Queue = snapshot is null ? [] : BoardDisplay.Queue(snapshot.Queue);
        QueueCaption = BoardDisplay.QueueCaption(active);
        Ideas = snapshot is null ? [] : BoardDisplay.Ideas(snapshot.Ideas, now);
        Digest = Lane.Digest;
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
