using Kodemancer.App.Platform;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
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
        if (!ViewModel.Display.Reviewable)
            return;
        Activated?.Invoke(this);
        if (e is TappedRoutedEventArgs tapped)
            tapped.Handled = true;
        else if (e is KeyRoutedEventArgs key)
            key.Handled = true;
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
