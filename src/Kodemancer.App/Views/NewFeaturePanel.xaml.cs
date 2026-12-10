using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Kodemancer.App.Views;

/// <summary>M3-14: the New feature flyout's content (gap2/NewFeature). Ctrl+Enter starts planning.</summary>
public sealed partial class NewFeaturePanel : UserControl
{
    public NewFeaturePanel(NewFeatureViewModel viewModel)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        var start = new KeyboardAccelerator { Key = VirtualKey.Enter, Modifiers = VirtualKeyModifiers.Control };
        start.Invoked += (_, args) =>
        {
            args.Handled = true;
            if (ViewModel.StartPlanningCommand.CanExecute(null))
                ViewModel.StartPlanningCommand.Execute(null);
        };
        KeyboardAccelerators.Add(start);
        KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
    }

    public NewFeatureViewModel ViewModel { get; }

    /// <summary>The flyout opened: the question's box takes the focus.</summary>
    public void FocusInitial() => RequestBox.Focus(FocusState.Programmatic);
}
