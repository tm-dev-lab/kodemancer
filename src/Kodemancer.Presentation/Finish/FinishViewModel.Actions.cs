using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Models;

namespace Kodemancer.Presentation.Finish;

/// <summary>
/// M3-13: what the person can do on the three pages: the details, Check again, Open folder and Copy (the fallback; never a
/// stash), Save as a file, and the links between the pages. Reads and writes run off the UI thread; every failure is a coded
/// result with plain words, the code behind Show details.
/// </summary>
public sealed partial class FinishViewModel
{
    /// <summary>Bumped when another feature is shown: a Check again or a save that finishes after that is dropped.</summary>
    private int _showing;

    /// <summary>"Show details · each test, the reviewer and the files it looked at" (frame 7's table).</summary>
    [ObservableProperty]
    public partial bool CheckDetailsOpen { get; set; }

    /// <summary>The fix card's details (frame 7: id, tier, scope, proof, "Fix confirmed automatically").</summary>
    [ObservableProperty]
    public partial bool FixDetailsOpen { get; set; }

    /// <summary>"Show details · commits and branches" (frame 8's SHAs, "main advanced to").</summary>
    [ObservableProperty]
    public partial bool CommitsOpen { get; set; }

    /// <summary>"Show details · a command to do it yourself" (frame 8's command, folder and Copy).</summary>
    [ObservableProperty]
    public partial bool CommandOpen { get; set; }

    /// <summary>The report's details: each task, its tests, commits and models, the report's path.</summary>
    [ObservableProperty]
    public partial bool ReportDetailsOpen { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CheckAgainText))]
    [NotifyCanExecuteChangedFor(nameof(CheckAgainCommand))]
    public partial bool IsChecking { get; private set; }

    /// <summary>What Check again found when main still could not move ("Still in the way…", "The check could not run…").</summary>
    [ObservableProperty]
    public partial string CheckOutcome { get; private set; } = string.Empty;

    /// <summary>"Code: …" of a check that could not run, behind details.</summary>
    [ObservableProperty]
    public partial string CheckCode { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CopyText))]
    public partial bool Copied { get; private set; }

    /// <summary>What Copy did, said once in a polite live region: "Copied", or the plain problem (its code in <see cref="CopyCode"/>).</summary>
    [ObservableProperty]
    public partial string CopyOutcome { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string CopyCode { get; private set; } = string.Empty;

    /// <summary>"Saved in your project folder" with the path, or the plain problem.</summary>
    [ObservableProperty]
    public partial string SaveOutcome { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string SaveCode { get; private set; } = string.Empty;

    public string CheckAgainText => IsChecking ? FinishText.Checking : FinishText.CheckAgain;

    public string CopyText => Copied ? FinishText.Copied : FinishText.Copy;

    /// <summary>"Back to the board", "Open the board".</summary>
    public Action? OpenBoard { get; set; }

    /// <summary>"Open the delivery" on the final check, once the feature finished.</summary>
    public Action? OpenDelivery { get; set; }

    /// <summary>"See the final check" on a delivery whose goals were not all met: the evidence behind it.</summary>
    public Action? OpenFinalCheck { get; set; }

    /// <summary>"Open the report" on the delivery.</summary>
    public Action? OpenReport { get; set; }

    /// <summary>"Try Autonomous" (never primary): Settings, where the project's mode is chosen.</summary>
    public Action? TryAutonomous { get; set; }

    private void ResetActions()
    {
        _showing++;
        (CheckDetailsOpen, FixDetailsOpen, CommitsOpen, CommandOpen, ReportDetailsOpen) = (false, false, false, false, false);
        (IsChecking, CheckOutcome, CheckCode, Copied, SaveOutcome, SaveCode) = (false, string.Empty, string.Empty, false, string.Empty, string.Empty);
        (CopyOutcome, CopyCode, RerunAnnouncement) = (string.Empty, string.Empty, string.Empty);
        Announcement = string.Empty;
        ResetIdentity();
        ResetSameFile();
    }

    [RelayCommand]
    private void ToggleCheckDetails() => CheckDetailsOpen = !CheckDetailsOpen;

    [RelayCommand]
    private void ToggleFixDetails() => FixDetailsOpen = !FixDetailsOpen;

    [RelayCommand]
    private void ToggleCommits() => CommitsOpen = !CommitsOpen;

    [RelayCommand]
    private void ToggleCommand() => CommandOpen = !CommandOpen;

    [RelayCommand]
    private void ToggleReportDetails() => ReportDetailsOpen = !ReportDetailsOpen;

    /// <summary>Try again (the pages' error).</summary>
    [RelayCommand]
    private Task Retry() => ReloadAsync();

    [RelayCommand]
    private void GoToBoard() => OpenBoard?.Invoke();

    [RelayCommand]
    private void GoToDelivery() => OpenDelivery?.Invoke();

    [RelayCommand]
    private void GoToReport() => OpenReport?.Invoke();

    [RelayCommand]
    private void GoToFinalCheck() => OpenFinalCheck?.Invoke();

    [RelayCommand]
    private void GoToAutonomous() => TryAutonomous?.Invoke();

    /// <summary>Check again: the hand-off once more. Delivered: the page turns (the Proof moment); otherwise it says so, nothing changed.</summary>
    [RelayCommand(CanExecute = nameof(CanCheck))]
    private async Task CheckAgain()
    {
        if (Root is not { } root || SpecId is not { } specId)
            return;
        if (Delivery is { CanCheckFinalAgain: true })
        {
            CheckFinal(specId);
            return;
        }
        var catchUp = Delivery is { CanCatchUp: true };
        var showing = _showing;
        IsChecking = true;
        (CheckOutcome, CheckCode) = (string.Empty, string.Empty);
        Result<HandoffState, PresentationError> result;
        try
        {
            result = await Task.Run(() => _deps.CheckHandoff(root, specId)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A seam that throws never leaves the button busy, and is never swallowed: words, then the code.
            result = new PresentationError(CheckFailedCode, ex.GetType().Name + ": " + ex.Message);
        }
        Task reread = Task.CompletedTask;
        await OnUi(() =>
        {
            if (showing != _showing)
                return; // another feature is on screen: this check belongs to the one before
            IsChecking = false;
            if (!result.TryGetValue(out var handoff))
                (CheckOutcome, CheckCode) = (FinishText.CheckFailed, FinishText.Code(result.Error.Code));
            else if (catchUp && handoff.Code is HandoffCodes.BaseMoved or HandoffCodes.NotFastForward)
            {
                // M3-36: still moved on after the hand-off was decided again: the run brings the project's new work in and checks it.
                CheckFinal(specId, catchUp: true);
                reread = LoadAsync(quiet: true);
                return;
            }
            else if (!handoff.IsDelivered)
                (CheckOutcome, CheckCode) = (FinishText.StillInTheWay, FinishText.Code(handoff.Code));
            Announcement = CheckOutcome;
            // F-04: the reread starts here, on the UI thread (its generation and loading state are the UI's), never after the hop.
            reread = LoadAsync(quiet: true); // the saved hand-off is the page's truth (delivered or the new reason)
        }).ConfigureAwait(false);
        await reread.ConfigureAwait(false);
    }

    /// <summary>
    /// Review round 2: the final check could not run, so Check again runs the feature once more through the app's run, which
    /// checks again and hands off only if it passes. Refused (a run is live, the project is paused): said, with its code.
    /// </summary>
    private void CheckFinal(string specId, bool catchUp = false)
    {
        var refused = CheckFinalAgain is { } start ? start(specId) : new PresentationError(NoRunCode, "this window hosts no run");
        _catchingUp = catchUp;
        if (!ReferenceEquals(refused, FinalAgainPending))
            ReportFinalAgain(refused);
    }

    /// <summary>M3-36: this Check again brings the project's new work in (base_moved / not_fast_forward), so its outcome says so.</summary>
    private bool _catchingUp;

    /// <summary>Check again waits for the Git name and email: the outcome is reported later (M3-38 review F-04).</summary>
    public static readonly PresentationError FinalAgainPending = new("final_again_pending", "waiting for the Git name and email");

    /// <summary>The name and email form was cancelled: the final check did not start.</summary>
    public void ReportFinalNotStarted()
    {
        if (_sameFileRun)
        {
            ReportFinalAgain(new PresentationError(NoRunCode, "the Git name and email form was cancelled")); // M3-39: the answer waits
            return;
        }
        (CheckOutcome, CheckCode) = (FinishText.FinalAgainNotStarted, string.Empty);
        Announcement = CheckOutcome;
    }

    /// <summary>What starting the final check again did: started (null), or why not (M3-38: reported once the name and email are in).</summary>
    public void ReportFinalAgain(PresentationError? refused)
    {
        if (_sameFileRun)
        {
            // M3-39: the answer is saved either way; started, the page shows its steps, refused, it says the answer waits.
            _sameFileRun = false;
            (SameFileOutcome, SameFileCode) = refused is { } r ? (SameFileText.NotStartedYet, FinishText.Code(r.Code)) : (string.Empty, string.Empty);
            if (SameFileOutcome.Length > 0)
                Announcement = SameFileOutcome;
            return;
        }
        (CheckOutcome, CheckCode) = refused is { } e
            ? (_catchingUp ? FinishText.CatchUpRefused : FinishText.FinalAgainRefused, FinishText.Code(e.Code))
            : (_catchingUp ? FinishText.CatchUpStarted : FinishText.FinalAgainStarted, string.Empty);
        Announcement = CheckOutcome;
    }

    /// <summary>Starts the feature's run again to check once more (the shell's hosted run); null when it started, else why not.</summary>
    public Func<string, PresentationError?>? CheckFinalAgain { get; set; }

    /// <summary>The code of a Check again with no hosted run to start.</summary>
    public const string NoRunCode = "no_hosted_run";

    /// <summary>The code of a check whose seam threw (a check that failed returns its own code).</summary>
    public const string CheckFailedCode = "handoff_check_failed";

    /// <summary>Check again where something stood in the way, or where the final check could not run; a feature not proven stays held.</summary>
    private bool CanCheck() => !IsChecking && Delivery is { CanCheckAgain: true };

    /// <summary>The code of a folder to open that is gone (a worktree removed since the hand-off was decided).</summary>
    public const string FolderMissingCode = "folder_missing";

    /// <summary>The code of a clipboard Windows would not let the app write.</summary>
    public const string ClipboardFailedCode = "clipboard_unavailable";

    /// <summary>Opens the folder the command runs in (the user's project folder, or the worktree that holds the branch), if it is still there.</summary>
    [RelayCommand]
    private void OpenFolder()
    {
        if (Root is not { } root)
            return;
        var folder = Delivery?.RunIn ?? root;
        if (!Directory.Exists(folder))
        {
            (CheckOutcome, CheckCode) = (FinishText.FolderGone, FinishText.Code(FolderMissingCode));
            return;
        }
        _deps.Launcher.OpenFolder(folder);
    }

    /// <summary>
    /// Copies the command exactly as the engine gave it (it only ever names the two branches; G-01). A clipboard another app
    /// holds throws (COMException on Windows): said in plain words with its code, never swallowed, and Copy stays as it was.
    /// </summary>
    [RelayCommand]
    private void CopyCommand()
    {
        if (Delivery?.Command is not { } command)
            return;
        try
        {
            _deps.Clipboard.SetText(command);
        }
        catch (System.Runtime.InteropServices.ExternalException ex)
        {
            Copied = false;
            (CopyOutcome, CopyCode) = (FinishText.CopyFailed, FinishText.Code(ClipboardFailedCode) + " (" + ex.GetType().Name + " 0x"
                + ex.ErrorCode.ToString("X8", System.Globalization.CultureInfo.InvariantCulture) + ")");
            return;
        }
        Copied = true;
        (CopyOutcome, CopyCode) = (FinishText.Copied, string.Empty);
    }

    /// <summary>"Save as a file": the report as Markdown in the project, written off the UI thread.</summary>
    [RelayCommand]
    private async Task SaveReport()
    {
        if (Root is not { } root || _facts is not { } facts || Report is not { Ready: true } page)
            return;
        var showing = _showing;
        var saved = await Task.Run(() => ReportDisplay.Save(root, page, facts)).ConfigureAwait(false);
        await OnUi(() =>
        {
            if (showing != _showing)
                return;
            if (saved.TryGetValue(out var path))
                (SaveOutcome, SaveCode) = (FinishText.ReportSaved + ": " + Path.GetRelativePath(root, path), string.Empty);
            else
                (SaveOutcome, SaveCode) = (FinishText.ReportNotSaved, FinishText.Code(saved.Error.Code));
            Announcement = SaveOutcome;
        }).ConfigureAwait(false);
    }

    partial void OnDeliveryChanged(DeliveryPage? value)
    {
        CheckAgainCommand.NotifyCanExecuteChanged();
        if (value?.Command is null)
            Copied = false;
    }
}
