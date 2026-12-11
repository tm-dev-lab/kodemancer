using Kodemancer.App.Platform;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Kodemancer.App.Views;

/// <summary>
/// M3-10: the Needs you page. A row's click (or Enter) shows its panel beside the list; "Answer" on a planner's questions opens
/// the plan in Conversation. The page appears with the S10 page change (the shell's); the panel's own motion is WaitPanelView's.
/// </summary>
public sealed partial class NeedsYouView : UserControl
{
    private readonly WaitPanelView _panel;

    internal NeedsYouView(NeedsYouViewModel viewModel, MotionGate motion)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        ArgumentNullException.ThrowIfNull(motion);
        InitializeComponent();
        _panel = new WaitPanelView(viewModel.Page, motion, onPage: true);
        PanelHost.Children.Add(_panel);
    }

    public NeedsYouViewModel ViewModel { get; }

    /// <summary>Where the keyboard starts on the page: the panel's primary, else the list.</summary>
    internal void FocusInitial()
    {
        if (_panel.Primary is { } primary && primary.Focus(FocusState.Programmatic))
            return;
        RowList.Focus(FocusState.Programmatic);
    }

    private void OnRowClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is WaitRowViewModel row)
            ViewModel.SelectCommand.Execute(row.Key);
    }

    private void OnAnswerQuestions(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string specId })
            ViewModel.AnswerQuestionsCommand.Execute(specId);
    }
}
