using System.ComponentModel;
using Kodemancer.App.Platform;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Kodemancer.App.Views;

/// <summary>
/// M3-10: draws the panel <see cref="WaitPanelViewModel"/> holds, under the lane or on the page. A new panel appears (Appear:
/// clip reveal, fade, 6 px rise); the one it replaces leaves first on an accelerating fade; with nothing to show the frame
/// collapses after the exit. The same panel shown again changes nothing on screen.
/// </summary>
public sealed partial class WaitPanelView : UserControl
{
    private readonly MotionGate _motion;
    private readonly bool _onPage;
    private object? _shown;
    private int _generation;
    private bool _queued;

    internal WaitPanelView(WaitPanelViewModel viewModel, MotionGate motion, bool onPage)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _motion = motion ?? throw new ArgumentNullException(nameof(motion));
        _onPage = onPage;
        InitializeComponent();
        ViewModel.PropertyChanged += OnViewModelChanged;
        Show(animate: false);
    }

    public WaitPanelViewModel ViewModel { get; }

    /// <summary>The panel's first button, so the page can put the keyboard there.</summary>
    internal Control? Primary => Host.Children.Count > 0 && Host.Children[0] is ApprovalPanel approval ? approval.Primary : null;

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(WaitPanelViewModel.Approval) or nameof(WaitPanelViewModel.Decision) or nameof(WaitPanelViewModel.Budget)
            or nameof(WaitPanelViewModel.Item))
            ShowSoon();
    }

    /// <summary>One swap for the several notifications of one change (the item, then each panel kind), after they all arrived.</summary>
    private void ShowSoon()
    {
        if (!_motion.Animates)
        {
            Show(animate: false); // screenshot runs: settled at once, before the scene is reported
            return;
        }
        if (_queued)
            return;
        _queued = true;
        DispatcherQueue.TryEnqueue(() =>
        {
            _queued = false;
            Show(animate: true);
        });
    }

    private void Show(bool animate)
    {
        object? panel = (object?)ViewModel.Approval ?? (object?)ViewModel.Decision ?? ViewModel.Budget;
        if (ReferenceEquals(panel, _shown))
        {
            if (panel is not null)
                Paint();
            return;
        }
        _shown = panel;
        var generation = ++_generation;
        UIElement? view = panel switch
        {
            ApprovalPanelViewModel approval => new ApprovalPanel(approval, _motion),
            DecisionPanelViewModel decision => new DecisionPanel(decision, _motion),
            BudgetPanelViewModel budget => new BudgetPanel(budget, _motion),
            _ => null,
        };
        var moves = animate && _motion.Animates;
        if (moves && Frame.Visibility == Visibility.Visible && Host.Children.Count > 0)
        {
            // The answered panel leaves first (accelerate), then the next one is revealed.
            Motion.Disappear(Frame, MotionMoment.NeedsYouLeaves, _motion.Reduced, () =>
            {
                if (generation == _generation)
                    Place(view, moves);
            });
            return;
        }
        Place(view, moves);
    }

    private void Place(UIElement? view, bool moves)
    {
        Host.Children.Clear();
        if (view is null)
        {
            Frame.Visibility = Visibility.Collapsed;
            return;
        }
        Host.Children.Add(view);
        Paint();
        Frame.Visibility = Visibility.Visible;
        if (!moves)
            return;
        Frame.UpdateLayout(); // the clip reveal needs the panel's height
        Motion.Appear(Frame, MotionMoment.NeedsYouAppears, _motion.Reduced);
    }

    /// <summary>The lane's card carries the kind's edge (amber; red for stuck work and weakened checks); the page's is quiet and
    /// has the breadcrumb on top.</summary>
    private void Paint()
    {
        var kind = ViewModel.Item?.Kind ?? WaitKind.Other;
        var error = kind is WaitKind.Stuck or WaitKind.WeakenedChecks;
        WarnEdge.Visibility = Ui.Show(!_onPage && !error);
        ErrorEdge.Visibility = Ui.Show(!_onPage && error);
        BreadcrumbText.Text = _onPage ? ViewModel.Breadcrumb : string.Empty;
        BreadcrumbText.Visibility = Ui.Show(_onPage && ViewModel.Breadcrumb.Length > 0);
    }
}
