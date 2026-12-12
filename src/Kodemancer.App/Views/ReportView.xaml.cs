using System.ComponentModel;
using Kodemancer.App.Platform;
using Kodemancer.Presentation.Finish;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Kodemancer.App.Views;

/// <summary>
/// M3-13: the Final report. The tiles settle with Confirm's stagger, the details and the saved line appear, and "Saved in your
/// project folder" (or why not) is said once. Focus starts on Back to the board, the page's one primary. No rule lives here.
/// </summary>
public sealed partial class ReportView : UserControl
{
    private readonly MotionGate _motion;
    private readonly LiveAnnouncer _live = new();

    internal ReportView(FinishViewModel viewModel, MotionGate motion)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _motion = motion ?? throw new ArgumentNullException(nameof(motion));
        InitializeComponent();
        CopyLineView.Gate ??= motion; // M3-22i: Copy's label cross-fades
        TryItHost.Child = new TryItCardView(viewModel); // M3-22i
        ViewModel.PropertyChanged += OnViewModelChanged;
    }

    public FinishViewModel ViewModel { get; }

    internal void FocusPrimary()
    {
        Control target = ViewModel.Report is { Ready: true } ? BackButton : EmptyBoardButton;
        target.Focus(FocusState.Programmatic);
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(FinishViewModel.ReportDetailsOpen) when ViewModel.ReportDetailsOpen:
                Play(ReportDetails, MotionMoment.FinishAppear);
                break;
            case nameof(FinishViewModel.SaveOutcome):
                if (ViewModel.SaveOutcome.Length > 0)
                    Play(SaveLine, MotionMoment.FinishAppear);
                _live.Announce(SaveOutcomeText, ViewModel.SaveOutcome);
                break;
        }
    }

    private void OnTilePrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (_motion.Animates)
            Motion.Staggered(args.Element, MotionMoment.RerunResolves, args.Index, _motion.Reduced);
    }

    private void Play(UIElement element, MotionMoment moment)
    {
        if (_motion.Animates)
            Motion.Appear(element, moment, _motion.Reduced);
    }
}
