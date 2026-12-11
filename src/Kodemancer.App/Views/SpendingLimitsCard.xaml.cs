using System.ComponentModel;
using Kodemancer.App.Platform;
using Kodemancer.Presentation.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Kodemancer.App.Views;

/// <summary>M3-15: the spending limit fields: saved when left or on Enter; the Confirm tick on each save.</summary>
public sealed partial class SpendingLimitsCard : UserControl
{
    private readonly MotionGate _motion;

    internal SpendingLimitsCard(SettingsViewModel viewModel, MotionGate motion)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _motion = motion ?? throw new ArgumentNullException(nameof(motion));
        InitializeComponent();
        viewModel.PropertyChanged += OnViewModelChanged;
    }

    public SettingsViewModel ViewModel { get; }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SettingsViewModel.TaskSaveCount))
            SettingsFeedback.Saved(TaskTick, TaskBox, _motion);
        else if (e.PropertyName is nameof(SettingsViewModel.FeatureSaveCount))
            SettingsFeedback.Saved(FeatureTick, FeatureBox, _motion);
    }

    private void OnTaskLostFocus(object sender, RoutedEventArgs e) => ViewModel.CommitTaskLimit();

    private void OnFeatureLostFocus(object sender, RoutedEventArgs e) => ViewModel.CommitFeatureLimit();

    private void OnTaskKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter)
            return;
        e.Handled = true;
        ViewModel.CommitTaskLimit();
    }

    private void OnFeatureKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter)
            return;
        e.Handled = true;
        ViewModel.CommitFeatureLimit();
    }
}
