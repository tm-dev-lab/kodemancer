using System.ComponentModel;
using Kodemancer.App.Platform;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;

namespace Kodemancer.App.Views;

/// <summary>The Board page host: the shell states (M3-05) and the read-only lane, In line and Ideas (M3-06).</summary>
public sealed partial class BoardView : UserControl
{
    internal BoardView(BoardHostViewModel viewModel, MotionGate motion)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        FillColumns(NewProjectColumns);
        FillColumns(SkeletonColumns);
        LaneHost.Children.Add(new LaneView(viewModel, motion));
        ListsHost.Children.Add(new BoardListsView(viewModel));
        // Inline text (named Runs) is set here, not with x:Bind on Run (M3-05).
        ReadingRun.Text = ShellText.Reading;
        ReadingRestRun.Text = ShellText.ReadingRest;
        NewProjectLeadRun.Text = ShellText.NewProjectLead;
        NewProjectSpaceRun.Text = " ";
        NewProjectHasNoRun.Text = ShellText.NewProjectHasNo;
        NewProjectRestRun.Text = ShellText.NewProjectRest;
        ShowProjectName();
        Loaded += (_, _) =>
        {
            ViewModel.PropertyChanged -= OnViewModelChanged;
            ViewModel.PropertyChanged += OnViewModelChanged;
            ShowProjectName();
        };
        Unloaded += (_, _) => ViewModel.PropertyChanged -= OnViewModelChanged;
    }

    public BoardHostViewModel ViewModel { get; }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(BoardHostViewModel.ProjectName) or null or "")
            ShowProjectName();
    }

    private void ShowProjectName() => ProjectNameRun.Text = ViewModel.ProjectName;

    /// <summary>Where keyboard focus starts on this page.</summary>
    public void FocusPrimary()
    {
        if (ViewModel.State == BoardHostState.NewProject)
            NewFeatureButton.Focus(FocusState.Programmatic);
    }

    /// <summary>The seven columns of the lane (frames 2, 5 and 6): a header over a rule, an empty slot under each.</summary>
    private void FillColumns(Grid grid)
    {
        var slot = (Style)Resources["SlotStyle"];
        var header = (Style)Resources["ColumnHeaderStyle"];
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowSpacing = 10;
        var rule = new Border { Style = (Style)Resources["ColumnRuleStyle"] };
        Grid.SetColumnSpan(rule, ShellText.Columns.Count);
        grid.Children.Add(rule);
        for (var i = 0; i < ShellText.Columns.Count; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var top = new TextBlock { Style = header, Text = ShellText.Columns[i], Margin = new Thickness(2, 0, 0, 8) };
            var body = new Rectangle { Style = slot, StrokeDashArray = [4, 3] };
            Grid.SetColumn(top, i);
            Grid.SetColumn(body, i);
            Grid.SetRow(body, 1);
            grid.Children.Add(top);
            grid.Children.Add(body);
        }
    }
}
