using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Autonomy;
using Kodemancer.Hosting.Delivery;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// Answers a stopped feature's spending-limit wait ("continue", as the CLI's <c>unblock --option continue</c>), so it goes on
/// with its next run. A seam so the Linux tests need no runner; the app's is <see cref="RaiseLimitViewModel.Continue"/>.
/// </summary>
public delegate DeliveryError? ContinueWait(string root, string specId, string taskId, string note);

/// <summary>
/// M3-24 UI part B (gap3/SpendingWarning flyout, gap3/Parked's "Raise the limit"; owner recommendations 2 and 7): raises a
/// feature's spending limit. One sentence says the yes to Autonomous is saved again with the new limit and the date; there is no
/// second dialog. Raising records the feature's consent again through <see cref="AutonomyConsents.Record"/> (same person, now,
/// the new limit; the engine refuses a cap above the consented one, so the consent has to carry it).
/// <list type="bullet">
/// <item>For the feature being built, a consent saved again stops its run at the next safe point (review F-05), and the next
/// run uses the new limit: the flyout says so plainly.</item>
/// <item>For a feature that stopped at its limit, the budget wait is also continued, so it goes on next, once the feature being
/// built is done ("Limit raised · goes on next"; <c>QueueOrder.NextApproved</c> puts an answered stopped feature first).</item>
/// </list>
/// The field takes the consent dialog's amounts (<see cref="AutonomyConsentViewModel.ParseLimit"/>) and must be above the
/// consent's own recorded limit (review F-02: never the limit shown, which can be the run's cap) and at most the run's own cap,
/// so a raise never lowers or adds a consent limit and never promises more than the run will use. It is opened only when a
/// raise can take effect (<see cref="AutonomyDisplay.RaiseFor"/>). Results, never exceptions.
/// </summary>
public sealed partial class RaiseLimitViewModel(TimeProvider time, ContinueWait continueWait) : ObservableObject
{
    private readonly TimeProvider _time = time ?? throw new ArgumentNullException(nameof(time));
    private readonly ContinueWait _continue = continueWait ?? throw new ArgumentNullException(nameof(continueWait));
    private string? _root;
    private string? _waitingTask;
    private decimal _spent;
    private decimal _current;
    private decimal? _ceiling;
    private bool _ceilingFromSettings;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RaiseCommand))]
    public partial bool IsOpen { get; private set; }

    /// <summary>The feature the flyout is about (never shown).</summary>
    [ObservableProperty]
    public partial string? SpecId { get; private set; }

    [ObservableProperty]
    public partial string Title { get; private set; } = string.Empty;

    /// <summary>"$12.04 spent so far. Your yes to Autonomous is saved again…", then what happens to the run.</summary>
    [ObservableProperty]
    public partial string Note { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RaiseText))]
    [NotifyCanExecuteChangedFor(nameof(RaiseCommand))]
    public partial string LimitText { get; set; } = string.Empty;

    /// <summary>The field's plain error; null while the amount is valid.</summary>
    [ObservableProperty]
    public partial string? LimitError { get; private set; }

    /// <summary>The coded error of a failed save; <see cref="ProblemText"/> says it in words.</summary>
    [ObservableProperty]
    public partial PresentationError? Problem { get; private set; }

    [ObservableProperty]
    public partial string ProblemText { get; private set; } = string.Empty;

    /// <summary>True for a feature that stopped at its limit: the primary also continues it ("… and continue").</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RaiseText))]
    public partial bool Stopped { get; private set; }

    /// <summary>The one primary: "Raise to $20.00" (or "… and continue"); "Raise the limit" while the amount is not valid.</summary>
    public string RaiseText => Parse(LimitText).Limit is { } limit ? AutonomyText.RaiseTo(ShellText.Usd(limit), Stopped) : AutonomyText.RaiseTheLimit;

    /// <summary>Raised after a successful raise (the view closes its flyout; the feed reloads the files a moment later).</summary>
    public event Action? Raised;

    /// <summary>
    /// Opens the flyout for a feature; the field starts at the consent's limit plus $5 (above what was spent when that is
    /// already past it), never above the run's own cap.
    /// </summary>
    /// <param name="raise">The consent's own limit and the run's cap (<see cref="AutonomyDisplay.RaiseFor"/>).</param>
    /// <param name="waitingTask">For a stopped feature, the task waiting at its limit; null for the feature being built.</param>
    public void Open(string root, string specId, string title, decimal spent, RaiseFigures raise, bool stopped, string? waitingTask)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        ArgumentException.ThrowIfNullOrEmpty(specId);
        ArgumentNullException.ThrowIfNull(raise);
        _root = root;
        _spent = spent;
        _current = raise.FromUsd;
        _ceiling = raise.CeilingUsd;
        _ceilingFromSettings = raise.CeilingFromSettings;
        _waitingTask = waitingTask;
        SpecId = specId;
        Title = AutonomyText.RaiseTitle(title);
        Stopped = stopped;
        Note = AutonomyText.RaiseNote(ShellText.Usd(spent)) + " " + (stopped ? AutonomyText.RaiseWhileStopped : AutonomyText.RaiseWhileRunning);
        Problem = null;
        ProblemText = string.Empty;
        var start = (_current + 5m > spent ? _current : Math.Ceiling(spent)) + 5m;
        LimitText = ShellText.Usd(_ceiling is { } ceiling ? Math.Min(start, ceiling) : start);
        IsOpen = true;
    }

    [RelayCommand]
    private void AddFive() => Add(5m);

    [RelayCommand]
    private void AddTen() => Add(10m);

    private void Add(decimal amount) =>
        LimitText = ShellText.Usd((Parse(LimitText).Limit ?? Math.Max(_current, _spent)) + amount);

    [RelayCommand]
    public void Cancel() => IsOpen = false;

    private bool CanRaise() => IsOpen && Parse(LimitText).Error is null && Parse(LimitText).Limit is not null;

    [RelayCommand(CanExecute = nameof(CanRaise))]
    private void Raise()
    {
        if (!CanRaise() || _root is null || SpecId is null || Parse(LimitText).Limit is not { } limit)
            return;
        var paths = new DeliveryPaths(_root);
        // The feature's own yes is saved again by the same person, with the new limit and the date.
        var current = AutonomyConsents.For(paths, SpecId);
        if (!current.TryGetValue(out var consent) || consent is not { Scope: ConsentScope.Feature })
        {
            Fail(AutonomyText.RaiseNotSaved, current.IsSuccess
                ? new DeliveryError(AutonomyCodes.ConsentMissing, $"no consent of its own covers '{SpecId}'") : current.Error);
            return;
        }
        // Review F-02: read again at save time; a raise never lowers the recorded limit and never adds one where none is recorded.
        if (consent.SpendLimitUsd is not { } saved || saved >= limit)
        {
            Fail(AutonomyText.RaiseChangedElsewhere, new DeliveryError(PresentationCodes.LimitNotRaised,
                $"the recorded limit for '{SpecId}' is {(consent.SpendLimitUsd is { } r ? r + " USD" : "none")}, not below {limit} USD"));
            return;
        }
        var recorded = AutonomyConsents.Record(paths, new AutonomyConsent(ConsentScope.Feature, SpecId, consent.AcceptedBy, _time.GetUtcNow(), limit));
        if (!recorded.IsSuccess)
        {
            Fail(AutonomyText.RaiseNotSaved, recorded.Error);
            return;
        }
        if (Stopped && _waitingTask is { } task && _continue(_root, SpecId, task, "spending limit raised to " + ShellText.Usd(limit)) is { } notContinued)
        {
            Fail(AutonomyText.RaiseNotContinued, notContinued);
            return;
        }
        IsOpen = false;
        Raised?.Invoke();
    }

    private void Fail(string words, DeliveryError error)
    {
        Problem = new PresentationError(error.Code, error.Detail);
        ProblemText = words;
    }

    partial void OnLimitTextChanged(string value) => LimitError = Parse(value).Error;

    /// <summary>The consent dialog's amount rules, above the consent's limit (a raise must raise) and at most the run's own cap.</summary>
    private (decimal? Limit, string? Error) Parse(string text)
    {
        var parsed = AutonomyConsentViewModel.ParseLimit(text, _spent);
        if (parsed.Limit is { } limit && limit <= _current)
            return (null, AutonomyText.LimitNotAboveCurrent(ShellText.Usd(_current)));
        if (parsed.Limit is { } above && _ceiling is { } ceiling && above > ceiling)
            return (null, _ceilingFromSettings ? AutonomyText.LimitAboveSettingsLimit(ShellText.Usd(ceiling)) : AutonomyText.LimitAboveOpenLimit(ShellText.Usd(ceiling)));
        return parsed.Error is null && parsed.Limit is null ? (null, AutonomyText.LimitNotAnAmount) : parsed;
    }

    /// <summary>
    /// The app's <see cref="ContinueWait"/>: Hosting's <c>unblock</c> with <c>continue</c> under the feature's run lock, as the CLI
    /// does it; no model is called.
    /// </summary>
    public static DeliveryError? Continue(string root, string specId, string taskId, string note)
    {
        var done = DeliveryService.Unblock(Hosting.HostContext.System(), root, new DeliverySettings(specId), taskId, "continue", note);
        return done.IsSuccess ? null : new DeliveryError(done.Error.Code, done.Error.Message);
    }
}
