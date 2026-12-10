using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Kodemancer.App.Views;

/// <summary>Settings: the reduced-motion switch (saved as a preference; the window replays motion from the catalog).</summary>
public sealed partial class SettingsView : UserControl
{
    private readonly ShellViewModel _viewModel;

    public SettingsView(ShellViewModel viewModel)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        ReduceMotionSwitch.IsOn = viewModel.Preferences.ReducedMotion;
    }

    private void OnReduceMotionToggled(object sender, RoutedEventArgs e)
    {
        if (ReduceMotionSwitch.IsOn == _viewModel.Preferences.ReducedMotion)
            return;
        var saved = _viewModel.SetReducedMotion(ReduceMotionSwitch.IsOn);
        if (!saved.IsSuccess)
            CrashLog.Write("preferences", new IOException(saved.Error.ToString())); // kept for this run, not saved
    }
}
