using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Kodemancer.App.Views;

/// <summary>
/// M3-22f (owner, 2026-12-11: narrow windows are supported): the sizes below which the app lays a screen out for a narrow
/// window, and the small layout helpers the views share. Layout only: nothing here decides what a screen shows.
/// <list type="bullet">
/// <item>480 x 540 is the smallest window. 480 is half of a 1920 px screen at 200% scale (the narrowest common snapped
/// half) and still holds the title bar: the mark, the app's name, a trimmed project, Pause and the caption buttons. 540
/// is a quarter of a 1080 px screen at 100%, and holds the stacked Conversation page: the conversation with its reply box
/// above the plan with its Approve bar, each with a few lines to scroll.</item>
/// <item>The title bar's status chip is left out below 600 px (gap4 question 4); the project and the branch trim.</item>
/// <item>The lane keeps its seven columns at least <see cref="LaneColumnMin"/> wide and scrolls sideways below that,
/// so a card is never narrower than at a 1024 px window.</item>
/// </list>
/// </summary>
public static class Narrow
{
    public const int MinWindowWidth = 480;
    public const int MinWindowHeight = 540;

    /// <summary>Below this window width the title bar leaves the status chip out.</summary>
    public const double ChipShownFrom = 600;

    /// <summary>A lane column is never narrower than this (about its width at a 1024 px window).</summary>
    public const double LaneColumnMin = 120;

    /// <summary>The lane's columns at their narrowest: seven columns and their gaps.</summary>
    public const double LaneMinWidth = (LanePanel.ColumnCount * LaneColumnMin) + ((LanePanel.ColumnCount - 1) * LanePanel.ColumnGap);

    /// <summary>Below this lane width its header takes two more rows: the switch and the spend under the title.</summary>
    public const double LaneHeaderWideFrom = 720;

    /// <summary>The room under sideways-scrolling content for its scroll bar.</summary>
    public const double ScrollBarRoom = 12;

    /// <summary>The room a flyout or a dialog keeps from the window's edges.</summary>
    public const double EdgeRoom = 16;

    /// <summary>A pane's dividing edge: on its left side by side, on its top when stacked (<see cref="PaneSplit.IsStacked"/>).</summary>
    public static Thickness SideEdge(bool stacked) => stacked ? new Thickness(0, 1, 0, 0) : new Thickness(1, 0, 0, 0);

    /// <summary>
    /// A side pane's margin: <paramref name="left"/> and <paramref name="top"/> from the main pane side by side, and only
    /// <paramref name="stackedTop"/> above it once stacked (<see cref="PaneSplit.IsStacked"/>).
    /// </summary>
    public static Thickness SideGap(bool stacked, double left, double top, double stackedTop) =>
        stacked ? new Thickness(0, stackedTop, 0, 0) : new Thickness(left, top, 0, 0);

    /// <summary>
    /// Content in a sideways ScrollViewer is measured with no width; this gives it the viewport's width, never less than
    /// <paramref name="min"/>, so it fills a wide window and scrolls in a narrow one (the content's Margin is the helper's).
    /// </summary>
    public static void KeepWidth(ScrollViewer scroller, FrameworkElement content, double min)
    {
        ArgumentNullException.ThrowIfNull(scroller);
        ArgumentNullException.ThrowIfNull(content);
        void Fit()
        {
            var width = Math.Max(min, scroller.ActualWidth);
            if (double.IsNaN(content.Width) || Math.Abs(content.Width - width) > 0.5)
                content.Width = width;
            // While it scrolls, room at the foot for the scroll bar, so it never lies over the content.
            var foot = scroller.ActualWidth > 0 && width > scroller.ActualWidth + 0.5 ? ScrollBarRoom : 0;
            if (content.Margin.Bottom != foot)
                content.Margin = new Thickness(0, 0, 0, foot);
        }
        scroller.SizeChanged += (_, _) => Fit();
        Fit();
    }

    /// <summary>
    /// A bar laid out as [words *][button][button] in a <see cref="Grid"/>: when the grid is narrower than
    /// <paramref name="below"/>, the words go to a row of their own under the buttons (the buttons keep their place at the
    /// right; the Tab order does not change), and come back beside them when there is room again.
    /// </summary>
    public static void DropBelow(FrameworkElement words, double below, double rowSpacing = 8)
    {
        ArgumentNullException.ThrowIfNull(words);
        var attached = false;
        words.Loaded += (_, _) =>
        {
            if (attached || words.Parent is not Grid bar)
                return;
            attached = true;
            var (row, span, spacing) = (Grid.GetRow(words), Grid.GetColumnSpan(words), bar.RowSpacing);
            var added = new List<RowDefinition>();
            void Place()
            {
                var narrow = bar.ActualWidth > 0 && bar.ActualWidth < below;
                if (narrow == (added.Count > 0))
                    return;
                if (narrow)
                {
                    if (bar.RowDefinitions.Count == 0)
                        added.Add(new RowDefinition { Height = GridLength.Auto }); // the buttons' row, implicit until now
                    added.Add(new RowDefinition { Height = GridLength.Auto });
                    foreach (var definition in added)
                        bar.RowDefinitions.Add(definition);
                    Grid.SetRow(words, bar.RowDefinitions.Count - 1);
                    Grid.SetColumnSpan(words, Math.Max(1, bar.ColumnDefinitions.Count));
                    bar.RowSpacing = rowSpacing;
                }
                else
                {
                    Grid.SetRow(words, row);
                    Grid.SetColumnSpan(words, span);
                    bar.RowSpacing = spacing;
                    foreach (var definition in added)
                        bar.RowDefinitions.Remove(definition);
                    added.Clear();
                }
            }
            bar.SizeChanged += (_, _) => Place();
            Place();
        };
    }

    /// <summary>A flyout's designed width, or the window's width less the edge room when the window is narrower.</summary>
    public static double FitWidth(double design, XamlRoot? root, double chrome = 0)
    {
        if (root is null || root.Size.Width <= 0)
            return design;
        return Math.Max(0, Math.Min(design, root.Size.Width - (2 * EdgeRoom) - chrome));
    }
}
