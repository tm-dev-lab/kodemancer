using System.ComponentModel;
using Kodemancer.App.Views;
using Kodemancer.Presentation.Fix;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;

namespace Kodemancer.App;

/// <summary>
/// M3-33: Plan the fix lives on the Conversation page (gap3/HeldPlanFix 3): while the fix conversation is open, the page shows
/// <see cref="FixView"/> instead of the plan's conversation, and Conversation stays the selected navigation item.
/// </summary>
public sealed partial class ShellWindow
{
    private FixView? _fix;
    private bool _fixShown;

    private void AddFixPage()
    {
        _fix = new FixView(ViewModel.FixPlan, _motion);
        ViewModel.FixPlan.PropertyChanged += OnFixChanged;
    }

    /// <summary>The view a page shows: the fix conversation on Conversation while it is open.</summary>
    private FrameworkElement ViewFor(ShellPage page) =>
        page == ShellPage.Conversation && ViewModel.FixPlan.IsOpen && _fix is not null ? _fix : _pages[page];

    private void OnFixChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not nameof(FixViewModel.State) || ViewModel.FixPlan.IsOpen == _fixShown)
            return;
        _fixShown = ViewModel.FixPlan.IsOpen;
        if (ViewModel.Page == ShellPage.Conversation)
            ShowPage(ShellPage.Conversation, animate: true);
    }

    private void FocusConversation()
    {
        if (ViewModel.FixPlan.IsOpen && _fix is not null)
            _fix.FocusPrimary();
        else
            _conversation.FocusPrimary();
    }
}
