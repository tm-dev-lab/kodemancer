using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kodemancer.Core.Binding;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Models;
using Kodemancer.Hosting;
using Kodemancer.Hosting.Delivery;
using Kodemancer.Presentation.Shell;

namespace Kodemancer.Presentation.Settings;

/// <summary>
/// M3-15: the project's part of Settings. How features run records or withdraws the project's Autonomous consent
/// (<see cref="AutonomyConsents"/>); Spending limits and Supervised save to <see cref="ProjectSettingsStore"/>, beside the
/// command list, never in the repository. Owner, 2026-12-10: both limits are empty ("No limit") until the person types one.
/// A limit is checked on every keystroke and saved when the field is left (or Enter); an invalid one is never saved.
/// </summary>
public sealed partial class SettingsViewModel
{
    private ProjectSettings _saved = ProjectSettings.Default;
    private string? _hash;
    private ThemeChoice _theme;
    private bool _reducedMotion;
    private bool _showing;

    /// <summary>The project has a recorded project-scope consent (every feature runs Autonomous unless its lane chose Guided).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGuided), nameof(CanEditSupervised), nameof(SupervisedNote))]
    public partial bool IsAutonomous { get; private set; }

    public bool IsGuided => !IsAutonomous;

    [ObservableProperty]
    public partial string? ModeError { get; private set; }

    [ObservableProperty]
    public partial string TaskLimitText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string FeatureLimitText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? TaskLimitError { get; private set; }

    [ObservableProperty]
    public partial string? FeatureLimitError { get; private set; }

    /// <summary>Counts saves of the task limit: each change plays the Confirm tick beside the field.</summary>
    [ObservableProperty]
    public partial int TaskSaveCount { get; private set; }

    [ObservableProperty]
    public partial int FeatureSaveCount { get; private set; }

    [ObservableProperty]
    public partial int SupervisedSaveCount { get; private set; }

    /// <summary>"The most a task has cost so far: $1.71"; empty without spend.</summary>
    [ObservableProperty]
    public partial string TaskHint { get; private set; } = string.Empty;

    /// <summary>"Export invoices as CSV: $4.87 so far"; empty without an active feature.</summary>
    [ObservableProperty]
    public partial string FeatureHint { get; private set; } = string.Empty;

    /// <summary>The project's settings file is damaged: limits and Supervised are shown off and nothing is saved over it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsLimitsNotice), nameof(LimitsNoticeTitle), nameof(LimitsNoticeBody))]
    public partial bool LimitsDamaged { get; private set; }

    /// <summary>M3-36 review F-01: the damaged file was copied aside and a limit could not be read back: no run starts until the limits are saved.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsLimitsNotice), nameof(LimitsNoticeTitle), nameof(LimitsNoticeBody))]
    public partial bool LimitsWasReset { get; private set; }

    public bool ShowsLimitsNotice => LimitsDamaged || LimitsWasReset;

    public string LimitsNoticeTitle => SettingsText.LimitsNoticeTitle(!LimitsDamaged && LimitsWasReset);

    public string LimitsNoticeBody => SettingsText.LimitsNoticeBody(!LimitsDamaged && LimitsWasReset);

    [ObservableProperty]
    public partial bool Supervised { get; set; }

    [ObservableProperty]
    public partial string? SupervisedError { get; private set; }

    public bool CanEditProject => HasProject && !LimitsDamaged;

    /// <summary>
    /// Review F-04: a covering consent comes first (the run follows it), so while the whole project runs Autonomous Supervised
    /// would change nothing; the toggle is off with the reason (<see cref="SupervisedNote"/>).
    /// </summary>
    public bool CanEditSupervised => CanEditProject && !IsAutonomous;

    /// <summary>Why Supervised cannot be changed now; null when it can.</summary>
    public string? SupervisedNote => CanEditProject && IsAutonomous ? SettingsText.SupervisedWhileAutonomous : null;

    public static IReadOnlyList<ThemeChoice> Themes { get; } = [ThemeChoice.Dark, ThemeChoice.Light, ThemeChoice.System];

    /// <summary>The theme (Dark by default, owner Q2); saved for the next start and applied at once by the shell.</summary>
    public ThemeChoice Theme
    {
        get => _theme;
        set
        {
            if (_theme == value)
                return;
            _theme = value;
            OnPropertyChanged();
            AppearanceError = _deps.Appearance.SetTheme(value).IsSuccess ? null : SettingsText.AppearanceNotSaved;
        }
    }

    public bool ReducedMotion
    {
        get => _reducedMotion;
        set
        {
            if (_reducedMotion == value)
                return;
            _reducedMotion = value;
            OnPropertyChanged();
            AppearanceError = _deps.Appearance.SetReducedMotion(value).IsSuccess ? null : SettingsText.AppearanceNotSaved;
        }
    }

    /// <summary>The choice applies to this run; the save failed (the text says it comes back as before next time).</summary>
    [ObservableProperty]
    public partial string? AppearanceError { get; private set; }

    private void Hints(ProjectView? project)
    {
        var lane = project?.Snapshot?.Active;
        var most = lane?.Cards.Select(c => c.Usd).DefaultIfEmpty(0m).Max() ?? 0m;
        TaskHint = most > 0m ? SettingsText.MostATaskCost(ShellText.Usd(most)) : string.Empty;
        FeatureHint = lane is null ? string.Empty : SettingsText.FeatureSoFar(lane.Title, ShellText.Usd(lane.Spend.Usd));
    }

    private void ShowProject(Result<LoadedProjectSettings, BindingError>? settings, AutonomyConsent? consent)
    {
        _showing = true;
        LimitsWasReset = settings is { } read && read.TryGetValue(out var lost) && lost.Settings.LimitsLost; // M3-36 review F-01
        IsAutonomous = consent is not null;
        ModeError = null;
        LimitsDamaged = settings is { IsSuccess: false };
        (_saved, _hash) = settings is { } s && s.TryGetValue(out var loaded) ? (loaded.Settings, loaded.Hash) : (ProjectSettings.Default, null);
        TaskLimitText = Amount(_saved.TaskLimitUsd);
        FeatureLimitText = Amount(_saved.FeatureLimitUsd);
        (TaskLimitError, FeatureLimitError, SupervisedError) = (null, null, null);
        Supervised = _saved.Supervised;
        OnPropertyChanged(nameof(CanEditProject));
        OnPropertyChanged(nameof(CanEditSupervised));
        OnPropertyChanged(nameof(SupervisedNote));
        _showing = false;
    }

    private static string Amount(decimal? usd) => usd is { } v ? ShellText.Usd(v) : string.Empty;

    partial void OnTaskLimitTextChanged(string value) => TaskLimitError = AutonomyConsentViewModel.ParseLimit(value, 0m).Error;

    partial void OnFeatureLimitTextChanged(string value) => FeatureLimitError = AutonomyConsentViewModel.ParseLimit(value, 0m).Error;

    partial void OnSupervisedChanged(bool value)
    {
        if (_showing || value == _saved.Supervised)
            return;
        if (Save(_saved with { Supervised = value }) is { } error)
        {
            SupervisedError = error;
            _showing = true;
            Supervised = _saved.Supervised;
            _showing = false;
            return;
        }
        SupervisedError = null;
        SupervisedSaveCount++;
    }

    /// <summary>The task limit field was left (or Enter): saves it when valid and changed. Empty is "No limit".</summary>
    [RelayCommand]
    public void CommitTaskLimit()
    {
        var (limit, error) = AutonomyConsentViewModel.ParseLimit(TaskLimitText, 0m);
        TaskLimitError = error;
        if (error is not null || (limit == _saved.TaskLimitUsd && !_saved.TaskLimitLost))
            return;
        TaskLimitError = Save(_saved with { TaskLimitUsd = limit, TaskLimitLost = false });
        if (TaskLimitError is null)
        {
            TaskLimitText = Amount(limit);
            TaskSaveCount++;
        }
    }

    /// <summary>The feature limit field was left (or Enter): saves it when valid and changed. Every feature's run uses it.</summary>
    [RelayCommand]
    public void CommitFeatureLimit()
    {
        var (limit, error) = AutonomyConsentViewModel.ParseLimit(FeatureLimitText, 0m);
        FeatureLimitError = error;
        if (error is not null || (limit == _saved.FeatureLimitUsd && !_saved.FeatureLimitLost))
            return;
        FeatureLimitError = Save(_saved with { FeatureLimitUsd = limit, FeatureLimitLost = false });
        if (FeatureLimitError is null)
        {
            FeatureLimitText = Amount(limit);
            FeatureSaveCount++;
        }
    }

    /// <summary>Saves <paramref name="next"/>; null when saved, else the plain reason (nothing written).</summary>
    private string? Save(ProjectSettings next)
    {
        if (ProjectRoot is not { } root || LimitsDamaged)
            return SettingsText.LimitsNeedProject;
        var saved = ProjectSettingsStore.Save(_deps.Services.Host, root, next, _hash);
        if (!saved.TryGetValue(out var hash))
            return saved.Error.Code == ProjectSettingsStore.Changed ? SettingsText.ChangedElsewhere : SettingsText.NotSavedConfig;
        (_saved, _hash) = (next, hash);
        LimitsWasReset = next.LimitsLost; // M3-36 review F-01: each lost limit saved (even "No limit" again) ends the line; the mode alone does not
        ProjectSettingsSaved?.Invoke();
        return null;
    }

    /// <summary>Guided for the whole project: withdraws the project's consent (features with their own yes keep it).</summary>
    [RelayCommand]
    private void ChooseGuided()
    {
        if (ProjectRoot is not { } root || !IsAutonomous)
            return;
        if (AutonomyConsents.Withdraw(new DeliveryPaths(root), ConsentScope.Project, null) is not null)
        {
            ModeError = SettingsText.ModeNotSaved;
            return;
        }
        ModeError = null;
        IsAutonomous = false;
        Changed?.Invoke();
    }

    /// <summary>Autonomous for the whole project: asks first (the consent dialog); the answer is recorded with who and when.</summary>
    [RelayCommand]
    private async Task ChooseAutonomous()
    {
        if (ProjectRoot is not { } root || ProjectName is not { } name || IsAutonomous)
            return;
        ModeError = null;
        var opening = Consent.OpenForProjectAsync(root, name);
        Changed?.Invoke();
        await opening.ConfigureAwait(true);
    }
}
