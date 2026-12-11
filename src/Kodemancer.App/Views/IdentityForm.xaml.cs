using System.ComponentModel;
using Kodemancer.App.Platform;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Kodemancer.App.Views;

/// <summary>M3-38: the name and email form (gap3/GitName). No rule lives here; the error and the problem are said once.</summary>
public sealed partial class IdentityForm : UserControl
{
    private readonly LiveAnnouncer _live = new();

    public IdentityForm(IdentityFormViewModel viewModel)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        Loaded += (_, _) =>
        {
            ViewModel.PropertyChanged -= OnViewModelChanged;
            ViewModel.PropertyChanged += OnViewModelChanged;
        };
        Unloaded += (_, _) => ViewModel.PropertyChanged -= OnViewModelChanged;
    }

    public IdentityFormViewModel ViewModel { get; }

    /// <summary>The first field takes the focus when the form opens.</summary>
    public void FocusFirst() => NameBox.Focus(FocusState.Programmatic);

    private void OnEmailKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter || !ViewModel.SaveCommand.CanExecute(null))
            return;
        e.Handled = true;
        ViewModel.SaveCommand.Execute(null);
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(IdentityFormViewModel.Announcement))
            return;
        var said = ViewModel.Announcement;
        if (said.Length == 0)
        {
            // Reset (the form opened again): every error line forgets what it last said, so the same error is announced again.
            foreach (var line in new FrameworkElement[] { ProblemText, NameErrorText, EmailErrorText })
                _live.Announce(line, string.Empty);
            return;
        }
        FrameworkElement target = said == ViewModel.Problem ? ProblemText : said == ViewModel.NameError ? NameErrorText : EmailErrorText;
        _live.Announce(target, said);
    }
}
