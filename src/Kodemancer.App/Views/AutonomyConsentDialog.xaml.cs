using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Kodemancer.App.Views;

/// <summary>
/// M3-24: the Autonomous consent dialog, hosted by <see cref="BoardView"/> in its modal layer. Keys: Esc cancels, Enter in
/// the limit field is the primary (as a content dialog's default button), Tab cycles inside the layer. No rule lives here.
/// </summary>
public sealed partial class AutonomyConsentDialog : UserControl
{
    private bool _keyUpSeen;

    public AutonomyConsentDialog(AutonomyConsentViewModel viewModel)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        IdentityHost.Content = new IdentityForm(viewModel.IdentityForm); // M3-38: built in code (the form takes its view model)
        // Review N-7: the name sits on the control, which has a peer (below); a Border has none, so Narrator never read it.
        AutomationProperties.SetName(this, viewModel.Title);
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AutonomyConsentViewModel.Title))
                AutomationProperties.SetName(this, ViewModel.Title);
        };
        AutomationProperties.SetIsDialog(this, true);
        // Review N-4: handled or not, a key released inside the dialog arms Enter (see OnLimitKeyDown).
        AddHandler(KeyUpEvent, new KeyEventHandler((_, _) => _keyUpSeen = true), handledEventsToo: true);
        // Inline text (named Runs) is set here, not with x:Bind on Run (M3-05).
        StillNeedsYouLeadRun.Text = AutonomyText.StillNeedsYouLead;
        StillNeedsYouRestRun.Text = AutonomyText.StillNeedsYouRest;
        ToStopLeadRun.Text = AutonomyText.ToStopLead;
        ToStopRestRun.Text = AutonomyText.ToStopRest;
        Narrow.DropBelow(FooterNote, below: 540); // M3-22f: in a narrow window the note goes under Cancel and Turn on
    }

    public AutonomyConsentViewModel ViewModel { get; }

    /// <summary>
    /// Focus starts in the spending limit, the one thing to review (the caret at its end); Enter there turns Autonomous on,
    /// Esc cancels. Not the primary itself: it is off while Git has no name, and a disabled button cannot hold focus.
    /// </summary>
    public void FocusInitial()
    {
        _keyUpSeen = false;
        if (!ViewModel.ShowsLimit)
        {
            CancelButton.Focus(FocusState.Programmatic); // the project's answer has no field; the primary may be off
            return;
        }
        LimitBox.Focus(FocusState.Programmatic);
        LimitBox.SelectionStart = LimitBox.Text.Length;
    }

    private void OnLimitKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter)
            return;
        e.Handled = true;
        // Review N-4: an Enter still held from the click that opened the dialog (its repeats) never accepts.
        if (_keyUpSeen && ViewModel.AcceptCommand.CanExecute(null))
            ViewModel.AcceptCommand.Execute(null);
    }

    private void OnDialogKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape)
            return;
        e.Handled = true;
        ViewModel.CancelCommand.Execute(null);
    }

    /// <summary>
    /// Review N-7: a UserControl has no automation peer of its own (as <see cref="CardView"/>), so the dialog's name never
    /// reached Narrator; this peer makes it a named dialog window.
    /// </summary>
    protected override AutomationPeer OnCreateAutomationPeer() => new DialogPeer(this);

    private sealed partial class DialogPeer(AutonomyConsentDialog owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Window;

        protected override string GetClassNameCore() => nameof(AutonomyConsentDialog);
    }
}
