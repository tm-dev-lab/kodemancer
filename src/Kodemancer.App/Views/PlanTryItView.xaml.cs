using System.ComponentModel;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml.Controls;

namespace Kodemancer.App.Views;

/// <summary>M3-22i: the plan's "How to try it" row; the planner's sentence is drawn as inline runs (code in mono). No rule lives here.</summary>
public sealed partial class PlanTryItView : UserControl
{
    internal PlanTryItView(ConversationViewModel viewModel)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        Loaded += (_, _) =>
        {
            ViewModel.PropertyChanged -= OnViewModelChanged;
            ViewModel.PropertyChanged += OnViewModelChanged;
            Fill();
        };
        Unloaded += (_, _) => ViewModel.PropertyChanged -= OnViewModelChanged;
    }

    public ConversationViewModel ViewModel { get; }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ConversationViewModel.Pane))
            Fill();
    }

    private void Fill() => Inlines.Fill(SummaryText, ViewModel.Pane?.TryIt?.Parts ?? []);
}
