using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Session;

namespace Kodemancer.Presentation.Shell;

/// <summary>The card the start screen shows after an open that did not succeed (S3, and the cases no frame draws).</summary>
public sealed record OpenFailure(string Path, string Code, bool CanCreateGit)
{
    public bool IsNotGit => Code is ShellCodes.NotAGitRepository or ShellCodes.InsideGitRepository;
}

/// <summary>Callbacks from the start screen into the shell.</summary>
public sealed record StartActions(Func<Task> PickFolder, Func<string, Task> OpenPath, Action OpenSettings);

/// <summary>
/// M3-05: the start screen (S1-S3b). First run is guided and nothing is locked (owner, 2026-12-10): the checklist leads
/// 1) Connect a model provider, 2) Open a project folder, 3) Plan a feature; a project opens and its Board reads without a
/// model. Planning needs a connection: <see cref="CanPlan"/> is false with <see cref="PlanBlockedCode"/> until one exists
/// (the planning screens show it with a "Connect an AI service" action, M3-14/M3-23).
/// </summary>
public sealed partial class StartViewModel(StartActions actions, ShellServices services) : ObservableObject
{
    public const string NoModelConnection = "no_model_connection";

    private readonly GitRepositoryCreator _creator = new(services.Processes);

    public ObservableCollection<RecentProjectRow> Recent { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasConnections), nameof(ConnectedText), nameof(CanPlan), nameof(PlanBlockedCode))]
    public partial int Connections { get; private set; }

    public bool HasConnections => Connections > 0;

    public string ConnectedText => ShellText.Connected(Connections);

    public bool CanPlan => HasConnections;

    public string? PlanBlockedCode => HasConnections ? null : NoModelConnection;

    [ObservableProperty]
    public partial bool RecentLoaded { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRecent))]
    public partial int RecentCount { get; private set; }

    public bool HasRecent => RecentCount > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFailure))]
    public partial OpenFailure? Failure { get; private set; }

    public bool HasFailure => Failure is not null;

    [ObservableProperty]
    public partial bool IsCreateGitOpen { get; private set; }

    [ObservableProperty]
    public partial bool IdentityMissing { get; private set; }

    /// <summary>
    /// The folder this screen's <c>git init</c> made a repository of while its first commit failed (a global hook, a
    /// signing prompt, the 30 s limit). Try again then makes only the commit (<see cref="GitRepositoryCreator.CommitAsync"/>):
    /// "Create repository" again would be refused, the folder being a repository now.
    /// </summary>
    private string? _initialized;

    /// <summary>The repository was created but has no first commit yet: the dialog says so and its action is Try again.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PrimaryActionText), nameof(OtherError))]
    public partial bool CommitPending { get; private set; }

    /// <summary>The dialog's one primary action.</summary>
    public string PrimaryActionText => CommitPending ? ShellText.TryAgain : ShellText.CreateRepository;

    private IdentityFormViewModel? _identityForm;

    /// <summary>
    /// M3-38: Git has no name or email, so the dialog shows the form (gap3/GitName's fields and words) instead of a command.
    /// Save writes them (only on the click) and the repository is created at once; Cancel closes the dialog, nothing created.
    /// </summary>
    public IdentityFormViewModel IdentityForm => _identityForm ??= CreateIdentityForm();

    private IdentityFormViewModel CreateIdentityForm()
    {
        var form = new IdentityFormViewModel(IdentityFormViewModel.Hosted(services.Processes,
            () => Failure?.Path is { } path && Directory.Exists(path) ? path : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)))
        {
            CancelNote = IdentityText.CancelNoteRepository,
        };
        form.Canceled += CloseCreateGit;
        form.Saved += _ =>
        {
            IdentityMissing = false;
            CreateRepositoryCommand.Execute(null); // the blocked step goes on by itself
        };
        return form;
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CreateRepositoryCommand))]
    public partial bool Creating { get; private set; }

    /// <summary>A failure of the two commands other than the identity (no frame: the code and Git's words).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OtherError))]
    public partial PresentationError? CreateError { get; private set; }

    /// <summary><see cref="CreateError"/> when it is not the missing first commit (that state has its own words).</summary>
    public PresentationError? OtherError => CommitPending ? null : CreateError;

    public string CreateGitTitle => Failure is { } f ? ShellText.CreateGitTitle(ProjectOpener.FolderName(f.Path)) : string.Empty;

    /// <summary>Reads the connection count and the recent list, then each recent folder's status in the background.</summary>
    public async Task RefreshAsync()
    {
        Connections = services.Connections.Count();
        var now = services.Time.GetLocalNow();
        var recent = new RecentProjectsStore(services.DataDir).Load();
        Recent.Clear();
        foreach (var r in recent)
            Recent.Add(RecentProjectRow.From(r, folderExists: true, snapshot: null, now));
        RecentCount = Recent.Count;
        var rows = await Task.Run(() => recent.Select(r => Peek(r, now)).ToList()).ConfigureAwait(false);
        services.Dispatcher.Post(() =>
        {
            Recent.Clear();
            foreach (var row in rows)
                Recent.Add(row);
            RecentCount = Recent.Count;
            RecentLoaded = true;
        });
    }

    private static RecentProjectRow Peek(RecentProject recent, DateTimeOffset now)
    {
        var exists = Directory.Exists(recent.Path);
        ProjectSnapshot? snapshot = null;
        if (exists && ProjectSnapshotReader.Read(recent.Path, new SnapshotOptions()) is { IsSuccess: true } read)
            snapshot = read.Value;
        return RecentProjectRow.From(recent, exists, snapshot, now);
    }

    /// <summary>Shows why <paramref name="path"/> did not open (S3 for a folder that is not a repository).</summary>
    public void ShowFailure(string path, FolderCheck check)
    {
        if (_initialized != path)
            ForgetInitialized();
        Failure = check switch
        {
            FolderCheck.NotGit => new OpenFailure(path, ShellCodes.NotAGitRepository, CanCreateGit: true),
            FolderCheck.InsideRepository => new OpenFailure(path, ShellCodes.InsideGitRepository, CanCreateGit: false),
            _ => new OpenFailure(path, ShellCodes.FolderNotFound, CanCreateGit: false),
        };
        OnPropertyChanged(nameof(CreateGitTitle));
        CloseCreateGit();
    }

    public void ClearFailure()
    {
        Failure = null;
        ForgetInitialized();
        CloseCreateGit();
    }

    private void ForgetInitialized()
    {
        _initialized = null;
        CommitPending = false;
    }

    [RelayCommand]
    private Task OpenProject() => actions.PickFolder();

    [RelayCommand]
    private void OpenSettings() => actions.OpenSettings();

    [RelayCommand]
    private Task OpenRecent(RecentProjectRow? row) => row is null ? Task.CompletedTask : actions.OpenPath(row.Path);

    [RelayCommand]
    private void RemoveRecent(RecentProjectRow? row)
    {
        if (row is null)
            return;
        // A failed save leaves the row; the list is reread on the next visit.
        if (new RecentProjectsStore(services.DataDir).Remove(row.Path).IsSuccess)
        {
            Recent.Remove(row);
            RecentCount = Recent.Count;
        }
    }

    [RelayCommand]
    private void ShowCreateGit()
    {
        if (Failure is not { CanCreateGit: true })
            return;
        IdentityMissing = false;
        CreateError = null;
        IsCreateGitOpen = true;
    }

    [RelayCommand]
    private void CloseCreateGit()
    {
        IsCreateGitOpen = false;
        IdentityMissing = false;
        CreateError = null;
    }

    private bool CanCreate() => !Creating;

    /// <summary>
    /// Runs exactly <c>git init</c> and the empty first commit (S3b), then opens the folder; Try again repeats it, or makes
    /// only the commit when this screen's init already made the repository (<see cref="CommitPending"/>).
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanCreate))]
    private async Task CreateRepository()
    {
        if (Failure is not { CanCreateGit: true } failure)
            return;
        Creating = true;
        var retry = _initialized == failure.Path;
        var created = retry
            ? await _creator.CommitAsync(failure.Path).ConfigureAwait(true)
            : await _creator.CreateAsync(failure.Path).ConfigureAwait(true);
        Creating = false;
        if (created.IsSuccess)
        {
            ClearFailure();
            await actions.OpenPath(failure.Path).ConfigureAwait(true);
            return;
        }
        if (created.Error.Code is ShellCodes.GitInitRefused or ShellCodes.GitCommitRefused)
        {
            // The folder changed behind the dialog (a repository made or committed in a terminal): open it again, which
            // re-checks it and shows the Board or the card that fits, instead of a retry that can never work.
            ClearFailure();
            await actions.OpenPath(failure.Path).ConfigureAwait(true);
            return;
        }
        // CreateAsync ran on a folder that was not a repository: one now is this attempt's init (never deleted).
        if (!retry && ProjectOpener.Check(failure.Path) == FolderCheck.Repository)
            _initialized = failure.Path;
        CommitPending = _initialized == failure.Path;
        var missing = created.Error.Code == ShellCodes.GitIdentityMissing;
        if (missing && !IdentityMissing)
            IdentityForm.Reset();
        IdentityMissing = missing;
        CreateError = IdentityMissing ? null : created.Error;
    }
}
