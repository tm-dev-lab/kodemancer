using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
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

    /// <summary>M3-14: a row's Open shows its plan in Conversation.</summary>
    private void OnOpenRow(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string specId } && specId.Length > 0)
            ViewModel.OpenRow(specId);
    }

    /// <summary>M3-14: an idea's "Plan this" turns it into a draft and plans it in Conversation.</summary>
    private void OnPlanIdea(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string specId } && specId.Length > 0)
            ViewModel.PlanIdeaRow(specId);
    }
}
