using System.ComponentModel;
using Kodemancer.App.Platform;
using Kodemancer.Presentation.Settings;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Kodemancer.App.Views;

/// <summary>
/// M3-15: the Settings page. Builds its cards and its two Advanced pages, hosts the project's consent dialog over the dimmed
/// page and plays the page's motion. No rule lives here: every decision is the view model's.
/// </summary>
public sealed partial class SettingsView : UserControl
{
    private readonly MotionGate _motion;
    private readonly AutonomyConsentDialog _consent;

    internal SettingsView(SettingsViewModel viewModel, MotionGate motion)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _motion = motion ?? throw new ArgumentNullException(nameof(motion));
        InitializeComponent();
        var services = new ServicesCard(viewModel, motion);
        ServicesHost.Content = services;
        viewModel.Left += services.ClearKeys; // review F-02
        LimitsHost.Content = new SpendingLimitsCard(viewModel, motion);
        AppearanceHost.Content = new AppearanceCard(viewModel);
        ModelsHost.Content = new ModelsPage(viewModel.Tiers, motion, viewModel.Back);
        CommandsHost.Content = new CommandsPage(viewModel.Commands, viewModel.Back, () => viewModel.OpenCommandsFolderCommand.Execute(null));
        _consent = new AutonomyConsentDialog(viewModel.Consent);
        ConsentHost.Content = _consent;
        viewModel.Consent.PropertyChanged += OnConsentChanged;
        viewModel.PropertyChanged += OnViewModelChanged;
        KeyDown += OnPageKeyDown;
    }

    public SettingsViewModel ViewModel { get; }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(SettingsViewModel.Subpage):
                var shown = ViewModel.Subpage switch
                {
                    SettingsSubpage.Models => ModelsHost,
                    SettingsSubpage.Commands => CommandsHost,
                    _ => null,
                };
                if (shown is not null)
                    SettingsFeedback.Play(shown, MotionMoment.PageNavigation, _motion);
                break;
            case nameof(SettingsViewModel.SupervisedSaveCount):
                SettingsFeedback.Saved(SupervisedTick, SupervisedSwitch, _motion);
                break;
            case nameof(SettingsViewModel.IsAutonomous):
                SyncMode();
                break;
        }
    }

    /// <summary>The radios show what is recorded: a click asks, and only a recorded answer changes the mode.</summary>
    private void SyncMode()
    {
        GuidedRadio.IsChecked = ViewModel.IsGuided;
        AutonomousRadio.IsChecked = ViewModel.IsAutonomous;
    }

    private void OnGuidedClick(object sender, RoutedEventArgs e)
    {
        ViewModel.ChooseGuidedCommand.Execute(null);
        SyncMode();
    }

    private void OnAutonomousClick(object sender, RoutedEventArgs e)
    {
        ViewModel.ChooseAutonomousCommand.Execute(null);
        SyncMode();
    }

    private void OnConsentChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not nameof(AutonomyConsentViewModel.IsOpen))
            return;
        if (ViewModel.Consent.IsOpen)
        {
            ConsentLayer.Visibility = Visibility.Visible;
            SettingsFeedback.Play(_consent, MotionMoment.DialogEnters, _motion);
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, _consent.FocusInitial);
            return;
        }
        if (_motion.Animates)
            Motion.Disappear(_consent, MotionMoment.DialogLeaves, _motion.Reduced, () => ConsentLayer.Visibility = Visibility.Collapsed);
        else
            ConsentLayer.Visibility = Visibility.Collapsed;
        SyncMode();
        AutonomousRadio.Focus(FocusState.Programmatic);
    }

    /// <summary>Esc on an Advanced page goes back to Settings (the dialog handles its own Esc).</summary>
    private void OnPageKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape || ViewModel.Consent.IsOpen || ViewModel.IsMain)
            return;
        e.Handled = true;
        ViewModel.Back();
    }

    /// <summary>The page's first stop for keyboard focus after navigation.</summary>
    public void FocusPrimary()
    {
        if (ViewModel.Consent.IsOpen)
            return;
        if (ViewModel.IsMain)
            GuidedRadio.Focus(FocusState.Programmatic);
    }
}
