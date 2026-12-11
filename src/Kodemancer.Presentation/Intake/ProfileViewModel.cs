using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Intake;
using Kodemancer.Core.Permissions;
using Kodemancer.Presentation.Session;
using Kodemancer.Presentation.Settings;

namespace Kodemancer.Presentation.Intake;

/// <summary>An answer to the profile's one question: its index and its words.</summary>
public sealed record ProfileOption(int Index, string Text)
{
    public bool Chosen { get; init; }
}

/// <summary>A proposed command the page does not offer (review F-01): the pattern, why in plain words, and its code.</summary>
public sealed record RefusedCommandRow(string Pattern, string Reason, string Code);

/// <summary>
/// M3-23 (gap2/IntakeResult): "Here is what Kodemancer learned. Does it look right?" The profile written for a person (what it
/// is, how to build and test it, its habits, the notes from other AI tools), the one open question with the recommended answer
/// chosen, and the proposed commands, included by Looks right (M3-35: one confirmation; the box to leave them out is behind
/// Show the commands). Looks right marks the profile checked with the chosen answer and, when the box is checked, adds the
/// commands to the project's list (the same rules as Settings' own Add); nothing is committed to Git. Ask for changes opens
/// the conversation (owner Q4): the profile changes only by asking.
/// </summary>
public sealed partial class ProfileViewModel(IIntake intake, IUiDispatcher dispatcher, Action backToBoard) : ObservableObject, IDisposable
{
    private readonly IIntake _intake = intake ?? throw new ArgumentNullException(nameof(intake));
    private readonly IUiDispatcher _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    private readonly Action _backToBoard = backToBoard ?? throw new ArgumentNullException(nameof(backToBoard));

    public string Root { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string Breadcrumb { get; private set; } = string.Empty;

    /// <summary>The profile read from disk; null when there is none or it cannot be read (<see cref="LoadProblem"/>).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProfile), nameof(Word))]
    [NotifyCanExecuteChangedFor(nameof(LooksRightCommand), nameof(OpenChatCommand))]
    public partial ProjectProfile? Profile { get; private set; }

    public bool HasProfile => Profile is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Word))]
    public partial string LoadTitle { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string LoadBody { get; private set; } = string.Empty;

    /// <summary>The code behind Show details when the file cannot be read.</summary>
    [ObservableProperty]
    public partial string LoadCode { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string NotesLine { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string Finished { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial IReadOnlyList<ProfileOption> Options { get; private set; } = [];

    /// <summary>The chosen answer's index (the recommended one at first).</summary>
    [ObservableProperty]
    public partial int Answer { get; set; } = -1;

    partial void OnAnswerChanged(int value)
    {
        if (Options.Any(o => o.Chosen != (o.Index == value)))
            Options = Options.Select(o => o with { Chosen = o.Index == value }).ToList();
    }

    public bool HasQuestion => Options.Count > 0;

    /// <summary>
    /// The proposed commands the page offers: those that pass <see cref="ProposedCommands"/> (review F-01, the same check
    /// write_profile applies) and Settings' own rules (LTP-072). The count in "Let the AI run 4 safe commands" and what Looks
    /// right adds. A profile committed by someone else meets the same check: what it fails is listed in <see cref="Refused"/>.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCommands), nameof(CommandsTitle), nameof(AllowLabel), nameof(HasCommandsCard))]
    public partial IReadOnlyList<string> Commands { get; private set; } = [];

    public bool HasCommands => Commands.Count > 0;

    /// <summary>M3-35: the commands card shows when there is anything to say about commands (offered or not offered).</summary>
    public bool HasCommandsCard => HasCommands || HasRefused;

    /// <summary>The proposed commands that are not offered, each with its reason and code (never saved by Looks right).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRefused), nameof(HasCommandsCard))]
    public partial IReadOnlyList<RefusedCommandRow> Refused { get; private set; } = [];

    public bool HasRefused => Refused.Count > 0;

    public string CommandsTitle => ProfileText.CommandsTitle(Commands.Count, AllowCommands);

    public string AllowLabel => ProfileText.AllowThese(Commands.Count);

    /// <summary>"Yes, allow these 4": checked by default; unchecked, Looks right adds nothing to the list.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CommandsTitle))]
    public partial bool AllowCommands { get; set; } = true;

    /// <summary>Behind Show details: the file's own text.</summary>
    [ObservableProperty]
    public partial string RawText { get; private set; } = string.Empty;

    /// <summary>One plain line after a failed Looks right; empty otherwise.</summary>
    [ObservableProperty]
    public partial string ProblemText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string ProblemCode { get; private set; } = string.Empty;

    /// <summary>The harness's word: <c>review</c>, <c>chat</c>, <c>changing</c> or <c>unreadable</c> (after <c>profile:</c>).</summary>
    public string Word => !HasProfile ? "unreadable" : IsChanging ? "changing" : IsChatOpen ? "chat" : "review";

    /// <summary>Opens the page on the project's profile (read again each time).</summary>
    public void Open(string root, string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        if (root != Root)
            ResetChat(); // review F-04: a request in flight belongs to the project it was asked on
        Root = root;
        Breadcrumb = ProfileText.Breadcrumb(name);
        Reload();
    }

    /// <summary>Reads <c>.kodemancer/project.md</c> again (after a change from the conversation).</summary>
    public void Reload()
    {
        (ProblemText, ProblemCode) = (string.Empty, string.Empty);
        var paths = new DeliveryPaths(Root);
        var read = ProfileFormat.Read(paths);
        if (!read.TryGetValue(out var profile) || profile is null)
        {
            (LoadTitle, LoadBody, LoadCode) = read.IsSuccess
                ? (ProfileText.MissingTitle, ProfileText.MissingBody, string.Empty)
                : (ProfileText.UnreadableTitle, ProfileText.UnreadableBody, read.Error.ToString());
            Profile = null;
            return;
        }
        NotesLine = profile.Notes.Count == 0 ? string.Empty : ProfileText.NotesLine(profile.Notes.Select(n => n.Path).ToList());
        Finished = profile.Reviewed ? ProfileText.Checked : ProfileText.Finished(profile.Seconds, profile.Usd, profile.Priced);
        Options = profile.Question is { } q
            ? q.Options.Select((o, i) => new ProfileOption(i, ProfileText.Option(o, i == q.Recommended)) { Chosen = i == q.Recommended }).ToList()
            : [];
        Answer = profile.Question?.Recommended ?? -1;
        RawText = File.Exists(paths.ProfileFile) ? File.ReadAllText(paths.ProfileFile) : string.Empty;
        AllowCommands = true;
        var (offered, refused) = ProposedCommands.Split(profile.Commands);
        Commands = offered.Where(c => CommandsViewModel.Check(c, [], allowing: true) is null).ToList();
        Refused = refused.Select(r => new RefusedCommandRow(r.Pattern, ProfileText.Refused(r.Code, r.Program), r.Code)).ToList();
        LoadTitle = string.Empty;
        Profile = profile;
        OnPropertyChanged(nameof(HasQuestion));
    }

    private bool CanAct() => HasProfile && !IsChanging;

    /// <summary>
    /// Looks right: the profile is marked checked with the chosen answer; then, with the box checked, the commands join the
    /// project's list. The Board opens when all of it was saved; otherwise the page says what was not (the breadcrumb's
    /// project name still leads back to the Board).
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanAct))]
    private void LooksRight()
    {
        if (Profile is not { } profile || IsChanging)
            return;
        var commands = Commands;
        var approved = ProfileFormat.Approve(new DeliveryPaths(Root), profile.Question is null ? null : Answer);
        if (!approved.TryGetValue(out _))
        {
            (ProblemText, ProblemCode) = (ProfileText.NotSaved, approved.Error.ToString());
            return;
        }
        var failed = AllowCommands ? AddCommands(commands) : 0;
        Reload();
        if (failed < 0)
            (ProblemText, ProblemCode) = (ProfileText.CommandsDamaged, string.Empty);
        else if (failed > 0)
            (ProblemText, ProblemCode) = (ProfileText.CommandsNotSaved(failed), string.Empty);
        else
            _backToBoard();
    }

    /// <summary>Adds the commands; the number that could not be saved, or -1 when the list cannot be read (nothing is added).</summary>
    private int AddCommands(IReadOnlyList<string> commands)
    {
        var store = _intake.Commands(Root);
        var load = store.Load();
        if (load.Warning is not null)
            return -1;
        var list = load.Policy.Allowed.ToList();
        var failed = 0;
        // Checked again at the save itself: only what passes the shared check ever reaches the list (review F-01).
        foreach (var command in commands.Where(c => ProposedCommands.Check(c) is null && CommandsViewModel.Check(c, list, allowing: true) is null))
        {
            if (store.TryAddAllowed(command))
                list.Add(command);
            else
                failed++;
        }
        return failed;
    }

    [RelayCommand]
    private void Back() => _backToBoard();

    public void Dispose() => _changeCts?.Cancel();
}
