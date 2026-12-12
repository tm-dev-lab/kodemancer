using System.ComponentModel;
using Kodemancer.App.Platform;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace Kodemancer.App.Views;

/// <summary>
/// M3-22h: the Board's final-check panel (gap5/BoardFinalCheck). Motion from <see cref="MotionCatalog"/>: the panel Appears
/// (fade, 6 px rise, 180 ms) when it comes, the title cross-fades (120 ms) when it changes, and the rows cross-fade
/// (<see cref="MotionMoment.RerunResolves"/>, 240 ms) when a step, a proof or a goal resolves; reduced motion: 100 ms
/// cross-fades. Narrator hears the title change and the step under way once each (polite). No rule lives here.
/// </summary>
public sealed partial class FinalCheckPanel : UserControl
{
    private readonly MotionGate _motion;
    private readonly LiveAnnouncer _live = new();
    private FinalPanel? _shown;

    internal FinalCheckPanel(BoardHostViewModel viewModel, MotionGate motion)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _motion = motion ?? throw new ArgumentNullException(nameof(motion));
        StepMarkView.Gate ??= motion;
        InitializeComponent();
        ViewModel.PropertyChanged += OnChanged; // the panel lives as long as the lane, as the lane's own handlers do
        _shown = ViewModel.FinalPanel;
    }

    public BoardHostViewModel ViewModel { get; }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(BoardHostViewModel.FinalPanel))
            return;
        var before = _shown;
        var now = ViewModel.FinalPanel;
        _shown = now;
        if (now is null)
        {
            _live.Announce(PanelTitle, string.Empty);
            _live.Announce(StepLive, string.Empty);
            return;
        }
        if (_motion.Animates)
        {
            if (before is null || before.SpecId != now.SpecId)
                Motion.Appear(this, MotionMoment.FinalPanelAppears, _motion.Reduced); // after the last card's own Confirm
            else
            {
                if (before.Title != now.Title)
                    Motion.Appear(PanelTitle, MotionMoment.TitleBarChip, _motion.Reduced);
                Motion.Appear(Columns, MotionMoment.RerunResolves, _motion.Reduced);
            }
        }
        _live.Announce(PanelTitle, now.Title);
        var step = now.Steps.FirstOrDefault(s => s.Mark == StepMark.Running)?.Title ?? string.Empty;
        StepLive.Text = step;
        AutomationProperties.SetName(StepLive, step);
        _live.Announce(StepLive, step);
    }

    /// <summary>A section named "Final check" (a UserControl has no peer of its own).</summary>
    protected override AutomationPeer OnCreateAutomationPeer() => new PanelPeer(this);

    private sealed partial class PanelPeer(FinalCheckPanel owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;

        protected override string GetNameCore() => BoardText.FinalCheckSection;

        protected override string GetClassNameCore() => nameof(FinalCheckPanel);
    }
}
