using CommunityToolkit.Mvvm.ComponentModel;
using Kodemancer.Hosting.Processes;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// M3-38 (orchestrator, 2026-12-11): the app asks for the Git name and email before any work is saved, so every commit of the
/// run carries them. Approve (and Approve fix, Start), Continue and Try again first read Git's name and email; when either is
/// missing, the same form opens and nothing starts. Save writes them and the run starts; Cancel starts nothing, the plan stays
/// approved and the Board says so in one plain line. The delivery's own wait stays as the safety net (removed mid-run).
/// </summary>
public sealed partial class ShellViewModel
{
    private IdentityFormViewModel? _startIdentity;
    private Action? _waitingStart;
    private Action? _waitingCancel;

    /// <summary>The form asked before a run starts (one per window).</summary>
    public IdentityFormViewModel RunIdentityForm => _startIdentity ??= CreateRunIdentityForm();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SceneState))]
    public partial bool IsRunIdentityOpen { get; private set; }

    /// <summary>Cancelled: "Nothing started. …" on the Board until a run starts.</summary>
    [ObservableProperty]
    public partial string RunIdentityLine { get; private set; } = string.Empty;

    partial void OnRunIdentityLineChanged(string value) => Board.StartLine = value;

    /// <summary>Starts <paramref name="start"/> once Git has a name and email (the app only; the view-model tests start at once).</summary>
    /// <param name="canceled">What a cancelled form (or one already open) says; null: the Board's line for Continue.</param>
    private void StartWithIdentity(Action start, Action? canceled = null) => _ = StartWithIdentityAsync(start, canceled);

    /// <summary>Resume: the Board's line names Resume (review M3-38 F-05).</summary>
    private void ResumeWithIdentity(Action start) =>
        StartWithIdentity(start, () => RunIdentityLine = IdentityText.NothingStartedResume);

    private async Task StartWithIdentityAsync(Action start, Action? canceled)
    {
        canceled ??= () => RunIdentityLine = IdentityText.NothingStarted;
        if (IsRunIdentityOpen)
        {
            canceled(); // another start is already asking: this one starts nothing
            return;
        }
        if (!_services.AskForIdentity || Project is not { } project)
        {
            start();
            return;
        }
        var missing = await Task.Run(() => GitIdentityWriter.IsMissingAsync(_services.Processes, project.Root)).ConfigureAwait(false);
        // Back on the UI thread through the dispatcher, never through whatever context the read finished on (CI race, M3-38).
        _services.Dispatcher.Post(() => AfterIdentityRead(missing, start, canceled));
    }

    private void AfterIdentityRead(bool missing, Action start, Action canceled)
    {
        if (!missing)
        {
            RunIdentityLine = string.Empty;
            start();
            return;
        }
        if (IsRunIdentityOpen)
        {
            canceled();
            return;
        }
        _waitingStart = start;
        _waitingCancel = canceled;
        RunIdentityForm.Reset();
        IsRunIdentityOpen = true;
        OnPropertyChanged(nameof(IsModalOpen));
    }

    private IdentityFormViewModel CreateRunIdentityForm()
    {
        var form = new IdentityFormViewModel(IdentityFormViewModel.Hosted(_services.Processes,
            () => Project?.Root ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)))
        {
            CancelNote = IdentityText.CancelNoteStart,
        };
        form.Canceled += () =>
        {
            var cancel = _waitingCancel;
            (_waitingStart, _waitingCancel) = (null, null);
            CloseRunIdentity();
            cancel?.Invoke();
        };
        form.Saved += savedName =>
        {
            var start = _waitingStart;
            (_waitingStart, _waitingCancel) = (null, null);
            RunIdentityLine = string.Empty;
            CloseRunIdentity();
            start?.Invoke(); // the run starts by itself
        };
        return form;
    }

    private void CloseRunIdentity()
    {
        IsRunIdentityOpen = false;
        OnPropertyChanged(nameof(IsModalOpen));
    }
}
