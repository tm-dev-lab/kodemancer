using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Models;

namespace Kodemancer.Presentation.Shell;

/// <summary>What the host-setup page uses from outside, so tests swap each for a fake (nothing elevates, opens or copies for real).</summary>
public sealed record HostSetupServices(IClipboard Clipboard, IAdminTerminal Terminal, CheckSetup Check, AnswerWait Answer, ILauncher Launcher,
    TimeProvider Time);

/// <summary>
/// M3-11: the host-setup page (gap1/HostSetupCopy, superseding frame 6). What is needed and why, the scope, each command with its
/// own Copy, the three steps (open the administrator terminal, run the commands one at a time, press Setup done), one primary
/// "Setup done", and the two ways out the runner offers (Q12: retry with a note, change the task; both count as a new try). Where
/// the need came from, how Kodemancer checks it and the waiting try are behind Show details. Setup done runs <c>setup-done</c>
/// off the UI thread: a pass resumes the same attempt (nothing counted) and every command turns Done; a failure keeps the task
/// waiting and the page shows what the check printed (read back from the state, so it survives a reopen). The engine stores one
/// check for the whole request, so there is no per-command status before it passes, and no "3 of 4 done". The app never runs a
/// command and never elevates: the terminal only prints guidance (owner option c, M3-01b).
/// </summary>
public sealed partial class HostSetupViewModel : ObservableObject, IDisposable
{
    private readonly HostSetupServices _services;
    private readonly string _root;
    private readonly CancellationTokenSource _life = new();
    private bool _disposed;

    public HostSetupViewModel(WaitItem item, string root, HostSetupServices services)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentException.ThrowIfNullOrEmpty(root);
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _root = root;
        Item = item;
        var request = item.Item?.Facts?.HostSetup ?? new HostSetupRequest(string.Empty, string.Empty, string.Empty, [], HostSetupScope.User, string.Empty);
        Request = request;
        Commands = request.Commands.Select((c, i) => new SetupCommandRow(i + 1, request.Commands.Count, c, services.Clipboard, OnCopied)).ToList();
        CheckState = request.VerifyWithheld ? SetupCheckState.CannotCheck
            : item.Item?.Facts?.CheckFailedAt is not null ? SetupCheckState.StillFailing : SetupCheckState.Waiting;
        Follow(item);
    }

    /// <summary>The waiting item this page shows (refreshed on every reload).</summary>
    public WaitItem Item { get; private set; }

    public HostSetupRequest Request { get; }

    public string Key => Item.Key;

    /// <summary>The project the step belongs to.</summary>
    public string Root => _root;

    public string SpecId => Item.SpecId;

    public string? TaskId => Item.TaskId;

    /// <summary>"Rate-limit login attempts › Count failed logins per account".</summary>
    public string Breadcrumb => Item.Item?.Facts?.TaskTitle is { } task ? Item.Feature + " › " + task : Item.Feature;

    public string Heading => HostSetupText.Heading(Commands.Count);

    /// <summary>What is needed, as the AI wrote it.</summary>
    public string What => Request.What;

    /// <summary>Why the task needs it, as the AI wrote it, then the app's promise.</summary>
    public string Why => Request.Why.Length == 0 ? HostSetupText.NeverElevated : Request.Why.TrimEnd() + " " + HostSetupText.NeverElevated;

    public string Scope => Request.Scope == HostSetupScope.Machine ? HostSetupText.ForEveryone : HostSetupText.ForYou;

    public IReadOnlyList<SetupCommandRow> Commands { get; }

    public bool OneCommand => Commands.Count == 1;

    /// <summary>M3-35: the disclosure over the commands ("Show the 4 commands to run").</summary>
    public string CommandsHeader => HostSetupText.ShowCommands(Commands.Count);

    /// <summary>Step 2's words: one command or several.</summary>
    public string StepRun => OneCommand ? HostSetupText.StepRunOne : HostSetupText.StepRun;

    public string StepRunHint => OneCommand ? HostSetupText.StepRunOneHint : HostSetupText.StepRunHint;

    /// <summary>Show details: where the need came from (the failing output the AI quoted).</summary>
    public string Origin => Request.Origin;

    /// <summary>Show details: the command Kodemancer runs, without elevation, after Setup done.</summary>
    public string VerifyCommand => Request.VerifyWithheld ? string.Empty : Request.VerifyCommand;

    /// <summary>Show details: the waiting try, the task and the code.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<string> Details { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Status), nameof(StatusDone), nameof(StatusWarn), nameof(Word), nameof(IsChecking), nameof(IsSettled))]
    [NotifyCanExecuteChangedFor(nameof(SetupDoneCommand), nameof(ChangeTaskCommand), nameof(TryAgainWithNoteCommand), nameof(SendNoteCommand))]
    public partial SetupCheckState CheckState { get; private set; }

    /// <summary>The page title's chip: "Waiting for you", "Checking…", "Not done yet" or "Done".</summary>
    public string Status => CheckState switch
    {
        SetupCheckState.Checking => HostSetupText.Checking,
        SetupCheckState.StillFailing or SetupCheckState.CannotCheck => HostSetupText.NotDoneYet,
        SetupCheckState.Done => HostSetupText.Done,
        _ => HostSetupText.WaitingForYou,
    };

    public bool StatusDone => CheckState == SetupCheckState.Done;

    public bool StatusWarn => CheckState is SetupCheckState.StillFailing or SetupCheckState.CannotCheck;

    public bool IsChecking => CheckState == SetupCheckState.Checking;

    /// <summary>Done or gone: the page offers only the way back.</summary>
    public bool IsSettled => CheckState is SetupCheckState.Done or SetupCheckState.Gone;

    /// <summary>"Checked again at 14:31: the change is still missing…", or the withheld check's sentence; empty otherwise.</summary>
    [ObservableProperty]
    public partial string CheckLine { get; private set; } = string.Empty;

    /// <summary>What the last failed check printed (redacted, as stored); empty while none failed.</summary>
    [ObservableProperty]
    public partial string CheckOutput { get; private set; } = string.Empty;

    /// <summary>The pass, or the step gone elsewhere, in words (Confirm).</summary>
    [ObservableProperty]
    public partial string Outcome { get; private set; } = string.Empty;

    /// <summary>An action that did not go through, in words; its code is in <see cref="Problem"/>.</summary>
    [ObservableProperty]
    public partial string ProblemText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial PresentationError? Problem { get; private set; }

    /// <summary>"Change the task instead" opened the task file: what comes next.</summary>
    [ObservableProperty]
    public partial string Opened { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool DetailsOpen { get; set; }

    [ObservableProperty]
    public partial bool NoteOpen { get; private set; }

    /// <summary>The note's retry is being applied.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SetupDoneCommand), nameof(ChangeTaskCommand), nameof(TryAgainWithNoteCommand), nameof(SendNoteCommand))]
    public partial bool IsSending { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendNoteCommand))]
    public partial string Note { get; set; } = string.Empty;

    /// <summary>The harness's word: <c>waiting</c>, <c>checking</c>, <c>still-failing</c>, <c>done</c>, <c>cannot-check</c>, <c>gone</c>.</summary>
    public string Word => CheckState switch
    {
        SetupCheckState.StillFailing => "still-failing",
        SetupCheckState.CannotCheck => "cannot-check",
        _ => CheckState.ToString().ToLowerInvariant(),
    };

    /// <summary>The check passed: the shell starts what can run and rereads the files.</summary>
    public event Action<HostSetupViewModel>? Resumed;

    /// <summary>The state changed (a failed check recorded, a try reopened): the shell rereads the files.</summary>
    public event Action<HostSetupViewModel>? Changed;

    /// <summary>"Back to the Board".</summary>
    public Action? Leave { get; set; }

    /// <summary>The item as the last read has it; null when the task no longer waits for this setup.</summary>
    public void Follow(WaitItem? item)
    {
        if (_disposed)
            return;
        if (item is null || item.Key != Item.Key)
        {
            if (CheckState is not (SetupCheckState.Done or SetupCheckState.Checking))
            {
                CheckState = SetupCheckState.Gone;
                Outcome = HostSetupText.Gone;
            }
            return;
        }
        Item = item;
        var facts = item.Item?.Facts;
        CheckOutput = facts?.CheckOutput ?? string.Empty;
        if (CheckState is SetupCheckState.Waiting or SetupCheckState.StillFailing && facts?.CheckFailedAt is { } at)
        {
            CheckState = SetupCheckState.StillFailing;
            CheckLine = HostSetupText.StillMissing(TimeZoneInfo.ConvertTime(at, _services.Time.LocalTimeZone), Commands.Count);
        }
        else if (CheckState == SetupCheckState.CannotCheck)
            CheckLine = HostSetupText.CheckCannotRun;
        Details = DetailLines(item);
        OnPropertyChanged(nameof(Breadcrumb));
    }

    private bool CanCheck() => CheckState is SetupCheckState.Waiting or SetupCheckState.StillFailing && !IsSending && Item.TaskId is not null;

    /// <summary>Setup done: the check, off the UI thread; the page follows its result.</summary>
    [RelayCommand(CanExecute = nameof(CanCheck))]
    private async Task SetupDone()
    {
        if (!CanCheck() || Item.TaskId is not { } task)
            return;
        var before = CheckState;
        CheckState = SetupCheckState.Checking;
        Problem = null;
        ProblemText = string.Empty;
        DeliveryError? error;
        var spec = Item.SpecId;
        var token = _life.Token;
        try
        {
            error = await Task.Run(() => _services.Check(_root, spec, task, token), CancellationToken.None).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A seam that throws never leaves the page checking, and is never swallowed: words, then the code.
            error = new DeliveryError(CheckFailedCode, ex.GetType().Name + ": " + ex.Message);
        }
        if (_disposed)
            return;
        Settle(error, before);
    }

    private void Settle(DeliveryError? error, SetupCheckState before)
    {
        switch (error?.Code)
        {
            case null:
                foreach (var row in Commands)
                    row.IsDone = true;
                CheckState = SetupCheckState.Done;
                CheckLine = string.Empty;
                Outcome = HostSetupText.Resumed;
                Resumed?.Invoke(this);
                return;
            case RunnerCodes.HostSetupVerifyFailed:
                CheckState = SetupCheckState.StillFailing;
                CheckLine = HostSetupText.StillMissing(_services.Time.GetLocalNow(), Commands.Count); // the reread brings the output
                Changed?.Invoke(this);
                return;
            case RunnerCodes.HostSetupVerifyWithheld:
                CheckState = SetupCheckState.CannotCheck;
                CheckLine = HostSetupText.CheckCannotRun;
                return;
            case RunnerCodes.NotWaitingHostSetup:
                CheckState = SetupCheckState.Gone;
                Outcome = HostSetupText.Gone;
                Changed?.Invoke(this);
                return;
            case ProofCodes.Cancelled:
                CheckState = before; // the page closed under it: nothing to say
                return;
            default:
                CheckState = before;
                Problem = new PresentationError(error.Code, error.Detail);
                ProblemText = HostSetupText.CheckDidNotRun;
                return;
        }
    }

    /// <summary>"Open administrator terminal": Windows asks; a No is a quiet no-op; nothing is typed or run.</summary>
    [RelayCommand]
    private void OpenTerminal()
    {
        var opened = _services.Terminal.Open();
        if (opened.Outcome == AdminTerminalOutcome.Failed)
        {
            Problem = opened.Error;
            ProblemText = HostSetupText.TerminalDidNotOpen;
        }
    }

    private bool CanReopen() => !IsSettled && CheckState != SetupCheckState.Checking && !IsSending && Item.TaskId is not null && Offers("retry");

    /// <summary>"Change the task instead": the task file in its editor, then the note card (the changed file is checked before it runs, DLV-005).</summary>
    [RelayCommand(CanExecute = nameof(CanChangeTask))]
    private void ChangeTask()
    {
        if (Item.Item?.Facts?.TaskFile is { } file)
            _services.Launcher.OpenFile(file);
        Opened = HostSetupText.TaskFileOpened;
        NoteOpen = true;
    }

    private bool CanChangeTask() => CanReopen() && Offers("revise_task");

    /// <summary>"Try again with a note": the note card.</summary>
    [RelayCommand(CanExecute = nameof(CanReopen))]
    private void TryAgainWithNote() => NoteOpen = true;

    [RelayCommand]
    private void CancelNote() => NoteOpen = false;

    private bool CanSend() => CanReopen() && Note.Trim().Length > 0;

    /// <summary>The note card's "Try again": the runner's retry with the note (a new try, counted; the setup wait ends).</summary>
    [RelayCommand(CanExecute = nameof(CanSend))]
    private async Task SendNote()
    {
        if (!CanSend() || Item.TaskId is not { } task)
            return;
        IsSending = true;
        Problem = null;
        ProblemText = string.Empty;
        DeliveryError? error;
        var note = Note.Trim();
        var spec = Item.SpecId;
        try
        {
            error = await Task.Run(() => _services.Answer(_root, spec, task, "retry", note, null)).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            error = new DeliveryError(DecisionPanelViewModel.AnswerFailedCode, ex.GetType().Name + ": " + ex.Message);
        }
        if (_disposed)
            return;
        IsSending = false;
        if (error is not null)
        {
            Problem = new PresentationError(error.Code, error.Detail);
            ProblemText = NeedsYouText.NotAnswered;
            return;
        }
        NoteOpen = false;
        CheckState = SetupCheckState.Gone;
        Outcome = NeedsYouText.Answered;
        Resumed?.Invoke(this);
    }

    [RelayCommand]
    private void ToggleDetails() => DetailsOpen = !DetailsOpen;

    [RelayCommand]
    private void GoBack() => Leave?.Invoke();

    private void OnCopied(SetupCommandRow copied)
    {
        foreach (var row in Commands)
            row.Copied = ReferenceEquals(row, copied);
    }

    private bool Offers(string option) => Item.Item?.Facts?.Options.Any(o => o.Id == option) ?? false;

    private static List<string> DetailLines(WaitItem item)
    {
        var lines = new List<string>();
        if (item.Item?.Facts is { } facts)
        {
            lines.Add(HostSetupText.TaskLine(facts.TaskTitle));
            lines.Add(HostSetupText.AttemptLine(facts.Attempt));
            if (facts.TaskFile is { } file)
                lines.Add(Path.GetFileName(file));
        }
        if (item.Item is { } waiting)
            lines.Add(waiting.Code);
        return lines;
    }

    /// <summary>The code of a check whose seam threw (a check that failed returns its own code).</summary>
    public const string CheckFailedCode = "setup_check_failed";

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _life.Cancel();
        _life.Dispose();
    }
}
