using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Kodemancer.App.Views;

/// <summary>M3-28 (gap1/CloseRunning), hosted in the window's overlay: Esc and Keep working keep the run.</summary>
public sealed partial class CloseRunningDialog : UserControl
{
    public CloseRunningDialog(CloseRunningViewModel viewModel)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
    }

    public CloseRunningViewModel ViewModel { get; }

    /// <summary>Keep working holds the default focus (the owner's answer): closing is never one Enter away.</summary>
    public void FocusPrimary() => KeepButton.Focus(FocusState.Programmatic);

    /// <summary>The inset shown after "Close when safe" (its motion) and its heading (the live region read once).</summary>
    public UIElement FinishingPart => FinishingPanel;

    public FrameworkElement FinishingHeading => FinishingTitle;
}
