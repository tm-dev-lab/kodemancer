using System.Collections.Specialized;
using System.ComponentModel;
using Kodemancer.App.Platform;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;

namespace Kodemancer.App.Views;

/// <summary>
/// The lane: one <see cref="CardView"/> per card view model, kept across reloads, placed in <see cref="LanePanel"/> by its
/// column. Motion (S10, premium bar 2) comes from <see cref="MotionCatalog"/>: a card that changes column slides through a
/// Composition implicit offset animation (or, reduced, cross-fades in place), a card that reaches Delivered confirms, and
/// the progress and spend figures cross-fade and are announced. No rule lives here: the moves come from
/// <see cref="LaneViewModel.Moved"/>, the really changed figures from <see cref="LaneViewModel.FiguresChanged"/>.
/// M3-24: the Guided | Autonomous switch binds the board's commands; the Board places the consent dialog under the
/// header band this view reports.
/// </summary>
public sealed partial class LaneView : UserControl
{
    private readonly MotionGate _motion;
    private readonly Dictionary<string, CardView> _cards = new(StringComparer.Ordinal);
    private readonly Rectangle[] _slots = new Rectangle[LanePanel.ColumnCount];

    internal LaneView(BoardHostViewModel viewModel, MotionGate motion)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _motion = motion ?? throw new ArgumentNullException(nameof(motion));
        StepMarkView.Gate ??= _motion; // M3-22h: the running line's mark reads it
        InitializeComponent();
        ColumnHeaders(HeaderColumns, rule: false);
        ColumnHeaders(NoFeatureColumns, rule: true);
        for (var i = 0; i < LanePanel.ColumnCount; i++)
        {
            _slots[i] = Slot();
            LanePanel.SetIsSlot(_slots[i], true);
            LanePanel.SetColumn(_slots[i], i);
            Cards.Children.Add(_slots[i]);
        }
        AddFinalPanel();
        SpendDetailsSlot.Children.Add(new SpendDetailsView(ViewModel.Lane, block: false)); // M3-09: Show details under the figure
        SpendBlockSlot.Children.Add(new SpendDetailsView(ViewModel.Lane, block: true)); // M3-16 review: the opened block, its own row
        SetUpNarrow(); // M3-22f
        Sync();
        ViewModel.Lane.Cards.CollectionChanged += OnCardsChanged;
        ViewModel.Lane.Moved += OnMoved;
        ViewModel.Lane.FiguresChanged += OnFiguresChanged;
    }

    public BoardHostViewModel ViewModel { get; }

    /// <summary>
    /// M3-22h (gap5/BoardFinalCheck): the final-check panel over Ideas to Reviewing (Delivered keeps its column); a card in those
    /// columns (a gap's fix) stacks under it. Its link comes after the cards in the Tab order.
    /// </summary>
    private void AddFinalPanel()
    {
        var panel = new FinalCheckPanel(ViewModel, _motion) { TabIndex = LanePanel.ColumnCount * 1000 };
        LanePanel.SetColumn(panel, 0);
        LanePanel.SetSpan(panel, LanePanel.ColumnCount - 1);
        panel.Visibility = ViewModel.HasFinalPanel ? Visibility.Visible : Visibility.Collapsed;
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(BoardHostViewModel.HasFinalPanel))
                return;
            panel.Visibility = ViewModel.HasFinalPanel ? Visibility.Visible : Visibility.Collapsed;
            UpdateSlots();
        };
        Cards.Children.Add(panel);
    }

    private void OnCardsChanged(object? sender, NotifyCollectionChangedEventArgs e) => Sync();

    /// <summary>Adds and removes card elements to match the view model; an element already there is kept (its move can animate).</summary>
    private void Sync()
    {
        var live = ViewModel.Lane.Cards.ToDictionary(c => c.Key, StringComparer.Ordinal);
        foreach (var gone in _cards.Keys.Where(k => !live.TryGetValue(k, out var vm) || !ReferenceEquals(vm, _cards[k].ViewModel)).ToList())
        {
            var view = _cards[gone];
            view.ViewModel.PropertyChanged -= OnCardChanged;
            view.Activated -= OnCardActivated;
            Cards.Children.Remove(view);
            _cards.Remove(gone);
        }
        foreach (var card in ViewModel.Lane.Cards)
        {
            if (_cards.ContainsKey(card.Key))
                continue;
            var view = new CardView(card) { Gate = _motion, OpenLog = ViewModel.OpenWorkingLog }; // M3-22j: the flyout's "Open the log"
            view.Activated += OnCardActivated;
            _cards[card.Key] = view;
            card.PropertyChanged += OnCardChanged;
            Place(view);
            Cards.Children.Add(view);
            // Only moves animate, never the first placement: the implicit offset is switched on once the card has its place.
            // Low priority: after the layout pass that gives the card its first offset, so that one does not slide.
            view.Loaded += (_, _) => DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
                () => Motion.Moves(view, _motion.Animates && !_motion.Reduced));
        }
        UpdateSlots();
    }

    private void OnCardChanged(object? sender, PropertyChangedEventArgs e)
    {
        // M3-22j: only the display places a card (who is working, its flyout and its clock never move it).
        if (e.PropertyName == nameof(CardViewModel.Display) && sender is CardViewModel card && _cards.TryGetValue(card.Key, out var view))
        {
            Place(view);
            UpdateSlots();
        }
    }

    /// <summary>
    /// M3-12: a card with a review opens its task in Review; the card is prepared to travel to the Review header (a connected
    /// animation, 240 ms), never in screenshots or reduced motion.
    /// </summary>
    private void OnCardActivated(CardView view)
    {
        var prepared = _motion.Animates && !_motion.Reduced && Connected(service =>
        {
            Motion.Travel(service, view); // M3-16: the catalog's 240 ms decelerate, not the service's default
            service.PrepareToAnimate(ReviewView.CardAnimation, view);
        });
        if (!ViewModel.OpenCard(view.ViewModel.Key) && prepared)
            Connected(service => service.GetAnimation(ReviewView.CardAnimation)?.Cancel());
    }

    private static bool Connected(Action<ConnectedAnimationService> act)
    {
        try
        {
            act(ConnectedAnimationService.GetForCurrentView());
            return true;
        }
        catch (System.Runtime.InteropServices.COMException ex)
        {
            CrashLog.Write("review-card", ex); // Review opens without the card's travel
            return false;
        }
    }

    private static void Place(CardView view)
    {
        LanePanel.SetColumn(view, view.ViewModel.Display.Column);
        LanePanel.SetOrder(view, view.ViewModel.Display.Order);
        view.TabIndex = ReadingIndex(view); // local to the panel (TabFocusNavigation Local): reading order, not insertion order
    }

    private static int ReadingIndex(CardView view) => view.ViewModel.Display.Column * 1000 + view.ViewModel.Display.Order;

    /// <summary>M3-16 (S11): Home and End move to the lane's first and last card in reading order.</summary>
    private void OnCardsKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key is not (Windows.System.VirtualKey.Home or Windows.System.VirtualKey.End) || _cards.Count == 0)
            return;
        var ordered = _cards.Values.OrderBy(ReadingIndex).ToList();
        var target = e.Key == Windows.System.VirtualKey.Home ? ordered[0] : ordered[^1];
        e.Handled = target.Focus(FocusState.Keyboard);
    }

    private void UpdateSlots()
    {
        var used = ViewModel.Lane.Cards.Select(c => c.Display.Column).ToHashSet();
        if (ViewModel.HasFinalPanel)
            used.UnionWith(Enumerable.Range(0, LanePanel.ColumnCount - 1)); // M3-22h: the panel covers those columns
        for (var i = 0; i < _slots.Length; i++)
            _slots[i].Visibility = used.Contains(i) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnMoved(IReadOnlyList<CardMove> moves)
    {
        foreach (var view in _cards.Values)
        {
            Canvas.SetZIndex(view, 0);
            // Every card, not only the moved ones: neighbours shift too, and reduced motion may have changed meanwhile.
            if (_motion.Animates && view.IsLoaded) // a card added by this reload gets its own after its first layout
                Motion.Moves(view, !_motion.Reduced);
        }
        foreach (var move in moves)
        {
            if (!_cards.TryGetValue(move.Key, out var view))
                continue;
            Canvas.SetZIndex(view, 1); // "stays above its neighbours" while it slides (S10)
            if (!_motion.Animates)
                continue;
            if (_motion.Reduced)
                Motion.Appear(view, MotionMoment.CardChangesColumn, reduced: true);
            if (move.ToDelivered)
                view.Confirm(_motion);
        }
    }

    /// <summary>
    /// F-01 and F-02: only a group whose figures really changed cross-fades (no counting up, tabular figures; S10 "Progress
    /// and spend") and is announced once through its live region (premium bar 5). The announcement does not depend on
    /// motion: a reduced or still screen is read all the same.
    /// </summary>
    private void OnFiguresChanged(LaneFigures changed)
    {
        if (changed.HasFlag(LaneFigures.Progress))
            Changed(ProgressRow, ProgressLive);
        if (changed.HasFlag(LaneFigures.Spend))
            Changed(SpendFigures, SpendLive);
        else if (changed.HasFlag(LaneFigures.SpendAmount))
            Changed(SpendFigures, live: null); // M3-09: a model call's cents are drawn, not read out
    }

    private void Changed(UIElement figures, FrameworkElement? live)
    {
        if (_motion.Animates)
            Motion.Appear(figures, MotionMoment.ProgressAndSpend, _motion.Reduced);
        if (live is null)
            return;
        // A TextBlock's peer may not exist yet (no client walked the tree): create it so the first change is announced too.
        var peer = FrameworkElementAutomationPeer.FromElement(live) ?? FrameworkElementAutomationPeer.CreatePeerForElement(live);
        peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    /// <summary>
    /// M3-24: the band the consent dialog leaves lit above the dimmed board (gap2/AutonomousConsent): from the lane card's top
    /// edge to just under its header (title, switch, progress), in <paramref name="relativeTo"/>'s coordinates; null without a lane.
    /// </summary>
    internal (double Top, double Bottom)? HeaderBand(UIElement relativeTo)
    {
        if (!ViewModel.Lane.HasLane || !LaneCard.IsLoaded || LaneHeader.ActualHeight <= 0)
            return null;
        var top = LaneCard.TransformToVisual(relativeTo).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
        var bottom = LaneHeader.TransformToVisual(relativeTo).TransformPoint(new Windows.Foundation.Point(0, LaneHeader.ActualHeight)).Y;
        return (top, bottom + 8);
    }

    /// <summary>M3-24 UI part B: the 80% notice under the cards (gap3/SpendingWarning), in the slot kept for Needs-you panels.</summary>
    internal void ShowInSlot(UIElement panel) => NeedsYouSlot.Children.Add(panel);

    /// <summary>M3-22d: the shared raise flyout, for a lane stopped by its spending limit.</summary>
    internal RaiseLimitFlyout? Raise { get; set; }

    /// <summary>M3-22d (gap4/BoardStopped): "See what's stuck" opens Needs you; "Raise the limit" opens the raise flyout here.</summary>
    private void OnStoppedAction(object sender, RoutedEventArgs e)
    {
        var raises = ViewModel.StoppedActionRaises;
        ViewModel.StoppedActionCommand.Execute(null);
        if (raises)
            Raise?.ShowAt(StoppedActionButton);
    }

    /// <summary>Focus back on the switch's selected segment once the dialog has closed.</summary>
    internal void FocusSwitch() =>
        (ViewModel.IsAutonomous ? AutonomousButton : GuidedButton).Focus(FocusState.Programmatic);

    private Rectangle Slot() => new() { Style = (Style)Resources["LaneSlotStyle"], StrokeDashArray = [4, 3] };

    /// <summary>The seven column headers (frames 2, 5 and S6); with <paramref name="rule"/>, the rule and an empty slot under each.</summary>
    private void ColumnHeaders(Grid grid, bool rule)
    {
        var header = (Style)Resources["LaneHeaderStyle"];
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        if (rule)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowSpacing = 10;
            var line = new Border { Style = (Style)Resources["LaneRuleStyle"] };
            Grid.SetColumnSpan(line, ShellText.Columns.Count);
            grid.Children.Add(line);
        }
        for (var i = 0; i < ShellText.Columns.Count; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var top = new TextBlock { Style = header, Text = ShellText.Columns[i], Margin = new Thickness(2, 0, 0, rule ? 8 : 0) };
            Grid.SetColumn(top, i);
            grid.Children.Add(top);
            if (!rule)
                continue;
            var slot = Slot();
            Grid.SetColumn(slot, i);
            Grid.SetRow(slot, 1);
            grid.Children.Add(slot);
        }
    }
}
