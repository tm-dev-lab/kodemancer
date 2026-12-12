using CommunityToolkit.Mvvm.ComponentModel;
using Kodemancer.Presentation.Shell;

namespace Kodemancer.Presentation.Finish;

/// <summary>
/// M3-22h (gap5/BoardFinalCheck): the Board's final-check panel of the feature these pages follow, from the same facts and live
/// progress as the Final check page. While the check runs with a known start, "Running for 2:14" moves once a second (a timer
/// on the shell's clock, never a live region: the time is read, not announced).
/// </summary>
public sealed partial class FinishViewModel
{
    private static readonly TimeSpan PanelTick = TimeSpan.FromSeconds(1);
    private ITimer? _panelTimer;

    /// <summary>The panel for the followed feature; null when the lane shows none.</summary>
    [ObservableProperty]
    public partial FinalPanel? BoardPanel { get; private set; }

    private void UpdateBoardPanel()
    {
        BoardPanel = _facts is { } facts && State != FinishState.Failed ? FinalPanelDisplay.For(facts, _rerun, _deps.Time.GetUtcNow()) : null;
        if (BoardPanel is { Tone: FinalPanelTone.Running, HasClock: true })
            StartPanelClock();
        else
            StopPanelClock();
    }

    private void StartPanelClock()
    {
        if (_panelTimer is not null)
            return;
        // Every tick redraws from the facts in hand; a cleared page (no facts) stops the clock through UpdateBoardPanel.
        _panelTimer = _deps.Time.CreateTimer(_ => _deps.Dispatcher.Post(UpdateBoardPanel), null, PanelTick, PanelTick);
    }

    private void StopPanelClock()
    {
        _panelTimer?.Dispose();
        _panelTimer = null;
    }
}
