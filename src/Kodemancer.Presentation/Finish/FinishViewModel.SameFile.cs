using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Models;

namespace Kodemancer.Presentation.Finish;

/// <summary>M3-39: the person's answer, saved under the feature's run lock (Hosting's <c>SameFileService.Answer</c>; tests: a fake).</summary>
/// <param name="shown">The question's id as it was shown: a question that changed since is refused.</param>
public delegate Result<SameFileState, PresentationError> AnswerSameFile(string root, string specId, IReadOnlyDictionary<string, SameFileChoice> choices, string? shown);

/// <summary>M3-39: Restore, putting a backup's exact bytes back in the project folder (Hosting's <c>SameFileService.Restore</c>; tests: a fake).</summary>
public delegate Result<FileBackup, PresentationError> RestoreBackup(string root, string specId, string backupId);

/// <summary>One file under "Show details · choose for each file" (gap3/SameFile 4): its choice and its differences.</summary>
public sealed partial class SameFileChoiceRow(SameFileRow row) : ObservableObject
{
    public SameFileRow Row { get; } = row ?? throw new ArgumentNullException(nameof(row));

    public string Path => Row.Path;

    /// <summary>Join both where it can be joined (recommended); otherwise nothing until the person picks one of the two versions.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsJoin), nameof(IsMine), nameof(IsAi), nameof(Chosen))]
    public partial SameFileChoice? Choice { get; set; } = row is { CanJoin: true } ? SameFileChoice.Join : null;

    [ObservableProperty]
    public partial bool DifferencesOpen { get; private set; }

    public bool IsJoin => Choice == SameFileChoice.Join;

    public bool IsMine => Choice == SameFileChoice.KeepMine;

    public bool IsAi => Choice == SameFileChoice.KeepAi;

    public bool Chosen => Choice is not null;

    /// <summary>What Narrator reads for the row: "README.md, Join both".</summary>
    public string AutomationName => Choice is { } c ? Path + ", " + SameFileText.Label(c) : Path;

    [RelayCommand]
    private void ChooseJoin()
    {
        if (Row.CanJoin)
            Choice = SameFileChoice.Join;
    }

    [RelayCommand]
    private void ChooseMine() => Choice = SameFileChoice.KeepMine;

    [RelayCommand]
    private void ChooseAi() => Choice = SameFileChoice.KeepAi;

    [RelayCommand]
    private void ToggleDifferences() => DifferencesOpen = !DifferencesOpen;
}

/// <summary>
/// M3-39 (gap3/SameFile 1-7, owner 2026-12-11): "you and the AI changed the same file". One choice covers every file (Join both,
/// Keep mine, Keep the AI's); a choice per file is behind Show details. The answer is saved, then the feature's run applies it
/// (backups first, the join, every goal checked again) and puts it into the project; the app never answers by itself, in any mode.
/// Restore puts a backup's exact bytes back.
/// </summary>
public sealed partial class FinishViewModel
{
    private string? _sameFileId;
    private bool _sameFileRun;

    /// <summary>The per-file choices of the question on screen (rebuilt only when the question changes).</summary>
    public ObservableCollection<SameFileChoiceRow> SameFileRows { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DeliveryWord), nameof(PerFileText))]
    public partial bool PerFileOpen { get; private set; }

    /// <summary>"See the differences" of the one file (frame 2).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DeliveryWord))]
    public partial bool DifferencesOpen { get; private set; }

    /// <summary>The answer is being saved: the choices wait.</summary>
    [ObservableProperty]
    public partial bool IsAnswering { get; private set; }

    /// <summary>What answering or Restore did, in plain words; empty when nothing to say.</summary>
    [ObservableProperty]
    public partial string SameFileOutcome { get; private set; } = string.Empty;

    /// <summary>The code behind Show details for <see cref="SameFileOutcome"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SameFileCodeText), nameof(HasSameFileCode))]
    public partial string SameFileCode { get; private set; } = string.Empty;

    /// <summary>The codes of the question (why it is asked again) and of the last answer or Restore, behind Show details.</summary>
    public string SameFileCodeText => string.Join("\n", new[] { Delivery?.SameFile?.Code, SameFileCode }.Where(c => !string.IsNullOrEmpty(c)));

    public bool HasSameFileCode => SameFileCodeText.Length > 0;

    [ObservableProperty]
    public partial bool SameFileCodeOpen { get; private set; }

    public string PerFileText => PerFileOpen ? SameFileText.HidePerFile : SameFileText.ShowPerFile;

    /// <summary>The harness's same-file words (part of <see cref="DeliveryWord"/>).</summary>
    private string SameFileWord => Delivery?.SameFile is { Asked: false } ? "same-file-applying"
        : PerFileOpen ? "same-file-per-file" : DifferencesOpen ? "same-file-differences" : "same-file";

    [RelayCommand(CanExecute = nameof(CanJoinAll))]
    private Task JoinAll() => AnswerAllAsync(SameFileChoice.Join);

    [RelayCommand(CanExecute = nameof(CanAnswer))]
    private Task KeepMineAll() => AnswerAllAsync(SameFileChoice.KeepMine);

    [RelayCommand(CanExecute = nameof(CanAnswer))]
    private Task KeepAiAll() => AnswerAllAsync(SameFileChoice.KeepAi);

    /// <summary>"Use these choices" (frame 4): each file as chosen.</summary>
    [RelayCommand(CanExecute = nameof(CanUseChoices))]
    private Task UseChoices()
    {
        var choices = SameFileRows.Where(r => r.Choice is not null).ToDictionary(r => r.Path, r => r.Choice!.Value, StringComparer.Ordinal);
        return AnswerAsync(choices);
    }

    [RelayCommand]
    private void ToggleSameFileCode() => SameFileCodeOpen = !SameFileCodeOpen;

    [RelayCommand]
    private void TogglePerFile() => PerFileOpen = !PerFileOpen;

    [RelayCommand]
    private void ToggleDifferences() => DifferencesOpen = !DifferencesOpen;

    /// <summary>The answer is saved but nothing applies it now: start the feature's run (the same start as Check again's).</summary>
    [RelayCommand]
    private void GoOn()
    {
        if (SpecId is { } specId && Delivery is { CanGoOn: true })
        {
            _sameFileRun = true;
            CheckFinal(specId);
        }
    }

    /// <summary>Frame 6's Restore: the exact bytes back in the project folder; what the file held is backed up first (engine).</summary>
    [RelayCommand]
    private async Task Restore(BackupLine? line)
    {
        if (line is null || line.Restored || Root is not { } root || SpecId is not { } specId)
            return;
        var showing = _showing;
        var done = await OffUi(() => _deps.RestoreBackup(root, specId, line.Id)).ConfigureAwait(false);
        Task reread = Task.CompletedTask;
        await OnUi(() =>
        {
            if (showing != _showing)
                return;
            (SameFileOutcome, SameFileCode) = done.TryGetValue(out var restored)
                ? (SameFileText.Restored(restored), string.Empty)
                : (done.Error.Code == BackupCodes.Damaged ? SameFileText.RestoreDamaged : SameFileText.RestoreFailed, FinishText.Code(done.Error.Code));
            Announcement = SameFileOutcome;
            reread = LoadAsync(quiet: true);
        }).ConfigureAwait(false);
        await reread.ConfigureAwait(false);
    }

    /// <summary>A question that can still be answered here (asked, nothing being saved, no run live).</summary>
    private bool CanAnswer() => !IsAnswering && Delivery is { SameFileAsked: true, Running: false };

    private bool CanJoinAll() => CanAnswer() && Delivery?.SameFile is { CanJoinAll: true };

    private bool CanUseChoices() => CanAnswer() && SameFileRows.Count > 0 && SameFileRows.All(r => r.Chosen);

    private Task AnswerAllAsync(SameFileChoice choice)
    {
        if (Delivery?.SameFile is not { } card)
            return Task.CompletedTask;
        return AnswerAsync(card.Files.ToDictionary(f => f.Path, _ => choice, StringComparer.Ordinal));
    }

    /// <summary>Needs you's choice (frame 7): the same answer for every file, on this feature's Delivery page.</summary>
    public Task AnswerFromNeedsYou(SameFileChoice choice) => choice == SameFileChoice.Join && !CanJoinAll() ? Task.CompletedTask : AnswerAllAsync(choice);

    /// <summary>Needs you's "See the differences": the page opens on them.</summary>
    public void OpenDifferences()
    {
        if (Delivery?.SameFile is { Many: true })
            PerFileOpen = true;
        else
            DifferencesOpen = true;
    }

    private async Task AnswerAsync(IReadOnlyDictionary<string, SameFileChoice> choices)
    {
        if (!CanAnswer() || Root is not { } root || SpecId is not { } specId || Delivery?.SameFile is not { } card)
            return;
        var showing = _showing;
        IsAnswering = true;
        (SameFileOutcome, SameFileCode) = (string.Empty, string.Empty);
        var saved = await OffUi(() => _deps.AnswerSameFile(root, specId, choices, card.Id)).ConfigureAwait(false);
        Task reread = Task.CompletedTask;
        await OnUi(() =>
        {
            if (showing != _showing)
                return;
            IsAnswering = false;
            if (!saved.IsSuccess)
            {
                (SameFileOutcome, SameFileCode) = (saved.Error.Code == SameFileCodes.Changed ? SameFileText.AnswerChanged : SameFileText.AnswerNotSaved,
                    FinishText.Code(saved.Error.Code));
                Announcement = SameFileOutcome;
            }
            else
            {
                // Saved: the feature's run applies it (the name and email first, M3-38); the page then shows its steps.
                _sameFileRun = true;
                CheckFinal(specId);
            }
            reread = LoadAsync(quiet: true);
        }).ConfigureAwait(false);
        await reread.ConfigureAwait(false);
    }

    /// <summary>Runs a Hosting seam off the UI thread; a seam that throws is a coded result, never swallowed nor thrown at the page.</summary>
    private static async Task<Result<T, PresentationError>> OffUi<T>(Func<Result<T, PresentationError>> act)
    {
        try
        {
            return await Task.Run(act).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new PresentationError(SameFileFailedCode, ex.GetType().Name + ": " + ex.Message);
        }
    }

    /// <summary>The code of a same-file seam that threw.</summary>
    public const string SameFileFailedCode = "same_file_failed";

    /// <summary>A new page: the per-file rows follow the question on screen; the same question keeps the person's picks.</summary>
    partial void OnDeliveryChanged(DeliveryPage? oldValue, DeliveryPage? newValue)
    {
        var card = newValue?.SameFile;
        if (card?.Id != _sameFileId || (card is not null && SameFileRows.Count != card.Files.Count))
        {
            _sameFileId = card?.Id;
            SameFileRows.Clear();
            foreach (var row in card?.Files ?? [])
            {
                var choice = new SameFileChoiceRow(row);
                choice.PropertyChanged += (_, _) => UseChoicesCommand.NotifyCanExecuteChanged();
                SameFileRows.Add(choice);
            }
            (PerFileOpen, DifferencesOpen) = (false, false);
        }
        NotifySameFileCommands();
        OnPropertyChanged(nameof(SameFileCodeText));
        OnPropertyChanged(nameof(HasSameFileCode));
    }

    partial void OnIsAnsweringChanged(bool value) => NotifySameFileCommands();

    private void NotifySameFileCommands()
    {
        JoinAllCommand.NotifyCanExecuteChanged();
        KeepMineAllCommand.NotifyCanExecuteChanged();
        KeepAiAllCommand.NotifyCanExecuteChanged();
        UseChoicesCommand.NotifyCanExecuteChanged();
    }

    /// <summary>While an answer is applied, each event of its run may have moved a step: the page is read again (quietly).</summary>
    private void FollowSameFile()
    {
        if (Delivery is { IsSameFile: true })
            _ = LoadAsync(quiet: true);
    }

    private void ResetSameFile() =>
        (SameFileOutcome, SameFileCode, IsAnswering, _sameFileRun, SameFileCodeOpen) = (string.Empty, string.Empty, false, false, false);
}
