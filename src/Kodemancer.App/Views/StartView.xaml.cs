using System.ComponentModel;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Kodemancer.App.Views;

/// <summary>The start screen (S1-S3). The view model holds every rule; this only routes the row buttons.</summary>
public sealed partial class StartView : UserControl
{
    public StartView(StartViewModel viewModel)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        // Inline text (named Runs) is set here, not with x:Bind on Run (M3-05).
        NotGitSuffixRun.Text = ShellText.NotGitSuffix;
        StepOpenBeforeRun.Text = ShellText.StepOpenBodyBefore;
        StepOpenCodeRun.Text = ShellText.StepOpenBodyCode;
        StepOpenAfterRun.Text = ShellText.StepOpenBodyAfter;
        ShowFailurePath();
        Loaded += (_, _) =>
        {
            ViewModel.PropertyChanged -= OnViewModelChanged;
            ViewModel.PropertyChanged += OnViewModelChanged;
            ShowFailurePath();
        };
        Unloaded += (_, _) => ViewModel.PropertyChanged -= OnViewModelChanged;
    }

    public StartViewModel ViewModel { get; }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(StartViewModel.Failure) or null or "")
            ShowFailurePath();
    }

    private void ShowFailurePath() => NotGitPathRun.Text = ViewModel.Failure?.Path ?? string.Empty;

    /// <summary>Where keyboard focus starts: the primary action of what is shown.</summary>
    public void FocusPrimary()
    {
        var target = ViewModel.Failure is { IsNotGit: true } ? ChooseAnotherButton : OpenButton;
        target.Focus(FocusState.Programmatic);
    }

    private void OnRecentClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: RecentProjectRow row })
            ViewModel.OpenRecentCommand.Execute(row);
    }

    private void OnRemoveClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: RecentProjectRow row })
            ViewModel.RemoveRecentCommand.Execute(row);
    }
}
