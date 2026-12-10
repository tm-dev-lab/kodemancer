using System.ComponentModel;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Kodemancer.App.Views;

/// <summary>S3b, hosted in the window's overlay (a modal layer over the start screen; Esc and Cancel close it).</summary>
public sealed partial class CreateGitDialog : UserControl
{
    public CreateGitDialog(StartViewModel viewModel)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        // Inline text (named Runs) is set here, not with x:Bind on Run (M3-05).
        CreateGitInRun.Text = ShellText.CreateGitIn;
        CreateGitRunsRun.Text = ShellText.CreateGitRuns;
        NothingElseRun.Text = ShellText.CreateGitNothingElse;
        LaterRun.Text = ShellText.CreateGitLater;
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

    /// <summary>Focus starts on the primary action, as in a content dialog.</summary>
    public void FocusPrimary() => CreateButton.Focus(FocusState.Programmatic);

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(StartViewModel.Failure) or null or "")
            ShowFailurePath();
    }

    private void ShowFailurePath() => CreateGitPathRun.Text = ViewModel.Failure?.Path ?? string.Empty;
}
