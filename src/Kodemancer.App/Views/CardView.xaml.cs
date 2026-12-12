using Kodemancer.App.Platform;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;

namespace Kodemancer.App.Views;

/// <summary>One task card, kept for as long as the task is on the lane (its view model is updated in place).</summary>
public sealed partial class CardView : UserControl
{
    public CardView(CardViewModel viewModel)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        Tapped += (_, e) => Activate(e);
        KeyDown += OnKeyDown;
        DecidedContent.Close = () => DecidedFlyout.Hide();
        WorkingContent.Close = () => WorkingFlyoutHost.Hide();
        WorkingContent.OpenLog = () => OpenLog?.Invoke(ViewModel.Key);
        ViewModel.PropertyChanged += OnViewModelChanged;
        SizeChanged += (_, _) => ShowWorking(animate: false);
        Loaded += (_, _) =>
        {
            if (Gate is { } gate)
                gate.Changed += OnGateChanged;
            ShowWorking(animate: false);
        };
        Unloaded += (_, _) =>
        {
            if (Gate is { } gate)
                gate.Changed -= OnGateChanged;
            Breathe(false);
        };
    }

    /// <summary>M3-22j: "Open the log" in the flyout (the lane asks the Board).</summary>
    internal Action<string>? OpenLog { get; set; }

    /// <summary>Set by the lane: no open or close animation when motion is off (screenshot runs settle at once).</summary>
    internal MotionGate? Gate { get; set; }

    /// <summary>M3-22d: the "Decided alone · N" link opens the flyout under it.</summary>
    private void OnDecidedClick(object sender, RoutedEventArgs e) => FlyoutBase.ShowAttachedFlyout(DecidedLink);

    /// <summary>M3-22d (gap4/DecidedAlone): the flyout shows the card's rows as they are when it opens.</summary>
    private void OnDecidedOpening(object? sender, object e)
    {
        DecidedFlyout.AreOpenCloseAnimationsEnabled = Gate?.Animates ?? true;
        DecidedContent.Show(ViewModel.Display);
    }

    public CardViewModel ViewModel { get; }

    /// <summary>M3-12: the card was clicked, or Enter or Space was pressed on it (the lane opens its task in Review when it has one).</summary>
    internal event Action<CardView>? Activated;

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key is Windows.System.VirtualKey.Enter or Windows.System.VirtualKey.Space)
            Activate(e);
    }

    private void Activate(RoutedEventArgs e)
    {
        // M3-22d / M3-22j: the "Decided alone" link and the live block handle their own click and keys; they never open the review.
        if (!ViewModel.Display.Reviewable || InsideLink(e.OriginalSource as DependencyObject))
            return;
        Activated?.Invoke(this);
        if (e is TappedRoutedEventArgs tapped)
            tapped.Handled = true;
        else if (e is KeyRoutedEventArgs key)
            key.Handled = true;
    }

    private bool InsideLink(DependencyObject? source)
    {
        for (var node = source; node is not null && !ReferenceEquals(node, this); node = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(node))
        {
            if (ReferenceEquals(node, DecidedLink) || ReferenceEquals(node, WorkingButton))
                return true;
        }
        return false;
    }

    /// <summary>Confirm (S10): the check resolves muted to success when the card has just reached Delivered.</summary>
    internal void Confirm(MotionGate motion)
    {
        if (motion.Animates)
            Motion.Confirm(SuccessCheck, motion.Reduced);
    }

    /// <summary>
    /// A UserControl has no automation peer of its own, so without this Narrator and UIA would see only the card's text
    /// pieces, never the focusable card with its name ("title · column · badge · try · spend").
    /// </summary>
    protected override AutomationPeer OnCreateAutomationPeer() => new CardPeer(this);

    /// <summary>A card with a review is a button for Narrator and UIA (Invoke opens it); the others stay a group.</summary>
    private sealed partial class CardPeer(CardView owner) : FrameworkElementAutomationPeer(owner), IInvokeProvider
    {
        protected override AutomationControlType GetAutomationControlTypeCore() =>
            owner.ViewModel.Display.Reviewable ? AutomationControlType.Button : AutomationControlType.Group;

        protected override object? GetPatternCore(PatternInterface patternInterface) =>
            patternInterface == PatternInterface.Invoke && owner.ViewModel.Display.Reviewable ? this : base.GetPatternCore(patternInterface);

        public void Invoke()
        {
            if (owner.ViewModel.Display.Reviewable)
                owner.Activated?.Invoke(owner);
        }

        protected override string GetClassNameCore() => nameof(CardView);
    }
}
