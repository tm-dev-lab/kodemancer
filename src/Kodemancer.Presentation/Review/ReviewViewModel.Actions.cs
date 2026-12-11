using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kodemancer.Core.Delivery;

namespace Kodemancer.Presentation.Review;

/// <summary>
/// M3-12: the page's actions. Show details and the changes open in place; Open in editor hands the selected file to Windows
/// only when the project folder holds the version shown (<see cref="ReviewReader.InProjectFolder"/>) and never runs it
/// (<see cref="EditorRule"/>); Copy commit puts the full SHA on the clipboard; the Supervised bar answers the acceptance wait
/// through <see cref="ReviewAnswer"/> (Hosting's <c>unblock</c>), one answer at a time. Results, never exceptions.
/// </summary>
public sealed partial class ReviewViewModel
{
    /// <summary>Supervised: the "Your note for the next try" box is open.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SceneWord))]
    public partial bool NoteOpen { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendBackCommand))]
    public partial string NoteText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AcceptCommand), nameof(SendBackCommand), nameof(OpenNoteCommand))]
    public partial bool Answering { get; private set; }

    /// <summary>What the answer did ("Accepted. …", "Sent back …", or that it was not saved); empty before.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SceneWord), nameof(Answered))]
    public partial string AnswerText { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SceneWord), nameof(Answered))]
    public partial PresentationError? AnswerProblem { get; private set; }

    /// <summary>
    /// An answer was saved. The shell then lets the feature go on (M3-28's <c>Kick</c>, as after a raised limit): an explicit
    /// click, so nothing starts by itself.
    /// </summary>
    public event Action? AnswerSaved;

    /// <summary>The answer was saved: the Supervised bar gives way to what it did. A failed answer keeps the bar (and the note) to try again.</summary>
    public bool Answered => AnswerText.Length > 0 && AnswerProblem is null;

    /// <summary>Why Open in editor did nothing (the version is not in the folder yet, it could not be checked, or Windows could not open it); empty otherwise.</summary>
    [ObservableProperty]
    public partial string EditorNote { get; private set; } = string.Empty;

    /// <summary>The coded reason the folder could not be checked (behind Show details); null otherwise.</summary>
    [ObservableProperty]
    public partial PresentationError? EditorProblem { get; private set; }

    /// <summary>"Copied" for a moment beside Copy commit.</summary>
    [ObservableProperty]
    public partial string CopyNote { get; private set; } = string.Empty;

    [RelayCommand]
    private void OpenBoard() => _deps.OpenBoard();

    [RelayCommand]
    private void ToggleChanges() => ChangesOpen = !ChangesOpen;

    [RelayCommand]
    private void ToggleView() => SideBySide = !SideBySide;

    [RelayCommand]
    private void ToggleVerdictDetails() => VerdictDetailsOpen = !VerdictDetailsOpen;

    [RelayCommand]
    private void ToggleProofDetails() => ProofDetailsOpen = !ProofDetailsOpen;

    [RelayCommand]
    private void ToggleCodes() => CodesOpen = !CodesOpen;

    [RelayCommand]
    private void SelectFile(int index)
    {
        if (index >= 0 && index < Files.Count && index != SelectedFile)
            Select(index);
    }

    /// <summary>Try again on "The changes could not be shown".</summary>
    [RelayCommand]
    private Task RetryChanges()
    {
        if (Root is not { } root || _facts is not { } facts)
            return Task.CompletedTask;
        _diffKey = facts.DiffBase + ".." + facts.DiffHead;
        DiffState = DiffState.Loading;
        return LoadDiffAsync(root, facts, _generation);
    }

    [RelayCommand]
    private Task Retry() => ReloadAsync();

    private bool CanOpenInEditor() => Files.Count > 0;

    /// <summary>The page's Open in editor: the selected file (the first one while the changes are closed).</summary>
    [RelayCommand(CanExecute = nameof(CanOpenInEditor))]
    private async Task OpenInEditor()
    {
        if (Root is not { } root || Target is not { } target || _facts?.DiffHead is not { } head || Files.Count == 0)
            return;
        var showing = _showing;
        (EditorNote, EditorProblem) = (string.Empty, null); // a second failure is said again (the live region hears a change)
        var path = Files[Math.Clamp(SelectedFile, 0, Files.Count - 1)].Path;
        var check = await Task.Run(() => ReviewReader.InProjectFolder(root, head, path)).ConfigureAwait(false);
        await OnUi(() =>
        {
            if (showing != _showing || Target != target)
                return; // another task is on screen now: this file is not its
            if (!check.TryGetValue(out var full))
                (EditorNote, EditorProblem) = (ReviewText.CouldNotCheck, check.Error);
            else if (full is null)
                (EditorNote, EditorProblem) = (ReviewText.NotInFolderYet, null);
            else // the validated full path is both what opens and what the verb is chosen from
                (EditorNote, EditorProblem) = (_deps.Opener.Open(full, EditorRule.VerbFor(full)) ? string.Empty : ReviewText.CouldNotOpen, null);
        }).ConfigureAwait(false);
    }

    [RelayCommand]
    private void CopyCommit()
    {
        if (Page?.CopyableCommit is not { } sha)
            return;
        _deps.Clipboard.SetText(sha);
        CopyNote = string.Empty; // each copy is said again
        CopyNote = ReviewText.CommitCopied;
    }

    private bool CanAccept() => !Answering && _facts is { Stage: ReviewStage.WaitingForYou } f && f.Options.Any(o => o.Id == "accept");

    private bool CanRetry() => !Answering && _facts is { Stage: ReviewStage.WaitingForYou } f && f.Options.Any(o => o.Id == "retry");

    /// <summary>Accept and deliver: the reviewed work is accepted (as <c>unblock --option accept</c>); the next run integrates it.</summary>
    [RelayCommand(CanExecute = nameof(CanAccept))]
    private Task Accept() => AnswerAsync("accept", null, ReviewText.Accepted);

    [RelayCommand(CanExecute = nameof(CanRetry))]
    private void OpenNote() => NoteOpen = true;

    [RelayCommand]
    private void CancelNote()
    {
        NoteOpen = false;
        NoteText = string.Empty;
    }

    private bool CanSendBack() => CanRetry() && !string.IsNullOrWhiteSpace(NoteText);

    /// <summary>Try again with the note: the task reopens with it for the next try (as <c>unblock --option retry</c>).</summary>
    [RelayCommand(CanExecute = nameof(CanSendBack))]
    private Task SendBack() => AnswerAsync("retry", NoteText.Trim(), ReviewText.SentBack);

    /// <summary>
    /// Saves the answer off the UI thread. What comes back is applied on the UI thread, and only to the task it was given for:
    /// when the page moved to another task (or project) meanwhile, <see cref="Show"/>/<see cref="Clear"/> already reset the
    /// bar, so the outcome is dropped. The reread after a saved answer starts on the UI thread, as every load does.
    /// </summary>
    private async Task AnswerAsync(string option, string? note, string done)
    {
        if (Root is not { } root || Target is not { } target || Answering)
            return;
        var showing = _showing;
        Answering = true;
        (AnswerText, AnswerProblem) = (string.Empty, null); // a second failed answer is said again
        DeliveryError? failed;
        try
        {
            failed = await Task.Run(() => _deps.Answer(root, target.SpecId, target.TaskId, option, note)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            failed = new DeliveryError(DeliveryCodes.IoError, ex.Message); // never a crash: the page says it was not saved
        }
        var reload = Task.CompletedTask;
        await OnUi(() =>
        {
            if (failed is null && Root == root)
                AnswerSaved?.Invoke(); // the answer is saved in this project: the feature goes on, whatever is on screen now
            if (showing != _showing || Root != root || Target != target)
                return; // answered for a task no longer on screen: its own page rereads it when shown again
            Answering = false;
            AnswerProblem = failed is null ? null : new PresentationError(failed.Code, failed.Detail);
            AnswerText = failed is null ? done : ReviewText.AnswerNotSaved;
            if (failed is not null)
                return;
            NoteOpen = false;
            reload = LoadAsync(quiet: true);
        }).ConfigureAwait(false);
        await reload.ConfigureAwait(false);
    }

    private void ResetAnswer()
    {
        _showing++;
        (NoteOpen, NoteText, AnswerText, AnswerProblem, EditorNote, EditorProblem, CopyNote) = (false, string.Empty, string.Empty, null, string.Empty, null, string.Empty);
        Answering = false;
        AcceptCommand.NotifyCanExecuteChanged();
        OpenNoteCommand.NotifyCanExecuteChanged();
    }
}
