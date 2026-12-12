using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Kodemancer.App.Views;

/// <summary>
/// M3-22f (narrow windows): the lane's columns scroll sideways below <see cref="Narrow.LaneMinWidth"/>, and below
/// <see cref="Narrow.LaneHeaderWideFrom"/> its header stacks: the badge and the title (which trims), then the mode switch,
/// then the spend, then the run line and Show details. The same elements move (Tab order and access keys unchanged); the
/// wide header is the XAML as drawn. Instant: a resize is not a motion moment.
/// </summary>
public sealed partial class LaneView
{
    private bool _headerNarrow;

    /// <summary>Row, column and span of each header part: as drawn (wide) and stacked (narrow).</summary>
    private (FrameworkElement Part, (int Row, int Column, int Span) Wide, (int Row, int Column, int Span) Narrow)[] HeaderParts() =>
    [
        (LaneTitle, (0, 1, 1), (0, 1, 4)),
        (RanOnItsOwnText, (0, 2, 1), (1, 0, 5)),
        (ModeSwitch, (0, 2, 1), (1, 0, 5)),
        (SpendFigures, (0, 4, 1), (2, 0, 5)),
        (ProgressGrid, (1, 0, 4), (3, 0, 5)),
        (SpendDetailsSlot, (1, 4, 1), (4, 0, 5)),
    ];

    private void SetUpNarrow()
    {
        Narrow.KeepWidth(ColumnsScroller, ColumnsContent, Narrow.LaneMinWidth);
        Narrow.KeepWidth(NoFeatureScroller, NoFeatureColumns, Narrow.LaneMinWidth);
        LaneCard.SizeChanged += (_, e) => PlaceHeader(e.NewSize.Width);
    }

    private void PlaceHeader(double width)
    {
        var narrow = width > 0 && width < Narrow.LaneHeaderWideFrom;
        if (narrow == _headerNarrow)
            return;
        _headerNarrow = narrow;
        while (HeaderGrid.RowDefinitions.Count < (narrow ? 5 : 2))
            HeaderGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        while (HeaderGrid.RowDefinitions.Count > (narrow ? 5 : 2))
            HeaderGrid.RowDefinitions.RemoveAt(HeaderGrid.RowDefinitions.Count - 1);
        // Stacked, the title takes the row's width after the badge (and trims); as drawn, it is as wide as it needs.
        HeaderGrid.ColumnDefinitions[1].Width = narrow ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        foreach (var (part, wide, stacked) in HeaderParts())
        {
            var (row, column, span) = narrow ? stacked : wide;
            Grid.SetRow(part, row);
            Grid.SetColumn(part, column);
            Grid.SetColumnSpan(part, span);
        }
        // The figures sit at the right as drawn; stacked they start each row at the left, under the switch.
        SpendFigures.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        SpendDetailsSlot.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
    }
}
