using System.ComponentModel;
using Kodemancer.App.Platform;
using Kodemancer.Presentation.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace Kodemancer.App.Views;

/// <summary>
/// M3-15: "Which AI does what" (Advanced): one row per tier (service, model from the catalog, effort, used for) and the
/// reviewer rule. Every change saves itself; the tick beside the row (or the reviewer title) confirms it.
/// </summary>
public sealed partial class ModelsPage : UserControl
{
    private readonly MotionGate _motion;
    private readonly Action _back;
    private readonly Dictionary<UIElement, (TierRowViewModel Row, PropertyChangedEventHandler Handler)> _hooks = [];

    internal ModelsPage(TiersViewModel viewModel, MotionGate motion, Action back)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _motion = motion ?? throw new ArgumentNullException(nameof(motion));
        _back = back ?? throw new ArgumentNullException(nameof(back));
        InitializeComponent();
        Narrow.KeepWidth(TableScroller, TableContent, TableMinWidth); // M3-22f
        viewModel.PropertyChanged += OnViewModelChanged;
    }

    /// <summary>M3-22f: the tiers table at its narrowest: its fixed columns (110, 180, 120, 170, 20), 160 for the model and the gaps.</summary>
    private const double TableMinWidth = 110 + 180 + 160 + 120 + 170 + 20 + (5 * 12);

    public TiersViewModel ViewModel { get; }

    private void OnBackClick(object sender, RoutedEventArgs e) => _back();

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TiersViewModel.ReviewSaveCount))
            SettingsFeedback.Saved(ReviewTick, Announcer(ReviewTierBox), _motion);
    }

    private void OnRowPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (args.Element is not FrameworkElement element || SettingsFeedback.ItemOf(sender, args) is not TierRowViewModel row)
            return;
        element.DataContext = row;
        OnRowClearing(element);
        PropertyChangedEventHandler handler = (_, e) =>
        {
            if (e.PropertyName is nameof(TierRowViewModel.SaveCount) && element.FindName("RowTick") is UIElement tick)
                SettingsFeedback.Saved(tick, Announcer(element), _motion);
        };
        row.PropertyChanged += handler;
        _hooks[element] = (row, handler);
    }

    private void OnRowClearing(ItemsRepeater sender, ItemsRepeaterElementClearingEventArgs args) => OnRowClearing(args.Element);

    private void OnRowClearing(UIElement element)
    {
        if (_hooks.Remove(element, out var hook))
            hook.Row.PropertyChanged -= hook.Handler;
    }

    /// <summary>The suggestions as the person types: the catalog's models of the row's service that contain the text.</summary>
    private void OnModelTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput && RowOf(sender) is { } row)
            sender.ItemsSource = Suggestions(row, sender.Text);
    }

    /// <summary>On focus the box offers every model of the service (the person may still type another name).</summary>
    private void OnModelGotFocus(object sender, RoutedEventArgs e)
    {
        if (sender is AutoSuggestBox box && RowOf(box) is { } row)
            box.ItemsSource = Suggestions(row, string.Empty);
    }

    private void OnModelSubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        if (RowOf(sender) is { } row)
            Commit(row, args.ChosenSuggestion as string ?? args.QueryText);
    }

    private void OnModelLostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is AutoSuggestBox box && RowOf(box) is { } row)
            Commit(row, box.Text);
    }

    /// <summary>The row a box in the table belongs to (its DataContext, set when the row was prepared).</summary>
    private TierRowViewModel? RowOf(FrameworkElement element) =>
        element.DataContext is TierRowViewModel row && ViewModel.Rows.Contains(row) ? row : null;

    private static List<string> Suggestions(TierRowViewModel row, string text) =>
        [.. row.ModelOptions.Where(m => text.Length == 0 || m.Contains(text.Trim(), StringComparison.OrdinalIgnoreCase)).Take(50)];

    /// <summary>Saves the typed or picked model when it changed (the row checks it and shows an empty one inline).</summary>
    private static void Commit(TierRowViewModel row, string text)
    {
        if (!string.Equals(text, row.Model, StringComparison.Ordinal))
            row.Model = text;
    }

    /// <summary>"Saved" is heard from the control the person just changed (it has focus), else from <paramref name="fallback"/>.</summary>
    private UIElement Announcer(UIElement fallback) =>
        XamlRoot is { } root && FocusManager.GetFocusedElement(root) is UIElement focused ? focused : fallback;
}
