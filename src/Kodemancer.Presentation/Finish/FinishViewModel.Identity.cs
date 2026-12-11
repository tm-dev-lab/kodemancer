using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Models;
using Kodemancer.Presentation.Shell;

namespace Kodemancer.Presentation.Finish;

/// <summary>
/// M3-38 (gap3/GitName, owner 2026-12-11): the delivery waits for the person's name and email. The form opens by itself when
/// the waiting Delivery page is shown (G1), once per feature until it is answered; Cancel leaves the work waiting safely and the
/// step says so ("Waiting for your name and email"); "Add your name and email" and Needs you open it again. Save writes them
/// (Hosting, only on the click), shows G3's "Saved." bar, which closes by itself after <see cref="SavedBarFor"/> or with its
/// Close button, and the hand-off is decided again at once (the same check as Check again): the delivery goes on by itself.
/// </summary>
public sealed partial class FinishViewModel
{
    /// <summary>How long G3's bar stays (owner approved: a few seconds).</summary>
    public static readonly TimeSpan SavedBarFor = TimeSpan.FromSeconds(6);

    private readonly HashSet<string> _identityCanceled = new(StringComparer.Ordinal);
    private IdentityFormViewModel? _identityForm;
    private ITimer? _savedBarTimer;
    private FinishPageKind? _shown;

    /// <summary>The page on screen, or null (the Proof moment and the announcements are only for a page being watched).</summary>
    public FinishPageKind? Shown
    {
        get => _shown;
        set
        {
            _shown = value;
            AskForIdentityIfWaiting();
        }
    }

    /// <summary>The name and email form (one per window; the dialog shows it while <see cref="IsIdentityFormOpen"/>).</summary>
    public IdentityFormViewModel IdentityForm => _identityForm ??= CreateIdentityForm();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DeliveryWord))]
    public partial bool IsIdentityFormOpen { get; private set; }

    /// <summary>Saved: the hand-off is being decided again (G3's steps, "Putting it into your project" turning).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DeliveryWord))]
    public partial bool IsResuming { get; private set; }

    /// <summary>G3's bar is shown.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DeliveryWord))]
    public partial bool SavedBarOpen { get; private set; }

    /// <summary>The name just saved ("Signed as Ana Souza"); empty before.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SavedRest), nameof(SignedAs))]
    public partial string SavedName { get; private set; } = string.Empty;

    public string SavedRest => IdentityText.SavedRest(SavedName);

    public string SignedAs => FinishText.SignedAs(SavedName);

    /// <summary>The harness's identity words (part of <see cref="DeliveryWord"/>): waiting, form, form-error, saved.</summary>
    private string IdentityWord => IsResuming ? "identity-saved"
        : IsIdentityFormOpen ? IdentityForm.HasEmailError || IdentityForm.HasNameError ? "identity-error" : "identity-form"
        : "identity-waiting";

    /// <summary>"Add your name and email" on the waiting step, and Needs you: the form again.</summary>
    [RelayCommand]
    public void AddIdentity()
    {
        if (Delivery is not { WaitingForIdentity: true } || IsIdentityFormOpen)
            return;
        IdentityForm.Reset();
        IdentityForm.CancelNote = IdentityText.CancelNoteDelivery;
        IsIdentityFormOpen = true;
    }

    [RelayCommand]
    private void CloseSavedBar()
    {
        _savedBarTimer?.Dispose();
        _savedBarTimer = null;
        SavedBarOpen = false;
    }

    /// <summary>G1: the waiting page opens the form once per feature (a Cancel is respected until the person asks again).</summary>
    private void AskForIdentityIfWaiting()
    {
        if (_shown == FinishPageKind.Delivery && Delivery is { WaitingForIdentity: true } && !IsResuming && SpecId is { } spec
            && !_identityCanceled.Contains(spec) && !IsIdentityFormOpen)
            AddIdentity();
    }

    private IdentityFormViewModel CreateIdentityForm()
    {
        var form = new IdentityFormViewModel((name, email, ct) => Root is { } root
            ? _deps.SaveIdentity(root)(name, email, ct)
            : Task.FromResult<Result<string, PresentationError>>(new PresentationError(NoRunCode, "no project is open")));
        form.Canceled += () =>
        {
            if (SpecId is { } spec)
                _identityCanceled.Add(spec);
            IsIdentityFormOpen = false; // nothing written; the work waits safely
        };
        form.Saved += OnIdentitySaved;
        form.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(IdentityFormViewModel.HasEmailError) or nameof(IdentityFormViewModel.HasNameError))
                OnPropertyChanged(nameof(DeliveryWord));
        };
        return form;
    }

    private void OnIdentitySaved(string name)
    {
        IsIdentityFormOpen = false;
        SavedName = name;
        SavedBarOpen = true;
        Announcement = IdentityText.SavedLead + IdentityText.SavedRest(name);
        _savedBarTimer?.Dispose();
        _savedBarTimer = _deps.Time.CreateTimer(_ => _deps.Dispatcher.Post(() => SavedBarOpen = false), null, SavedBarFor, Timeout.InfiniteTimeSpan);
        _ = ResumeAsync();
    }

    /// <summary>The blocked step goes on by itself: the hand-off decided again, then the page reread (delivered, or why not).</summary>
    private async Task ResumeAsync()
    {
        if (Root is not { } root || SpecId is not { } specId)
            return;
        var showing = _showing;
        IsResuming = true;
        Result<HandoffState, PresentationError> result;
        try
        {
            result = await Task.Run(() => _deps.CheckHandoff(root, specId)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            result = new PresentationError(CheckFailedCode, ex.GetType().Name + ": " + ex.Message);
        }
        Task reread = Task.CompletedTask;
        await OnUi(() =>
        {
            if (showing != _showing)
                return;
            IsResuming = false;
            if (!result.TryGetValue(out var handoff))
                (CheckOutcome, CheckCode) = (FinishText.CheckFailed, FinishText.Code(result.Error.Code));
            else if (!handoff.IsDelivered && !handoff.IsWaitingForIdentity)
                (CheckOutcome, CheckCode) = (FinishText.StillInTheWay, FinishText.Code(handoff.Code));
            reread = LoadAsync(quiet: true);
        }).ConfigureAwait(false);
        await reread.ConfigureAwait(false);
    }

    private void ResetIdentity()
    {
        IsResuming = false;
        IsIdentityFormOpen = false;
    }
}
