using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Kodemancer.App.Views;

/// <summary>M3-11: one command of the host-setup page; the page staggers <see cref="Done"/>'s Confirm across the rows.</summary>
public sealed partial class SetupCommandRowView : UserControl
{
    internal SetupCommandRowView(SetupCommandRow viewModel)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
    }

    public SetupCommandRow ViewModel { get; }

    /// <summary>The Done tick, faded in by the page as the check passes.</summary>
    internal UIElement Done => DoneMark;
}
