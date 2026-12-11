using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Kodemancer.App.Views;

/// <summary>
/// M3-09: the lane's spend details (tokens per model, unreadable lines). No rule lives here. M3-16 review: one instance shows
/// Show details under the spend figure, another the opened block in its own row under the lane's header (<paramref name="block"/>),
/// so the block never takes width from the progress row (a 1024 px window).
/// </summary>
public sealed partial class SpendDetailsView : UserControl
{
    internal SpendDetailsView(LaneViewModel viewModel, bool block)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        (block ? TogglePart : BlockPart).Visibility = Visibility.Collapsed;
    }

    public LaneViewModel ViewModel { get; }
}
