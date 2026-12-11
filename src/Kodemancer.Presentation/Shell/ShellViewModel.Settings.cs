using Kodemancer.Core.Models;
using Kodemancer.Hosting;
using Kodemancer.Presentation.Settings;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// M3-15: the Settings page behind the shell's navigation. It opens (and rereads disk and Credential Manager off the UI thread)
/// each time the page is shown; its project-scope consent dialog is a modal like the Board's; a saved spending limit reloads
/// the Board's feed so the lane's limit and "Raise the limit" follow at once; the theme is applied and saved for the next start.
/// </summary>
public sealed partial class ShellViewModel
{
    private SettingsViewModel? _settings;

    /// <summary>The Settings page's view model (created on first use).</summary>
    public SettingsViewModel Settings => _settings ??= CreateSettings();

    private bool SettingsConsentOpen => _settings?.Consent.IsOpen == true;

    private string SettingsScene => _settings?.SceneWord ?? "settings:loading";

    /// <summary>The theme (Settings › Appearance): applied now, saved for the next start; a failed save returns the coded error.</summary>
    public Result<bool, PresentationError> SetTheme(ThemeChoice theme)
    {
        Preferences = Preferences with { Theme = theme };
        _saved = _saved with { Theme = theme };
        return _saved.Save(_services.DataDir);
    }

    private SettingsViewModel CreateSettings()
    {
        var consent = new AutonomyConsentViewModel(_services.Processes, _services.Time);
        var settings = new SettingsViewModel(new SettingsDeps(_services.Settings, _services.Dispatcher, _services.Launcher, _services.Time,
            _services.DataDir, consent, new AppearanceHooks(() => Preferences, SetTheme, SetReducedMotion)));
        settings.Changed += () => OnPropertyChanged(nameof(SceneState));
        consent.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AutonomyConsentViewModel.IsOpen))
            {
                OnPropertyChanged(nameof(IsModalOpen));
                OnPropertyChanged(nameof(SceneState));
            }
        };
        settings.ProjectSettingsSaved += () =>
        {
            if (_feed is { } feed)
                _ = Task.Run(feed.Reload);
        };
        return settings;
    }

    partial void OnPageChanged(ShellPage oldValue, ShellPage newValue)
    {
        if (oldValue == ShellPage.Settings && _settings is { } leaving)
        {
            leaving.Consent.Cancel(); // the dialog belongs to the page; leaving closes it unanswered
            leaving.Leave(); // review F-02: a key typed and not saved does not stay in its box
        }
        if (newValue == ShellPage.Settings)
            _ = Settings.OpenAsync(Project);
        Review.IsShown = newValue == ShellPage.Review; // M3-12: the Proof moment plays only for a task being watched
        SeeFinishPage(newValue); // M3-13: the same for the delivery
    }

    /// <summary>The project's "For each feature" limit from Settings, read by the feed on each reload (null: no limit).</summary>
    private Func<decimal?> SettingsCap(string root)
    {
        var host = _services.Settings.Host;
        return () => ProjectSettingsStore.Load(host, root).TryGetValue(out var loaded) ? loaded.Settings.FeatureLimitUsd : null;
    }
}
