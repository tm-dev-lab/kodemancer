using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml.Controls;

namespace Kodemancer.App.Views;

/// <summary>In line and Ideas, bound to the Board host's rows (the words are the view model's).</summary>
public sealed partial class BoardListsView : UserControl
{
    public BoardListsView(BoardHostViewModel viewModel)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
    }

    public BoardHostViewModel ViewModel { get; }
}
