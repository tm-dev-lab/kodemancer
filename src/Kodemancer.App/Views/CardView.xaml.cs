using Kodemancer.App.Platform;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace Kodemancer.App.Views;

/// <summary>One task card, kept for as long as the task is on the lane (its view model is updated in place).</summary>
public sealed partial class CardView : UserControl
{
    public CardView(CardViewModel viewModel)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
    }

    public CardViewModel ViewModel { get; }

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

    private sealed partial class CardPeer(CardView owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;

        protected override string GetClassNameCore() => nameof(CardView);
    }
}
