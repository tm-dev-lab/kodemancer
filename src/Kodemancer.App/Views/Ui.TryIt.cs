using Kodemancer.Presentation.Finish;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;

namespace Kodemancer.App.Views;

/// <summary>M3-22i (gap5 FinalReportTryIt, PlanTryIt): the "Try it" card's and the plan's "How to try it" row's helpers.</summary>
public static partial class Ui
{
    public static string TryItCaption(TryItCard? card) => card?.Section.Caption ?? string.Empty;

    public static Visibility TryItNothing(TryItCard? card) => Show(card?.Section.IsNothing == true);

    public static string TryItNothingTitle(TryItCard? card) => card?.Section.NothingTitle ?? string.Empty;

    /// <summary>The steps (an object, for ItemsSource).</summary>
    public static object TryItSteps(TryItCard? card) => card?.Steps ?? (IReadOnlyList<TryItStepCopy>)[];

    public static Visibility TryItHasSteps(TryItCard? card) => Show(card?.Steps.Count > 0);

    public static Visibility TryItHasBoxes(TryItCard? card) => Show(card?.HasBoxes == true);

    public static Visibility TryItHasWhere(TryItCard? card) => Show(card?.Section.Where.Count > 0);

    public static Visibility TryItHasSource(TryItCard? card) => Show(card?.Section.SourceLine.Length > 0);

    public static Visibility TryItCanOpen(TryItCard? card) => Show(card?.CanOpenSource == true);

    /// <summary>(c) The proof sits under the nothing-to-run title, aligned with its text (the seal's column).</summary>
    public static Thickness TryItProofIndent(TryItCard? card) => card?.Section.IsNothing == true ? new Thickness(28, 0, 0, 0) : new Thickness(0);

    public static string CopyLineText(CopyLine? line) => line?.Text ?? string.Empty;

    public static string CopyLineName(CopyLine? line) => line?.CopyName ?? string.Empty;

    public static Visibility PaneTryIt(PlanPane? pane) => Show(pane is { HasTryIt: true });

    public static string PaneTryItCaption(PlanPane? pane) => pane?.TryIt?.Caption ?? string.Empty;

    public static string PaneTryItName(PlanPane? pane) => pane?.TryIt?.Name ?? string.Empty;
}
