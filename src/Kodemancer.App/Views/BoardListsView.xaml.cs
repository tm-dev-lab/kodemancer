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
        ViewModel.PropertyChanged += OnViewModelChanged;
        Place();
    }

    private void OnViewModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(BoardHostViewModel.ListsSideBySide) or null)
            Place();
    }

    /// <summary>M3-22d (gap4/BoardStopped): both lists empty share one row; otherwise Ideas goes under In line.</summary>
    private void Place()
    {
        var side = ViewModel.ListsSideBySide;
        SecondColumn.Width = side ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        Lists.ColumnSpacing = side ? 20 : 0;
        Lists.RowSpacing = side ? 0 : 20;
        Grid.SetRow(IdeasPart, side ? 0 : 1);
        Grid.SetColumn(IdeasPart, side ? 1 : 0);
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
