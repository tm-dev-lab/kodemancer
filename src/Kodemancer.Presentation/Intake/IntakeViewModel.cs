using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Intake;
using Kodemancer.Hosting.Delivery;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Session;
using Kodemancer.Presentation.Shell;

namespace Kodemancer.Presentation.Intake;

/// <summary>
/// M3-23 (gap2/Intake, IntakeEdges): the Board's project-intake panel. A repository with code and no feature yet gets the
/// offer, read without any model call (opening a project never spends, owner); the analysis starts only from Analyze project.
/// The panel follows the profile and the intake's own state, not the <c>.kodemancer</c> folder (a stopped analysis writes
/// its state there and still shows here). Odd Git states, a large repository and a project rebuilt from Git each have their
/// own coded panel with one next action; nothing is fixed silently.
/// </summary>
public sealed partial class IntakeViewModel(IIntake intake, IUiDispatcher dispatcher, TimeProvider time, IntakeActions actions)
    : ObservableObject, IDisposable
{
    private readonly IIntake _intake = intake ?? throw new ArgumentNullException(nameof(intake));
    private readonly IUiDispatcher _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    private readonly TimeProvider _time = time ?? throw new ArgumentNullException(nameof(time));
    private readonly IntakeActions _actions = actions ?? throw new ArgumentNullException(nameof(actions));
    private ProjectView? _project;
    private string? _readFor;
    private int _generation;
    private IntakeOffer? _offer;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsVisible), nameof(Word), nameof(ShowChecklist), nameof(IsOffer), nameof(IsLarge), nameof(IsGit),
        nameof(IsRunning), nameof(IsEnded), nameof(IsReview), nameof(IsRebuilt), nameof(HidesEmptyStates), nameof(HidesLists))]
    [NotifyCanExecuteChangedFor(nameof(AnalyzeCommand), nameof(AnalyzePartCommand))]
    public partial IntakeMode Mode { get; private set; }

    /// <summary>The panel replaces the Board's empty states (S4 and "No feature is running").</summary>
    public bool IsVisible => Mode is not (IntakeMode.Hidden or IntakeMode.Reading);

    /// <summary>S4 and "No feature is running" give way to the panel (the rebuilt card sits above the Board as it is).</summary>
    public bool HidesEmptyStates => IsVisible && Mode != IntakeMode.Rebuilt;

    /// <summary>The empty In line and Ideas give way to "Nothing here yet" while the offer, the progress or an edge shows.</summary>
    public bool HidesLists => IsVisible && Mode is not (IntakeMode.Rebuilt or IntakeMode.Review);

    public bool IsOffer => Mode == IntakeMode.Offer;

    public bool IsLarge => Mode == IntakeMode.Large;

    public bool IsGit => Mode == IntakeMode.Git;

    public bool IsRunning => Mode == IntakeMode.Running;

    public bool IsEnded => Mode == IntakeMode.Ended;

    public bool IsReview => Mode == IntakeMode.Review;

    public bool IsRebuilt => Mode == IntakeMode.Rebuilt;

    /// <summary>"Before the first feature" on the right, beside the offer, the progress and the summary to check.</summary>
    public bool ShowChecklist => Mode is IntakeMode.Offer or IntakeMode.Large or IntakeMode.Running or IntakeMode.Ended or IntakeMode.Review;

    /// <summary>The harness's word (<c>intake-offer</c>, <c>intake-git-merge_in_progress</c>…); null when nothing shows.</summary>
    public string? Word => Mode switch
    {
        IntakeMode.Hidden => null,
        IntakeMode.Reading => "intake-reading",
        IntakeMode.Offer => NeedsService ? "intake-no-service" : "intake-offer",
        IntakeMode.Large => "intake-large",
        IntakeMode.Git => "intake-git-" + GitCode,
        IntakeMode.Running => "intake-running",
        IntakeMode.Ended => "intake-ended",
        IntakeMode.Review => "intake-review",
        _ => "intake-rebuilt",
    };

    public string ProjectName => _project?.Name ?? string.Empty;

    /// <summary>The Board's header line while the panel shows: "ledgerly · new to Kodemancer".</summary>
    public string Subtitle => ShellText.Join([ProjectName, IntakeText.NewToKodemancer]);

    // The offer.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Word))]
    [NotifyCanExecuteChangedFor(nameof(AnalyzeCommand), nameof(AnalyzePartCommand))]
    public partial bool NeedsService { get; private set; }

    [ObservableProperty]
    public partial string Title { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string MinutesTile { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string UsdTile { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string UsdSub { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string NotesTile { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string NotesSub { get; private set; } = string.Empty;

    /// <summary>Behind Show details: the model, the files and the steps.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<string> Details { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<IntakeNoteRow> Notes { get; private set; } = [];

    /// <summary>"14 files have changes you have not saved in Git. The analysis reads them as they are."; empty when clean.</summary>
    [ObservableProperty]
    public partial string DirtyLine { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial IReadOnlyList<ChecklistRow> Checklist { get; private set; } = [];

    // A large repository.
    [ObservableProperty]
    public partial string LargeTitle { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial IReadOnlyList<IntakePartRow> Parts { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AnalyzePartText))]
    [NotifyCanExecuteChangedFor(nameof(AnalyzePartCommand))]
    public partial IntakePartRow? SelectedPart { get; private set; }

    public string AnalyzePartText => SelectedPart is { } p ? IntakeText.AnalyzePart(p.Name) : IntakeText.Analyze;

    // Git in the middle of something.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Word))]
    public partial string GitCode { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string GitTitle { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string GitBody { get; private set; } = string.Empty;

    /// <summary>Called on every Board reload: shows, reads or hides the panel for the open project.</summary>
    public void Follow(ProjectView? project)
    {
        if (project?.Root != _project?.Root)
            Reset();
        _project = project;
        OnPropertyChanged(nameof(ProjectName));
        OnPropertyChanged(nameof(Subtitle));
        if (project is null || Mode is IntakeMode.Running or IntakeMode.Rebuilt)
            return;
        if (project.Phase != ProjectPhase.Ready || project.Snapshot is not { } snapshot)
            return;
        if (!Eligible(project.Root, snapshot))
        {
            // Features exist: no offer any more, but a summary not checked yet still says so (read from disk, no Git).
            Checklist = Rows(review: true);
            Mode = Unchecked(project.Root) ? IntakeMode.Review : IntakeMode.Hidden;
            return;
        }
        if (_readFor != project.Root)
            Settled = ReadAsync(project.Root);
    }

    /// <summary>The last offer read: done once the panel knows what to show (the shell's open waits for it).</summary>
    public Task Settled { get; private set; } = Task.CompletedTask;

    /// <summary>A project with no feature at all: nothing active, waiting, parked, saved as an idea or planned before.</summary>
    private static bool Eligible(string root, ProjectSnapshot s)
    {
        if (s.Active is not null || s.Queue.Count > 0 || s.Ideas.Count > 0 || s.Parked.Count > 0 || s.Problems.Count > 0)
            return false;
        var specs = Path.Combine(new DeliveryPaths(root).Root, "specs");
        return !Directory.Exists(specs) || !Directory.EnumerateFileSystemEntries(specs).Any();
    }

    /// <summary>A profile is on disk and not checked yet (an unreadable one counts: the result page says why).</summary>
    private static bool Unchecked(string root)
    {
        var paths = new DeliveryPaths(root);
        if (!File.Exists(paths.ProfileFile))
            return false;
        var read = ProfileFormat.Read(paths);
        return !read.TryGetValue(out var profile) || profile is not { Reviewed: true };
    }

    /// <summary>
    /// The Board page is shown again (after Settings, for one): an offer, a large-repository choice or a Git panel is read
    /// again, so a service connected meanwhile, or Git finished elsewhere, shows at once. No model call.
    /// </summary>
    public void Refresh()
    {
        if (Mode is IntakeMode.Offer or IntakeMode.Large or IntakeMode.Git)
            CheckAgain();
    }

    private async Task ReadAsync(string root)
    {
        var generation = _generation;
        _readFor = root;
        Mode = IntakeMode.Reading;
        var read = await _intake.ReadAsync(root).ConfigureAwait(false);
        _dispatcher.Post(() =>
        {
            if (generation != _generation)
                return;
            if (read.TryGetValue(out var offer))
                Apply(root, offer);
            else
                Mode = IntakeMode.Hidden; // the Board shows its own state for a folder that cannot be read
        });
    }

    private void Apply(string root, IntakeOffer offer)
    {
        _offer = offer;
        var health = offer.Health;
        var hasCode = offer.HasCode || (health.NoCommits && health.Changed > 0);
        NeedsService = offer.Binding is not null;
        if (health.Blocking is { } code && hasCode)
        {
            (GitCode, GitTitle, GitBody) = (code, IntakeText.GitTitle(code), IntakeText.GitBody(code));
            Mode = IntakeMode.Git;
            return;
        }
        if (!offer.HasCode)
        {
            Mode = IntakeMode.Hidden; // an empty repository keeps S4
            return;
        }
        if (offer.HasProfile)
        {
            Checklist = Rows(review: true);
            Mode = Unchecked(root) ? IntakeMode.Review : IntakeMode.Hidden;
            return;
        }
        FillOffer(offer);
        Mode = offer.Large && !NeedsService ? IntakeMode.Large : IntakeMode.Offer;
    }

    private void FillOffer(IntakeOffer offer)
    {
        var files = offer.Survey?.Files ?? 0;
        Title = IntakeText.OfferTitle(ProjectName);
        MinutesTile = IntakeText.AboutMinutes(IntakeEstimate.Minutes(files));
        (UsdTile, UsdSub) = NeedsService ? (IntakeText.PriceNoService, IntakeText.PriceNoServiceSub)
            : offer.Usd is { } usd ? (IntakeText.AboutUsd(usd), IntakeText.NeverMore(offer.Cap))
            : (IntakeText.PriceUnknown, IntakeText.PriceUnknownSub);
        (NotesTile, NotesSub) = offer.Notes.Count > 0 ? (IntakeText.NotesTile, IntakeText.NotesTileSub(offer.Notes))
            : (IntakeText.NotesTileNone, IntakeText.NotesTileNoneSub);
        Notes = offer.Notes.Select(n => new IntakeNoteRow(n.Path, IntakeText.NoteFiles(n))).ToList();
        Details = [IntakeText.DetailModel(offer.Model, offer.Connection), IntakeText.DetailFiles(files), IntakeText.DetailSteps];
        DirtyLine = offer.Health.Changed > 0 ? IntakeText.DirtyLine(offer.Health.Changed) : string.Empty;
        Checklist = Rows(review: false);
        LargeTitle = IntakeText.LargeTitle(files, offer.Parts.Count);
        var parts = offer.Parts.Select(p => new IntakePartRow(p.Folder, p.Folder, IntakeText.PartFiles(p.Files), IntakeText.PartCost(p.Usd),
            p.Usd > offer.Cap)).ToList();
        parts.Add(new IntakePartRow(null, IntakeText.Everything, IntakeText.EverythingParts(offer.Parts.Count),
            offer.Usd is { } all ? IntakeText.OverLimit(all, all * IntakeEstimate.HighFactor) : IntakeText.PartCost(null), true));
        Parts = parts;
        ChoosePart(parts.FirstOrDefault(p => !p.Over) ?? parts[0]);
    }

    /// <summary>A part's radio button: it becomes the one the primary analyzes.</summary>
    public void ChoosePart(IntakePartRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (SelectedPart is { } chosen && chosen.Folder == row.Folder && chosen.Name == row.Name && row.Chosen)
            return;
        Parts = Parts.Select(p => p with { Chosen = p.Folder == row.Folder && p.Name == row.Name }).ToList();
        SelectedPart = Parts.First(p => p.Chosen);
    }

    private List<ChecklistRow> Rows(bool review)
    {
        var connected = _offer?.Binding is null;
        var connection = _offer?.Connection;
        return
        [
            new(1, IntakeText.StepConnect, connected ? connection is { } c ? IntakeText.StepConnectWorks(c) : IntakeText.StepConnectDone
                : IntakeText.StepConnectNeeded, connected ? StepState.Done : StepState.Now),
            new(2, IntakeText.StepOpen, IntakeText.StepOpenSub(ProjectName, _project?.Root ?? string.Empty), StepState.Done),
            review
                ? new(3, IntakeText.StepCheck, IntakeText.StepCheckSub, StepState.Now)
                : new(3, IntakeText.StepAnalyze, IntakeText.StepAnalyzeSub, connected ? StepState.Now : StepState.Todo),
        ];
    }

    /// <summary>
    /// M3-23 edge A: a project set up on another computer had its local state rebuilt from Git before the Board read it. The
    /// card says where things stand; nothing runs until the person says so.
    /// </summary>
    public void ShowRebuilt(RebuildReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (!report.Any)
            return;
        // Review F-05: "delivered" is the rebuild's own count (the saved state agrees); a feature with every task integrated was
        // saved in progress, so it is said as ready to deliver, never as delivered.
        var halfDone = report.Rebuilt.Where(f => f.Done > 0 && f.Done < f.Total).Select(f => (f.Done, f.Total)).ToList();
        RebuiltTitle = IntakeText.RebuiltTitle(ProjectName);
        RebuiltSummary = IntakeText.RebuiltSummary(report.Delivered, halfDone, report.Rebuilt.Count(f => f.ReadyToDeliver));
        RebuiltNote = halfDone.Count > 0 ? IntakeText.RebuiltRestart : IntakeText.RebuiltNothingRuns;
        RebuiltProblem = report.Problems.Count > 0 ? IntakeText.RebuiltProblem : string.Empty;
        RebuiltDetails = report.Rebuilt.Select(f => $"{f.SpecId} · {f.Title} · {f.Done}/{f.Total}")
            .Concat(report.Problems.Select(p => IntakeText.CodeLine(p.Code, p.Detail))).ToList();
        Mode = IntakeMode.Rebuilt;
    }

    [ObservableProperty]
    public partial string RebuiltTitle { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string RebuiltSummary { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string RebuiltNote { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string RebuiltProblem { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial IReadOnlyList<string> RebuiltDetails { get; private set; } = [];

    /// <summary>"Open the board": the rebuilt card goes; the Board shows what was rebuilt.</summary>
    [RelayCommand]
    private void OpenBoard()
    {
        Mode = IntakeMode.Hidden;
        _readFor = null;
        Follow(_project);
    }

    [RelayCommand]
    private void Skip() => _actions.NewFeature();

    [RelayCommand]
    private void ConnectService() => _actions.Settings();

    [RelayCommand]
    private void OpenSummary()
    {
        if (_project is { } p)
            _actions.Summary(p.Root);
    }

    /// <summary>"Check again" (Git panel) or a summary changed elsewhere: the offer is read again (no model call).</summary>
    [RelayCommand]
    private void CheckAgain()
    {
        if (_project is not { } p || Mode == IntakeMode.Running)
            return;
        _readFor = null;
        Follow(p);
    }

    private void Reset()
    {
        _generation++;
        CancelRun();
        _readFor = null;
        _offer = null;
        Mode = IntakeMode.Hidden;
    }

    public void Dispose()
    {
        _generation++;
        CancelRun();
    }
}
