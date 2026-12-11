using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kodemancer.Core.Delivery;

namespace Kodemancer.Presentation.Review;

/// <summary>
/// M3-12: the page's actions. Show details and the changes open in place; Open in editor hands the selected file to Windows
/// only when the project folder holds the version shown (<see cref="ReviewReader.InProjectFolder"/>) and never runs it
/// (<see cref="EditorRule"/>); Copy commit puts the full SHA on the clipboard. Results, never exceptions. M3-37: the Supervised
/// bar (accept, send back with a note) left v1 with Supervised.
/// </summary>
public sealed partial class ReviewViewModel
{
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

    private void ResetNotes()
    {
        _showing++;
        (EditorNote, EditorProblem, CopyNote) = (string.Empty, null, string.Empty);
    }
}
