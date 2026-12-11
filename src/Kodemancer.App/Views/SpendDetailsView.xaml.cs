using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml.Controls;

namespace Kodemancer.App.Views;

/// <summary>M3-09: the lane's no-price lines and its spend details (tokens per model, unreadable lines). No rule lives here.</summary>
public sealed partial class SpendDetailsView : UserControl
{
    internal SpendDetailsView(LaneViewModel viewModel)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
    }

    public LaneViewModel ViewModel { get; }
}
