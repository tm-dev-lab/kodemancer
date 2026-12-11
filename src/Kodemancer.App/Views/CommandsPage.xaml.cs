using Kodemancer.Presentation.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Kodemancer.App.Views;

/// <summary>
/// M3-15: "Commands" (Advanced): what runs without asking and what is never allowed, for the open project. Adding and
/// removing save at once to the project's commands file; a refused entry says why inline and is not saved.
/// </summary>
public sealed partial class CommandsPage : UserControl
{
    private readonly Action _back;
    private readonly Action _openFile;

    public CommandsPage(CommandsViewModel viewModel, Action back, Action openFile)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _back = back ?? throw new ArgumentNullException(nameof(back));
        _openFile = openFile ?? throw new ArgumentNullException(nameof(openFile));
        InitializeComponent();
    }

    public CommandsViewModel ViewModel { get; }

    private void OnBackClick(object sender, RoutedEventArgs e) => _back();

    private void OnOpenFileClick(object sender, RoutedEventArgs e) => _openFile();

    private void OnTabChecked(object sender, RoutedEventArgs e) => ViewModel.ShowDenied = ReferenceEquals(sender, DeniedTab);

    /// <summary>Gives each row its item, so its Remove button knows which command it removes.</summary>
    private void OnRowPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (ReferenceEquals(sender, CommandRows) && args.Element is FrameworkElement element)
            element.DataContext = SettingsFeedback.ItemOf(sender, args);
    }

    private void OnRemoveClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: CommandRow row })
            ViewModel.RemoveCommand.Execute(row);
        EntryBox.Focus(FocusState.Programmatic);
    }

    private void OnEntryKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter)
            return;
        e.Handled = true;
        if (ViewModel.AddCommand.CanExecute(null))
            ViewModel.AddCommand.Execute(null);
    }
}
