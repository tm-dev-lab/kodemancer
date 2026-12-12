using System.Collections.ObjectModel;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Kodemancer.App.Views;

/// <summary>M3-22j (gap5/BoardWhoIsWorkingFlyout): the flyout's content; the card fills it when it opens and on every change while open.</summary>
public sealed partial class WorkingFlyout : UserControl
{
    private readonly ObservableCollection<EarlierStep> _earlier = [];
    private readonly ObservableCollection<WorkingRow> _rows = [];

    public WorkingFlyout()
    {
        InitializeComponent();
        Earlier.ItemsSource = _earlier;
        Rows.ItemsSource = _rows;
    }

    /// <summary>Closes the flyout (the × button); Esc and a click outside close it on their own.</summary>
    internal Action? Close { get; set; }

    /// <summary>"Open the log" (the card asks the Board, which opens the folder or says no log was written yet).</summary>
    internal Action? OpenLog { get; set; }

    /// <summary>Shows who is working; only the items whose words changed are replaced (a tick redraws the Try row alone, so Narrator keeps its place).</summary>
    internal void Show(WorkingBlock block, bool logMissing)
    {
        ArgumentNullException.ThrowIfNull(block);
        Title.Text = block.FlyoutTitle;
        TaskLine.Text = block.Task;
        StepText.Text = block.Step;
        StepFor.Text = block.StepForTail ?? string.Empty;
        AutomationProperties.SetName(StepLine, block.StepName);
        Update(_earlier, block.Earlier);
        Earlier.Visibility = block.HasEarlier ? Visibility.Visible : Visibility.Collapsed;
        Update(_rows, block.Rows);
        NoLog.Visibility = logMissing ? Visibility.Visible : Visibility.Collapsed;
    }

    private static void Update<T>(ObservableCollection<T> shown, IReadOnlyList<T> next)
    {
        if (shown.Count != next.Count)
        {
            shown.Clear();
            foreach (var item in next)
                shown.Add(item);
            return;
        }
        for (var i = 0; i < next.Count; i++)
        {
            if (!EqualityComparer<T>.Default.Equals(shown[i], next[i]))
                shown[i] = next[i];
        }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close?.Invoke();

    private void OnOpenLog(object sender, RoutedEventArgs e) => OpenLog?.Invoke();
}
