using CommunityToolkit.Mvvm.ComponentModel;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Finish;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// M3-22h (gap5/BoardFinalCheck, BoardFinalCheckMet, DeliveredTransition): the final-check panel over the lane's six empty
/// columns while every task is delivered. The panel comes from the Final check pages' facts and live progress (the shell hands
/// it over); it shows only on the lane of its own feature, and its running line ("Final check running: the full proofs")
/// replaces the lane's. Without a panel the lane keeps its caption link to the final check.
/// </summary>
public sealed partial class BoardHostViewModel
{
    private FinalPanel? _panelCandidate;
    private FinalPanel? _lastPanel;
    private LaneDisplay? _baseLane;
    private LaneDisplay? _lastLane;
    private string? _deliveredSpec;
    private (ProjectSnapshot? Snapshot, bool LaneReadable, DateTimeOffset Now)? _content;

    /// <summary>The panel on the lane; null when the lane shows none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFinalPanel), nameof(ShowFinalCheckLink))]
    public partial FinalPanel? FinalPanel { get; private set; }

    public bool HasFinalPanel => FinalPanel is not null;

    /// <summary>"Running for 2:14" or "Took 3:41"; empty when the panel has none. Ticks on its own, the panel's rows stay.</summary>
    [ObservableProperty]
    public partial string FinalClock { get; private set; } = string.Empty;

    /// <summary>M3-13's caption link under the lane's header: only when no panel carries it.</summary>
    public bool ShowFinalCheckLink => _baseLane is { AtFinalCheck: true } && FinalPanel is null;

    /// <summary>The shell's panel for the feature the Final check pages follow (null: none); applied to the lane at once.</summary>
    public void UseFinalPanel(FinalPanel? panel)
    {
        if (Equals(panel, _panelCandidate))
            return;
        _panelCandidate = panel;
        if (panel is not null)
            _lastPanel = panel;
        if (_baseLane is not null)
            Lane.Apply(WithFinal(_baseLane));
        else
            FinalPanel = null;
    }

    /// <summary>
    /// DeliveredTransition (gap5, step 2): the feature is in the person's project; the panel's title cross-fades to "Feature
    /// delivered", and the lane and its panel stay as they were, whatever the next reads say, until <see cref="ReleaseDelivered"/>
    /// (the report opened, the banner took over, or the hold was cancelled).
    /// </summary>
    public void MarkDelivered(string specId)
    {
        _deliveredSpec = specId;
        Reapply();
    }

    /// <summary>The delivered hold ended: the Board shows what the project's state says now.</summary>
    public void ReleaseDelivered()
    {
        if (_deliveredSpec is null)
            return;
        _deliveredSpec = null;
        Reapply();
    }

    private void Reapply()
    {
        if (_content is { } c)
            ApplyContent(c.Snapshot, c.LaneReadable, c.Now);
        else if (_baseLane is not null)
            Lane.Apply(WithFinal(_baseLane));
    }

    /// <summary>While a delivered feature's hold runs, its last lane stands in for a read that no longer has it; true then.</summary>
    private bool HoldDelivered()
    {
        if (_deliveredSpec is { } spec && _baseLane?.SpecId != spec && _lastLane?.SpecId == spec)
        {
            _baseLane = _lastLane;
            return true;
        }
        if (_baseLane is not null)
            _lastLane = _baseLane;
        return false;
    }

    private LaneDisplay? WithFinal(LaneDisplay? lane)
    {
        var panel = lane is not { AtFinalCheck: true, Stopped: false } ? null
            : _panelCandidate?.SpecId == lane.SpecId ? _panelCandidate
            : _deliveredSpec == lane.SpecId && _lastPanel?.SpecId == lane.SpecId ? _lastPanel // the reads after the hand-off show none
            : null;
        if (panel is not null && _deliveredSpec == panel.SpecId)
            panel = panel with { Tone = FinalPanelTone.Met, Title = BoardText.FeatureDelivered, Lede = BoardText.GoalsMetLede, Footer = BoardText.ReportOpensSoon };
        // Only a real change replaces the panel (its rows re-render and resolve); a tick of the clock does not.
        if (panel?.Signature != FinalPanel?.Signature)
            FinalPanel = panel;
        FinalClock = panel?.Clock ?? string.Empty;
        OnPropertyChanged(nameof(ShowFinalCheckLink));
        if (lane is null)
            return null;
        // A Pause, a stop or a wait the hosted run laid over keeps its own words: the final line is only the check's own.
        if (lane.RunningTone != RunningTone.Working)
            return lane.FinalLine == FinalLine.None ? lane : lane with { FinalLine = FinalLine.None };
        return lane.FinalLine != FinalLine.None && panel?.RunningLine is { } line ? lane with { Running = line } : lane;
    }
}
