using System.ComponentModel;
using Kodemancer.App.Platform;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Kodemancer.App.Views;

/// <summary>
/// M3-14: the Conversation page. Thin: the words and rules are the view model's. Here: the motion (planner messages Appear,
/// answered options resolve with Confirm, plan rows fill 40 ms apart; none in screenshot runs, MotionGate), the live
/// regions (raised only when the text really changed: an ObservableProperty raises only on a new value), the reply box's
/// focus and Enter, and M3-24's consent layer.
/// </summary>
public sealed partial class ConversationView : UserControl
{
    private readonly MotionGate _motion;
    private readonly AutonomyConsentDialog _consent;
    private int _consentGeneration;

    internal ConversationView(ConversationViewModel viewModel, MotionGate motion)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _motion = motion ?? throw new ArgumentNullException(nameof(motion));
        InitializeComponent();
        _consent = new AutonomyConsentDialog(viewModel.Consent);
        DialogHost.Content = _consent;
        TryItHost.Child = new PlanTryItView(viewModel); // M3-22i
        Loaded += (_, _) => Subscribe(true);
        Unloaded += (_, _) => Subscribe(false);
    }

    public ConversationViewModel ViewModel { get; }

    private void Subscribe(bool on)
    {
        ViewModel.PropertyChanged -= OnViewModelChanged;
        ViewModel.RowsChanged -= OnRowsChanged;
        ViewModel.ReplyRequested -= OnReplyRequested;
        ViewModel.AnswersConfirmed -= OnAnswersConfirmed;
        ViewModel.Consent.PropertyChanged -= OnConsentChanged;
        if (!on)
            return;
        ViewModel.PropertyChanged += OnViewModelChanged;
        ViewModel.RowsChanged += OnRowsChanged;
        ViewModel.ReplyRequested += OnReplyRequested;
        ViewModel.AnswersConfirmed += OnAnswersConfirmed;
        ViewModel.Consent.PropertyChanged += OnConsentChanged;
        ShowConsent(ViewModel.Consent.IsOpen);
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ConversationViewModel.Intro) when ViewModel.Intro.Length > 0:
                Message(IntroText, IntroText);
                break;
            case nameof(ConversationViewModel.PlanLine) when ViewModel.PlanLine.Length > 0:
                Message(PlanLineText, PlanLineText);
                break;
            case nameof(ConversationViewModel.IsThinking) when ViewModel.IsThinking:
                Message(ThinkingCard, ThinkingText);
                break;
            case nameof(ConversationViewModel.ProblemsTitle) when ViewModel.ProblemsTitle.Length > 0:
                Message(ProblemsCard, ProblemsTitleText);
                break;
            case nameof(ConversationViewModel.Panel) when ViewModel.Panel is not null:
                Message(PanelCard, PanelTitle);
                break;
        }
    }

    /// <summary>A planner message Appears (180 ms, 6 px rise) and its live region is read once.</summary>
    private void Message(UIElement element, FrameworkElement live)
    {
        if (_motion.Animates)
            Motion.Appear(element, MotionMoment.PlannerMessage, _motion.Reduced);
        // The newest message is in view (after layout: its height is not known yet).
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
            () => ConversationScroller.ChangeView(null, ConversationScroller.ScrollableHeight, null, disableAnimation: !_motion.Animates || _motion.Reduced));
        // A TextBlock's peer may not exist yet (no client walked the tree): create it so the first change is announced too.
        var peer = FrameworkElementAutomationPeer.FromElement(live) ?? FrameworkElementAutomationPeer.CreatePeerForElement(live);
        peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    /// <summary>The plan's rows fill, each 40 ms after the one above (after layout: the containers exist then).</summary>
    private void OnRowsChanged()
    {
        if (!_motion.Animates)
            return;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            var count = ViewModel.Pane?.Tasks.Count ?? 0;
            for (var i = 0; i < count; i++)
            {
                if (TasksList.ContainerFromIndex(i) is UIElement row)
                    Motion.Staggered(row, MotionMoment.PlanRowFills, i, _motion.Reduced);
            }
            if (ViewModel.Pane?.HasTryIt == true) // M3-22i: "How to try it" Appears 40 ms after the last task row
                Motion.Staggered(TryItHost, MotionMoment.PlanRowFills, count, _motion.Reduced);
        });
    }

    /// <summary>The questions just answered: each chosen option resolves with Confirm, 40 ms apart.</summary>
    private void OnAnswersConfirmed(IReadOnlyList<string> questionIds)
    {
        if (!_motion.Animates || questionIds.Count == 0)
            return;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            var index = 0;
            foreach (var layer in ChosenLayers(QuestionsList).Where(l => l.DataContext is OptionViewModel o && questionIds.Any(id => o.Group.EndsWith("-" + id, StringComparison.Ordinal))))
                Motion.Staggered(layer, MotionMoment.AnswerResolves, index++, _motion.Reduced);
        });
    }

    /// <summary>The chosen option's brand layer (Tag "chosen") of each question, in reading order.</summary>
    private static IEnumerable<FrameworkElement> ChosenLayers(DependencyObject parent)
    {
        var count = VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is FrameworkElement { Tag: "chosen", Visibility: Visibility.Visible } layer)
            {
                yield return layer;
                continue;
            }
            foreach (var nested in ChosenLayers(child))
                yield return nested;
        }
    }

    /// <summary>An option was picked: the view model records it (IsChecked is bound one way; the radio group clears the rest).</summary>
    private void OnOptionChecked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { DataContext: OptionViewModel { IsOpen: true } option })
            option.IsChosen = true;
    }

    /// <summary>M3-22d: "Other: write your own answer" is picked; its box opens under it and takes the focus.</summary>
    private void OnOtherChecked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { DataContext: QuestionViewModel { IsOpen: true } question })
            question.OwnChosen = true;
    }

    /// <summary>The own-answer box takes the focus when it opens (it is collapsed until Other is picked).</summary>
    private void OnOwnBoxLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox box)
        {
            box.RegisterPropertyChangedCallback(VisibilityProperty, (_, _) =>
            {
                if (box.Visibility == Visibility.Visible) // after the layout that shows it
                    DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => box.Focus(FocusState.Programmatic));
            });
        }
    }

    private void OnReplyRequested() => ReplyBox.Focus(FocusState.Programmatic);

    /// <summary>Enter sends the reply (the box is one line).</summary>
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

    /// <summary>The consent dialog's modal layer: S10's enter and exit, the focus back on the switch once it closes.</summary>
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
                return; // opened again meanwhile
            ConsentLayer.Visibility = Visibility.Collapsed;
            AutonomousButton.Focus(FocusState.Programmatic);
        }
        if (_motion.Animates)
            Motion.Disappear(_consent, MotionMoment.DialogLeaves, _motion.Reduced, Hide);
        else
            Hide();
    }

    /// <summary>Where keyboard focus starts on this page: the one primary of what is shown.</summary>
    public void FocusPrimary()
    {
        Control? target = ViewModel.State switch
        {
            ConversationState.Empty => EmptyNewFeatureButton,
            ConversationState.Unreadable => OpenFolderButton,
            ConversationState.Content when ViewModel.Panel is { Action: not PanelAction.None } && ViewModel.PanelIsPrimary => PanelActionButton,
            ConversationState.Content when ViewModel.AwaitsAnswers => SendAnswersButton,
            ConversationState.Content when ViewModel.CanApprove => ApproveButton,
            ConversationState.Content when ViewModel.IsThinking => StopButton,
            ConversationState.Content when ViewModel.IsApproved => OpenBoardButton,
            ConversationState.Content when ViewModel.CanReply => ReplyBox,
            _ => null,
        };
        target?.Focus(FocusState.Programmatic);
    }
}
