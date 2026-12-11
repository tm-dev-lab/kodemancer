using Kodemancer.Presentation.Settings;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Kodemancer.App.Views;

/// <summary>M3-15: theme (Dark, Light, the same as Windows) and reduced motion; the shell applies each at once.</summary>
public sealed partial class AppearanceCard : UserControl
{
    private bool _syncing;

    public AppearanceCard(SettingsViewModel viewModel)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        _syncing = true;
        DarkRadio.IsChecked = viewModel.Theme == ThemeChoice.Dark;
        LightRadio.IsChecked = viewModel.Theme == ThemeChoice.Light;
        SystemRadio.IsChecked = viewModel.Theme == ThemeChoice.System;
        _syncing = false;
    }

    public SettingsViewModel ViewModel { get; }

    private void OnThemeChecked(object sender, RoutedEventArgs e)
    {
        if (_syncing)
            return;
        ViewModel.Theme = ReferenceEquals(sender, LightRadio) ? ThemeChoice.Light
            : ReferenceEquals(sender, SystemRadio) ? ThemeChoice.System
            : ThemeChoice.Dark;
    }
}
