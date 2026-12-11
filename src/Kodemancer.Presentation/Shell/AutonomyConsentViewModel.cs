using System.Globalization;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kodemancer.Core.Delivery;
using Kodemancer.Hosting.Delivery;
using Kodemancer.Hosting.Processes;

namespace Kodemancer.Presentation.Shell;

/// <summary>Where the dialog's Git identity check is: the answer is saved with the user's Git name (M3-38's form sets it on Save).</summary>
public enum IdentityCheck
{
    Checking,
    Ready,
    Missing,
    Unreadable,
}

/// <summary>
/// M3-24 UI part A: the Autonomous consent dialog (gap2/AutonomousConsent), feature scope. Opened by the lane's switch for the
/// active feature; "Turn on Autonomous" records the consent through Hosting's <see cref="AutonomyConsents"/> (who: the Git
/// name read by <see cref="GitRepositoryCreator.UserNameAsync"/>; when: the clock; the optional spending limit typed here,
/// none when the field is empty) and closes. Cancel closes and records nothing. The primary stays off while a typed limit is
/// not a positive amount above what is already spent, and while Git has no name or email (M3-38: the form writes them on Save).
/// Results, never exceptions.
/// </summary>
public sealed partial class AutonomyConsentViewModel(IProcessRunner runner, TimeProvider time) : ObservableObject
{
    private readonly IProcessRunner _runner = runner ?? throw new ArgumentNullException(nameof(runner));
    private readonly TimeProvider _time = time ?? throw new ArgumentNullException(nameof(time));
    private string? _root;
    private string? _who;
    private decimal _spent;
    private int _generation;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AcceptCommand))]
    public partial bool IsOpen { get; private set; }

    /// <summary>The feature the dialog was opened for; the board closes the dialog when the lane shows another one.</summary>
    [ObservableProperty]
    public partial string? SpecId { get; private set; }

    [ObservableProperty]
    public partial string Intro { get; private set; } = string.Empty;

    /// <summary>The dialog's title: the feature's question, or the project's (M3-15, opened from Settings).</summary>
    [ObservableProperty]
    public partial string Title { get; private set; } = AutonomyText.Title;

    /// <summary>M3-15: what the answer covers. The project scope has no limit field (its limit is Settings' "For each feature").</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsLimit))]
    public partial ConsentScope Scope { get; private set; } = ConsentScope.Feature;

    public bool ShowsLimit => Scope == ConsentScope.Feature;

    [ObservableProperty]
    public partial string LimitNote { get; private set; } = string.Empty;

    /// <summary>The spending limit as typed ("$15.00"); checked on every change.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AcceptCommand))]
    public partial string LimitText { get; set; } = string.Empty;

    /// <summary>The limit's plain error under the field; null while the text is empty or valid.</summary>
    [ObservableProperty]
    public partial string? LimitError { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IdentityMissing), nameof(IdentityUnreadable))]
    [NotifyCanExecuteChangedFor(nameof(AcceptCommand))]
    public partial IdentityCheck Identity { get; private set; }

    /// <summary>The coded error of the last failed save or identity read (no frame: plain words, the code beside).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProblemText))]
    public partial PresentationError? Problem { get; private set; }

    /// <summary>The plain words beside <see cref="Problem"/>'s code: Git could not be read, or the answer was not saved.</summary>
    public string ProblemText => Identity == IdentityCheck.Unreadable ? AutonomyText.IdentityUnreadable : AutonomyText.NotSaved;

    public bool IdentityMissing => Identity == IdentityCheck.Missing;

    public bool IdentityUnreadable => Identity == IdentityCheck.Unreadable;

    /// <summary>The limit as a number; null when the field is empty (no limit) or not valid (see <see cref="LimitError"/>).</summary>
    public decimal? Limit => ParseLimit(LimitText, _spent).Limit;

    /// <summary>Raised after the dialog closes: true when the consent was recorded, false on Cancel.</summary>
    public event Action<bool>? Closed;

    /// <summary>
    /// Opens the dialog for the lane's feature: the limit prefilled with the run's cap (none: empty, which is no limit, owner
    /// 2026-12-10), then Git's name is read in the project folder.
    /// </summary>
    public Task OpenAsync(string root, LaneDisplay lane)
    {
        ArgumentNullException.ThrowIfNull(lane);
        return OpenAsync(root, lane.SpecId, lane.Title, lane.SpentUsd, lane.LimitUsd);
    }

    /// <summary>M3-14: the same dialog for a feature still being planned (the plan's "How it runs" switch).</summary>
    public async Task OpenAsync(string root, string specId, string title, decimal spentUsd, decimal? capUsd)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        ArgumentException.ThrowIfNullOrEmpty(specId);
        ArgumentNullException.ThrowIfNull(title);
        _spent = spentUsd;
        SpecId = specId;
        Scope = ConsentScope.Feature;
        Title = AutonomyText.Title;
        Intro = AutonomyText.Intro(title);
        LimitNote = AutonomyText.LimitNote(ShellText.Usd(spentUsd));
        LimitText = capUsd is > 0m and { } cap ? ShellText.Usd(cap) : string.Empty;
        await ReadIdentityAsync(root).ConfigureAwait(true);
    }

    /// <summary>
    /// M3-15: opens the dialog for the whole project (Settings › How features run › Autonomous). Accepting records a
    /// project consent with no limit of its own: the project's limit is Settings' "For each feature", applied to every run.
    /// </summary>
    public async Task OpenForProjectAsync(string root, string project)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        ArgumentException.ThrowIfNullOrEmpty(project);
        _spent = 0m;
        SpecId = null;
        Scope = ConsentScope.Project;
        Title = AutonomyText.ProjectTitle(project);
        Intro = AutonomyText.ProjectIntro(project);
        LimitNote = string.Empty;
        LimitText = string.Empty;
        await ReadIdentityAsync(root).ConfigureAwait(true);
    }

    private IdentityFormViewModel? _identityForm;

    /// <summary>
    /// M3-38: Git has no name or email, so the dialog shows the name and email form (gap3/GitName's fields) where it showed a
    /// command. Save writes them (only on the click) and the name is read again, which turns the primary on; Cancel closes.
    /// </summary>
    public IdentityFormViewModel IdentityForm => _identityForm ??= CreateIdentityForm();

    private IdentityFormViewModel CreateIdentityForm()
    {
        var form = new IdentityFormViewModel(IdentityFormViewModel.Hosted(_runner,
            () => _root is { } root && Directory.Exists(root) ? root : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)))
        {
            CancelNote = IdentityText.CancelNoteAutonomy,
            ShowsCancel = false, // the dialog's own Cancel closes it
        };
        form.Canceled += Cancel;
        form.Saved += savedName =>
        {
            if (_root is { } root)
                _ = ReadIdentityAsync(root);
        };
        return form;
    }

    private async Task ReadIdentityAsync(string root)
    {
        var generation = ++_generation;
        _root = root;
        _who = null;
        Problem = null;
        Identity = IdentityCheck.Checking;
        IsOpen = true;
        var name = await GitRepositoryCreator.UserNameAsync(_runner, root).ConfigureAwait(true);
        if (generation != _generation || !IsOpen)
            return;
        if (name.TryGetValue(out var who))
        {
            _who = who;
            Identity = IdentityCheck.Ready;
        }
        else
        {
            Identity = name.Error.Code == ShellCodes.GitIdentityMissing ? IdentityCheck.Missing : IdentityCheck.Unreadable;
            if (Identity == IdentityCheck.Missing)
                IdentityForm.Reset();
            Problem = Identity == IdentityCheck.Unreadable ? name.Error : null;
        }
    }

    /// <summary>Cancel or Esc: closes and records nothing (the switch stays Guided).</summary>
    [RelayCommand]
    public void Cancel() => Close(accepted: false);

    private bool CanAccept() => IsOpen && Identity == IdentityCheck.Ready && ParseLimit(LimitText, _spent).Error is null;

    /// <summary>"Turn on Autonomous": records the feature's consent; a failed save keeps the dialog open with the reason.</summary>
    [RelayCommand(CanExecute = nameof(CanAccept))]
    private void Accept()
    {
        if (!CanAccept() || _root is null || _who is null || (Scope == ConsentScope.Feature && SpecId is null))
            return;
        var consent = new AutonomyConsent(Scope, SpecId, _who, _time.GetUtcNow(), Scope == ConsentScope.Feature ? Limit : null);
        var recorded = AutonomyConsents.Record(new DeliveryPaths(_root), consent);
        if (!recorded.IsSuccess)
        {
            Problem = new PresentationError(recorded.Error.Code, recorded.Error.Detail);
            return;
        }
        Close(accepted: true);
    }

    private void Close(bool accepted)
    {
        if (!IsOpen)
            return;
        _generation++;
        IsOpen = false;
        Closed?.Invoke(accepted);
    }

    partial void OnLimitTextChanged(string value) => LimitError = ParseLimit(value, _spent).Error;

    /// <summary>
    /// The limit field: dollars with an optional "$", invariant digits ("15", "$15.00", "$1,000.50"), at most two decimals,
    /// above $0 and above what is already spent. Empty is no limit and no error (owner, 2026-12-10: the limit is optional).
    /// </summary>
    public static (decimal? Limit, string? Error) ParseLimit(string? text, decimal spent)
    {
        var trimmed = (text ?? string.Empty).Trim();
        if (trimmed.Length == 0)
            return (null, null);
        var digits = trimmed.StartsWith('$') ? trimmed[1..].TrimStart() : trimmed;
        // Review F-01: a comma only as a strict thousands group ("1,000.50"); "15,50" or "1,5" is not read as 1550 or 15.
        var negative = digits.StartsWith('-');
        if (!AmountShape().IsMatch(negative ? digits[1..] : digits)
            || !decimal.TryParse(digits.Replace(",", string.Empty, StringComparison.Ordinal), NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out var amount))
            return (null, AutonomyText.LimitNotAnAmount);
        if (amount <= 0)
            return (null, AutonomyText.LimitNotPositive);
        if (amount <= spent)
            return (null, AutonomyText.LimitNotAboveSpent(ShellText.Usd(spent)));
        return (amount, null);
    }

    [GeneratedRegex(@"^(\d{1,3}(,\d{3})+|\d+)(\.\d{1,2})?$", RegexOptions.CultureInvariant)]
    private static partial Regex AmountShape();
}
