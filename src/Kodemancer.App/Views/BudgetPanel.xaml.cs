using System.ComponentModel;
using Kodemancer.App.Platform;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Kodemancer.App.Views;

/// <summary>
/// M3-10: the spending-limit escalation with M3-24's raise in place. Enter in the field is the primary; the bar follows its
/// track's width; a raise that went through resolves with Confirm and is announced once. No rule lives here.
/// </summary>
public sealed partial class BudgetPanel : UserControl
{
    private readonly MotionGate _motion;

    internal BudgetPanel(BudgetPanelViewModel viewModel, MotionGate motion)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _motion = motion ?? throw new ArgumentNullException(nameof(motion));
        InitializeComponent();
        Track.SizeChanged += (_, _) => Fill.Width = Ui.BarWidth(ViewModel.Fraction, Track.ActualWidth);
        Loaded += (_, _) =>
        {
            ViewModel.PropertyChanged -= OnViewModelChanged;
            ViewModel.PropertyChanged += OnViewModelChanged;
        };
        Unloaded += (_, _) => ViewModel.PropertyChanged -= OnViewModelChanged;
    }

    public BudgetPanelViewModel ViewModel { get; }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(BudgetPanelViewModel.Fraction))
            Fill.Width = Ui.BarWidth(ViewModel.Fraction, Track.ActualWidth); // M3-09: the live spend moves the bar
        if (e.PropertyName is not nameof(BudgetPanelViewModel.Outcome) || ViewModel.Outcome is null)
            return;
        if (_motion.Animates)
            Motion.Appear(OutcomeLine, MotionMoment.NeedsYouResolves, _motion.Reduced);
        var peer = FrameworkElementAutomationPeer.FromElement(OutcomeText) ?? FrameworkElementAutomationPeer.CreatePeerForElement(OutcomeText);
        peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void OnLimitKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter)
            return;
        e.Handled = true;
        if (ViewModel.Raise.RaiseCommand.CanExecute(null))
            ViewModel.Raise.RaiseCommand.Execute(null);
    }
}
