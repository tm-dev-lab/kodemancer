using System.ComponentModel;
using Kodemancer.App.Platform;
using Kodemancer.Presentation.Intake;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;

namespace Kodemancer.App.Views;

/// <summary>
/// The Board page host: the shell states (M3-05), the lane, In line and Ideas (M3-06), and (M3-24) the modal layer of the
/// Autonomous consent dialog: shown when the dialog opens, the lane's header band left lit, closed with the S10 exit; and
/// (M3-24 UI part B) the paused banner, the 80% notice, "Stopped, waits for you" and their shared raise flyout.
/// </summary>
public sealed partial class BoardView : UserControl
{
    /// <summary>The frame's gap between the lit header band and the dialog.</summary>
    private const double DialogGap = 18;

    private readonly MotionGate _motion;
    private readonly LaneView _lane;
    private readonly AutonomyConsentDialog _consent;
    private readonly NewFeatureViewModel _newFeature;
    private readonly NewFeaturePanel _newFeaturePanel;
    private readonly Flyout _newFeatureFlyout;
    private const double NewFeatureWidth = 470;
    private readonly IntakePanel _intake;
    private int _consentGeneration;

    internal BoardView(BoardHostViewModel viewModel, NewFeatureViewModel newFeature, WaitPanelViewModel lanePanel, IntakeViewModel intake, MotionGate motion)
    {
        ArgumentNullException.ThrowIfNull(lanePanel);
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        Intake = intake ?? throw new ArgumentNullException(nameof(intake));
        _newFeature = newFeature ?? throw new ArgumentNullException(nameof(newFeature));
        _motion = motion ?? throw new ArgumentNullException(nameof(motion));
        InitializeComponent();
        _newFeaturePanel = new NewFeaturePanel(newFeature);
        _newFeatureFlyout = new Flyout
        {
            Content = _newFeaturePanel,
            Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight,
            FlyoutPresenterStyle = (Style)Resources["NewFeatureFlyoutStyle"],
        };
        _newFeatureFlyout.Opened += (_, _) => _newFeaturePanel.FocusInitial();
        _newFeatureFlyout.Closed += (_, _) => _newFeature.Close(); // Esc or a click outside
        newFeature.PropertyChanged += OnNewFeatureChanged;
        FillColumns(NewProjectColumns);
        FillColumns(SkeletonColumns);
        Narrow.KeepWidth(NewProjectScroller, NewProjectColumns, Narrow.LaneMinWidth); // M3-22f
        Narrow.KeepWidth(SkeletonScroller, SkeletonColumns, Narrow.LaneMinWidth);
        _lane = new LaneView(viewModel, motion);
        LaneHost.Children.Add(_lane);
        // M3-24 UI part B: one raise flyout for the 80% notice (in the lane's Needs-you slot) and the stopped rows.
        var raise = new RaiseLimitFlyout(viewModel.Raise, motion);
        _lane.Raise = raise; // M3-22d: a lane stopped by its limit raises it in place
        _lane.ShowInSlot(new SpendNoticeView(viewModel, raise, motion));
        // M3-10: the first item of the feature on the lane, answered in place (main/Board, gap1/ApprovalComposite).
        _lane.ShowInSlot(new WaitPanelView(lanePanel, motion, onPage: false));
        PausedHost.Children.Add(new PausedBanner(viewModel, motion));
        StoppedHost.Children.Add(new StoppedView(viewModel, raise));
        _consent = new AutonomyConsentDialog(viewModel.Consent);
        DialogHost.Content = _consent;
        viewModel.Consent.PropertyChanged += OnConsentChanged;
        ConsentLayer.SizeChanged += (_, _) => PlaceConsent();
        ListsHost.Children.Add(new BoardListsView(viewModel));
        _intake = new IntakePanel(intake, motion); // M3-23
        IntakeHost.Children.Add(_intake);
        // Inline text (named Runs) is set here, not with x:Bind on Run (M3-05).
        ReadingRun.Text = ShellText.Reading;
        ReadingRestRun.Text = ShellText.ReadingRest;
        NewProjectLeadRun.Text = ShellText.NewProjectLead;
        NewProjectSpaceRun.Text = " ";
        NewProjectHasNoRun.Text = ShellText.NewProjectHasNo;
        NewProjectRestRun.Text = ShellText.NewProjectRest;
        ShowProjectName();
        Loaded += (_, _) =>
        {
            ViewModel.PropertyChanged -= OnViewModelChanged;
            ViewModel.PropertyChanged += OnViewModelChanged;
            ShowProjectName();
        };
        Unloaded += (_, _) => ViewModel.PropertyChanged -= OnViewModelChanged;
    }

    public BoardHostViewModel ViewModel { get; }

    /// <summary>M3-23: the project intake panel's view model (the empty states give way to it).</summary>
    public IntakeViewModel Intake { get; }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(BoardHostViewModel.ProjectName) or null or "")
            ShowProjectName();
        if (e.PropertyName is nameof(BoardHostViewModel.RunProblemText))
            AnnounceRunProblem();
    }

    private string _runProblemSaid = string.Empty;

    /// <summary>M3-28: the run-problem line is a polite live region, raised only when its words really changed (not on a reload).</summary>
    private void AnnounceRunProblem()
    {
        var text = ViewModel.RunProblemText;
        if (string.Equals(text, _runProblemSaid, StringComparison.Ordinal))
            return;
        _runProblemSaid = text;
        if (text.Length == 0)
            return;
        var peer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.FromElement(RunProblemLine)
                   ?? Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(RunProblemLine);
        peer?.RaiseAutomationEvent(Microsoft.UI.Xaml.Automation.Peers.AutomationEvents.LiveRegionChanged);
    }

    private void ShowProjectName() => ProjectNameRun.Text = ViewModel.ProjectName;

    /// <summary>M3-14: the flyout follows the view model (opened by New feature or Ctrl+N, closed once planning starts).</summary>
    private void OnNewFeatureChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not nameof(NewFeatureViewModel.IsOpen))
            return;
        if (_newFeature.IsOpen && !_newFeatureFlyout.IsOpen)
        {
            // After layout: the page may have just been put in the host by the navigation to the Board.
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (_newFeature.IsOpen && HeaderNewFeatureButton.XamlRoot is { } root)
                {
                    // M3-22f: 470 px as drawn (gap2/NewFeature), narrower in a narrow window (the presenter's border is 1 px a side).
                    _newFeaturePanel.Width = Narrow.FitWidth(NewFeatureWidth, root, chrome: 2);
                    _newFeatureFlyout.ShowAt(HeaderNewFeatureButton);
                }
            });
        }
        else if (!_newFeature.IsOpen && _newFeatureFlyout.IsOpen)
        {
            _newFeatureFlyout.Hide();
        }
    }

    private void OnConsentChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AutonomyConsentViewModel.IsOpen))
            ShowConsent(ViewModel.Consent.IsOpen);
    }

    /// <summary>
    /// Opens or closes the modal layer. Enter: S10's enter (fade, 6 px rise, 180 ms); exit: S10's exit (fade out, 120 ms
    /// accelerate), the layer collapsed once it ends. Screenshot runs show settled states only (no motion).
    /// </summary>
    private void ShowConsent(bool open)
    {
        var generation = ++_consentGeneration;
        if (open)
        {
            ConsentLayer.Visibility = Visibility.Visible;
            PlaceConsent();
            if (_motion.Animates)
                Motion.Appear(_consent, MotionMoment.DialogEnters, _motion.Reduced);
            // After layout: the dialog's field is not loaded in this call, so focus would stay behind the layer.
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                PlaceConsent();
                _consent.FocusInitial();
            });
            return;
        }
        void Hide()
        {
            if (generation != _consentGeneration)
                return; // opened again meanwhile
            ConsentLayer.Visibility = Visibility.Collapsed;
            _lane.FocusSwitch();
        }
        if (_motion.Animates)
            Motion.Disappear(_consent, MotionMoment.DialogLeaves, _motion.Reduced, Hide);
        else
            Hide();
    }

    /// <summary>The scrim above and below the lane's header band, and the dialog just under the band (gap2/AutonomousConsent).</summary>
    private void PlaceConsent()
    {
        if (ConsentLayer.Visibility != Visibility.Visible)
            return;
        var band = _lane.HeaderBand(ConsentLayer);
        var height = ConsentLayer.ActualHeight;
        var (top, bottom) = band is { } b ? (Math.Clamp(b.Top, 0, height), Math.Clamp(b.Bottom, 0, height)) : (0.0, 0.0);
        ScrimTop.Height = top;
        ScrimBottom.Margin = new Thickness(0, bottom, 0, 0);
        DialogScroller.Margin = new Thickness(0, bottom + DialogGap, 0, 0);
    }

    /// <summary>Where keyboard focus starts on this page.</summary>
    public void FocusPrimary()
    {
        if (Intake.IsVisible && _intake.FocusPrimary())
            return;
        if (ViewModel.State == BoardHostState.NewProject)
            NewFeatureButton.Focus(FocusState.Programmatic);
    }

    /// <summary>The seven columns of the lane (frames 2, 5 and 6): a header over a rule, an empty slot under each.</summary>
    private void FillColumns(Grid grid)
    {
        var slot = (Style)Resources["SlotStyle"];
        var header = (Style)Resources["ColumnHeaderStyle"];
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowSpacing = 10;
        var rule = new Border { Style = (Style)Resources["ColumnRuleStyle"] };
        Grid.SetColumnSpan(rule, ShellText.Columns.Count);
        grid.Children.Add(rule);
        for (var i = 0; i < ShellText.Columns.Count; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var top = new TextBlock { Style = header, Text = ShellText.Columns[i], Margin = new Thickness(2, 0, 0, 8) };
            var body = new Rectangle { Style = slot, StrokeDashArray = [4, 3] };
            Grid.SetColumn(top, i);
            Grid.SetColumn(body, i);
            Grid.SetRow(body, 1);
            grid.Children.Add(top);
            grid.Children.Add(body);
        }
    }

    /// <summary>M3-16 review F-01: the access key does nothing while a dialog is open (<see cref="AccessKeyGate"/>).</summary>
    private void OnAccessKeyInvoked(UIElement sender, Microsoft.UI.Xaml.Input.AccessKeyInvokedEventArgs args) => AccessKeyGate.OnInvoked(this, args); // "this": an instance handler, as XAML needs
}
