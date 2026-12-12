using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;

namespace Kodemancer.App.Views;

/// <summary>M3-22h (gap5): the x:Bind functions of the Board's final-check panel and the ending banner. Visibility only.</summary>
public static partial class Ui
{
    public static Visibility MarkDone(StepMark mark) => Show(mark == StepMark.Done);

    public static Visibility MarkFailed(StepMark mark) => Show(mark == StepMark.Failed);

    public static Visibility MarkWaiting(StepMark mark) => Show(mark == StepMark.Waiting);

    public static Visibility MarkSpinning(StepMark mark, bool still) => Show(mark == StepMark.Running && !still);

    public static bool Spins(StepMark mark, bool still) => mark == StepMark.Running && !still;

    public static Visibility MarkStill(StepMark mark, bool still) => Show(mark == StepMark.Running && still);

    /// <summary>The panel's edge and icon by tone: accent while it runs, success and the seal once met, info for a gap, warning on hold.</summary>
    public static Visibility PanelRunning(FinalPanel? panel) => Show(panel?.Tone == FinalPanelTone.Running);

    public static Visibility PanelMet(FinalPanel? panel) => Show(panel?.Tone == FinalPanelTone.Met);

    public static Visibility PanelGap(FinalPanel? panel) => Show(panel?.Tone == FinalPanelTone.Gap);

    public static Visibility PanelHeld(FinalPanel? panel) => Show(panel?.Tone == FinalPanelTone.Held);

    public static string PanelTitle(FinalPanel? panel) => panel?.Title ?? string.Empty;

    public static string PanelLede(FinalPanel? panel) => panel?.Lede ?? string.Empty;

    public static string PanelFooter(FinalPanel? panel) => panel?.Footer ?? string.Empty;

    public static Visibility PanelHasLede(FinalPanel? panel) => Show(panel is { Lede.Length: > 0 });

    public static Visibility PanelHasFooter(FinalPanel? panel) => Show(panel is { Footer.Length: > 0 });

    public static object PanelSteps(FinalPanel? panel) => panel?.Steps ?? [];

    public static object PanelGoals(FinalPanel? panel) => panel?.Goals ?? [];

    /// <summary>The running line's mark as a step mark (the spinner, or the check once met).</summary>
    public static StepMark FinalLineMark(FinalLine line) => line == FinalLine.Met ? StepMark.Done : StepMark.Running;

    public static Visibility FinalLineShown(FinalLine line) => Show(line != FinalLine.None);

    /// <summary>The lane's plain dot: working, and not the final check's own line.</summary>
    public static Visibility RunningWorkingDot(RunningTone tone, FinalLine line) => Show(tone == RunningTone.Working && line == FinalLine.None);

    public static Visibility EndingSuccess(EndingBanner? banner) => Show(banner?.Tone == EndingTone.Success);

    public static Visibility EndingInfo(EndingBanner? banner) => Show(banner?.Tone == EndingTone.Info);

    public static Visibility EndingWarning(EndingBanner? banner) => Show(banner?.Tone == EndingTone.Warning);

    public static string EndingTitle(EndingBanner? banner) => banner?.Title ?? string.Empty;

    public static string EndingDetail(EndingBanner? banner) => banner?.Detail ?? string.Empty;

    public static string EndingAction(EndingBanner? banner) => banner?.Action ?? string.Empty;

    public static string EndingName(EndingBanner? banner) => banner?.AutomationName ?? string.Empty;
}
