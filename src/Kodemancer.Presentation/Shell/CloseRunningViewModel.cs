using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// M3-28 (the view M3-07 left for later, <c>gap1/CloseRunning</c>, approved): closing the window or the project while a run is
/// live asks first. "Keep working" (the default focus) keeps the run; "Close when safe" (the primary) stops it at its next safe
/// point (an integration is never cut, DLV-068), shows "Finishing the current step…" and closes by itself when the run has
/// stopped. There is no "Close now" (owner). A command waiting for an answer is refused by the close, and the dialog says so on
/// the main path.
/// </summary>
public sealed partial class CloseRunningViewModel : ObservableObject
{
    private readonly Action _keep;
    private readonly Action _confirm;

    public CloseRunningViewModel(Action keep, Action confirm)
    {
        _keep = keep ?? throw new ArgumentNullException(nameof(keep));
        _confirm = confirm ?? throw new ArgumentNullException(nameof(confirm));
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Word))]
    public partial bool IsOpen { get; private set; }

    /// <summary>"Close when safe" was chosen: the run finishes its current step (the frame's inset).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Word))]
    public partial bool IsFinishing { get; private set; }

    [ObservableProperty]
    public partial string Body { get; private set; } = string.Empty;

    /// <summary>A command waits for an answer: "A command waiting for your answer will be refused." shows on the main path.</summary>
    [ObservableProperty]
    public partial bool RefusesApproval { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DetailsToggleText))]
    public partial bool ShowDetails { get; set; }

    /// <summary>The details toggle's words: "Show details · …" or "Hide details".</summary>
    public string DetailsToggleText => ShowDetails ? RunText.CloseHideDetails : RunText.CloseShowDetails;

    /// <summary>The harness's word: null when closed, else <c>close-running</c> or <c>close-finishing</c>. Not shown.</summary>
    public string? Word => !IsOpen ? null : IsFinishing ? "close-finishing" : "close-running";

    /// <summary>
    /// Opens the dialog for <paramref name="feature"/> (its title; null when the lane is not drawn yet). With
    /// <paramref name="finishing"/> (the project was already closed while its run was live), it opens on "Finishing the current
    /// step…": the run is stopping already, so there is nothing to choose.
    /// </summary>
    public void Open(string? feature, bool refusesApproval, bool finishing = false)
    {
        Body = RunText.CloseBody(feature);
        RefusesApproval = refusesApproval;
        ShowDetails = false;
        IsFinishing = finishing;
        IsOpen = true;
    }

    /// <summary>A command started waiting (or was answered) while the dialog is open.</summary>
    public void SetRefusesApproval(bool refuses) => RefusesApproval = refuses;

    /// <summary>The run stopped (or the close went through): the dialog goes away.</summary>
    public void Done()
    {
        IsOpen = false;
        IsFinishing = false;
    }

    [RelayCommand]
    private void KeepWorking()
    {
        if (!IsOpen || IsFinishing)
            return;
        IsOpen = false;
        _keep();
    }

    [RelayCommand]
    private void CloseWhenSafe()
    {
        if (!IsOpen || IsFinishing)
            return;
        IsFinishing = true;
        _confirm();
    }

    [RelayCommand]
    private void ToggleDetails() => ShowDetails = !ShowDetails;
}
