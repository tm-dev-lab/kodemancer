using System.ComponentModel;
using Kodemancer.App.Platform;
using Kodemancer.Presentation.Fix;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Kodemancer.App.Views;

/// <summary>
/// M3-33 (gap3/HeldPlanFix 3): Plan the fix on the Conversation page. Thin: the words and rules are <see cref="FixViewModel"/>'s.
/// Here: the proposal Appears, the announcement is read once (LiveAnnouncer: only a real change), the reply box's focus and
/// Enter, and M3-24's consent layer.
/// </summary>
public sealed partial class FixView : UserControl
{
    private readonly MotionGate _motion;
    private readonly AutonomyConsentDialog _consent;
    private readonly LiveAnnouncer _live = new();
    private int _consentGeneration;

    internal FixView(FixViewModel viewModel, MotionGate motion)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _motion = motion ?? throw new ArgumentNullException(nameof(motion));
        InitializeComponent();
        _consent = new AutonomyConsentDialog(viewModel.Consent);
        DialogHost.Content = _consent;
        Loaded += (_, _) => Subscribe(true);
        Unloaded += (_, _) => Subscribe(false);
    }

    public FixViewModel ViewModel { get; }

    /// <summary>Where keyboard focus starts: Approve fix while a proposal waits, else Plan the fix again or Settings after a problem.</summary>
    public void FocusPrimary()
    {
        Control? target = ViewModel.State switch
        {
            FixState.Proposed => ApproveButton,
            FixState.Thinking => StopButton,
            FixState.Problem when ViewModel.NeedsService => SettingsButton,
            FixState.Problem => TryAgainButton,
            _ => null,
        };
        if (target?.Visibility == Visibility.Visible)
            target.Focus(FocusState.Programmatic);
    }

    private void Subscribe(bool on)
    {
        ViewModel.PropertyChanged -= OnViewModelChanged;
        ViewModel.ReplyRequested -= OnReplyRequested;
        ViewModel.Consent.PropertyChanged -= OnConsentChanged;
        if (!on)
            return;
        ViewModel.PropertyChanged += OnViewModelChanged;
        ViewModel.ReplyRequested += OnReplyRequested;
        ViewModel.Consent.PropertyChanged += OnConsentChanged;
        ShowConsent(ViewModel.Consent.IsOpen);
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(FixViewModel.Announcement):
                _live.Announce(ViewModel.State == FixState.Proposed ? PaneTitle : MessageText, ViewModel.Announcement);
                break;
            case nameof(FixViewModel.State) when ViewModel.State == FixState.Proposed && _motion.Animates:
                Motion.Appear(PaneContent, MotionMoment.PlannerMessage, _motion.Reduced);
                Motion.Appear(ExplanationCard, MotionMoment.PlannerMessage, _motion.Reduced);
                break;
        }
    }

    private void OnReplyRequested() => ReplyBox.Focus(FocusState.Programmatic);

    /// <summary>Enter sends the change (the box is one line).</summary>
    private void OnReplyKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter)
            return;
        e.Handled = true;
        if (ViewModel.SendCommand.CanExecute(null))
            ViewModel.SendCommand.Execute(null);
    }

    private void OnConsentChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AutonomyConsentViewModel.IsOpen))
            ShowConsent(ViewModel.Consent.IsOpen);
    }

    /// <summary>The consent dialog's modal layer, as on the plan's Conversation (M3-24): focus back on the switch once it closes.</summary>
    private void ShowConsent(bool open)
    {
        var generation = ++_consentGeneration;
        if (open)
        {
            ConsentLayer.Visibility = Visibility.Visible;
            if (_motion.Animates)
                Motion.Appear(_consent, MotionMoment.DialogEnters, _motion.Reduced);
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, _consent.FocusInitial);
            return;
        }
        if (ConsentLayer.Visibility != Visibility.Visible)
            return;
        void Hide()
        {
            if (generation != _consentGeneration)
                return;
            ConsentLayer.Visibility = Visibility.Collapsed;
            AutonomousButton.Focus(FocusState.Programmatic);
        }
        if (_motion.Animates)
            Motion.Disappear(_consent, MotionMoment.DialogLeaves, _motion.Reduced, Hide);
        else
            Hide();
    }
}
