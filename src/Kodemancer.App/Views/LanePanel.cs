using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Kodemancer.App.Views;

/// <summary>
/// M3-06: the lane's seven columns as one panel (frames 2 and 5, slice S8). Every card is a child of this one panel and
/// is stacked in its column (6 px apart, in spec order), so a card that changes column keeps its element and only its
/// layout offset changes: that is what the Composition implicit offset animation slides. A Grid with Auto rows would
/// push a short card under a tall neighbour in another column. A slot (the dashed placeholder) shows only in an empty
/// column. Layout only; which column a card is in comes from the view model. M3-22h: a child with a <see cref="SpanProperty"/>
/// above 1 (the final-check panel over Ideas to Reviewing) sits at the top of its columns; their cards (a fix in Building)
/// stack below it, and their slots hide.
/// </summary>
public sealed partial class LanePanel : Panel
{
    public const int ColumnCount = 7;
    public const double ColumnGap = 8;
    public const double CardGap = 6;

    public static readonly DependencyProperty ColumnProperty = DependencyProperty.RegisterAttached(
        "Column", typeof(int), typeof(LanePanel), new PropertyMetadata(0, OnPlacementChanged));

    public static readonly DependencyProperty OrderProperty = DependencyProperty.RegisterAttached(
        "Order", typeof(int), typeof(LanePanel), new PropertyMetadata(0, OnPlacementChanged));

    public static readonly DependencyProperty IsSlotProperty = DependencyProperty.RegisterAttached(
        "IsSlot", typeof(bool), typeof(LanePanel), new PropertyMetadata(false, OnPlacementChanged));

    public static readonly DependencyProperty SpanProperty = DependencyProperty.RegisterAttached(
        "Span", typeof(int), typeof(LanePanel), new PropertyMetadata(1, OnPlacementChanged));

    public static int GetSpan(UIElement element) => (int)element.GetValue(SpanProperty);

    public static void SetSpan(UIElement element, int value) => element.SetValue(SpanProperty, value);

    public static int GetColumn(UIElement element) => (int)element.GetValue(ColumnProperty);

    public static void SetColumn(UIElement element, int value) => element.SetValue(ColumnProperty, value);

    public static int GetOrder(UIElement element) => (int)element.GetValue(OrderProperty);

    public static void SetOrder(UIElement element, int value) => element.SetValue(OrderProperty, value);

    public static bool GetIsSlot(UIElement element) => (bool)element.GetValue(IsSlotProperty);

    public static void SetIsSlot(UIElement element, bool value) => element.SetValue(IsSlotProperty, value);

    private static void OnPlacementChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is FrameworkElement { Parent: LanePanel panel })
            panel.InvalidateMeasure();
    }

    private static double ColumnWidth(double width) => Math.Max(0, (width - (ColumnGap * (ColumnCount - 1))) / ColumnCount);

    private static int ColumnOf(UIElement element) => Math.Clamp(GetColumn(element), 0, ColumnCount - 1);

    private static int SpanOf(UIElement element) => Math.Clamp(GetSpan(element), 1, ColumnCount - ColumnOf(element));

    private List<UIElement> CardsInOrder() =>
        Children.Where(c => !GetIsSlot(c) && GetSpan(c) <= 1 && c.Visibility == Visibility.Visible).OrderBy(GetOrder).ToList();

    private IEnumerable<UIElement> Spanning() => Children.Where(c => !GetIsSlot(c) && GetSpan(c) > 1 && c.Visibility == Visibility.Visible);

    /// <summary>The spanning children first: each fills the top of its columns, which then count as filled.</summary>
    private void PlaceSpanning(double column, double[] heights, bool[] filled, bool arrange)
    {
        foreach (var wide in Spanning())
        {
            var first = ColumnOf(wide);
            var span = SpanOf(wide);
            var width = (column * span) + (ColumnGap * (span - 1));
            if (arrange)
                wide.Arrange(new Rect(first * (column + ColumnGap), heights.Skip(first).Take(span).Max(), width, wide.DesiredSize.Height));
            else
                wide.Measure(new Size(width, double.PositiveInfinity));
            var bottom = heights.Skip(first).Take(span).Max() + wide.DesiredSize.Height;
            for (var c = first; c < first + span; c++)
            {
                heights[c] = bottom;
                filled[c] = true;
            }
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width;
        var column = ColumnWidth(width);
        var heights = new double[ColumnCount];
        var filled = new bool[ColumnCount];
        PlaceSpanning(column, heights, filled, arrange: false);
        foreach (var card in CardsInOrder())
        {
            card.Measure(new Size(column, double.PositiveInfinity));
            var c = ColumnOf(card);
            heights[c] += (filled[c] ? CardGap : 0) + card.DesiredSize.Height;
            filled[c] = true;
        }
        foreach (var slot in Children.Where(c => GetIsSlot(c) && c.Visibility == Visibility.Visible))
        {
            slot.Measure(new Size(column, double.PositiveInfinity));
            var c = ColumnOf(slot);
            if (!filled[c])
                heights[c] = Math.Max(heights[c], slot.DesiredSize.Height);
        }
        return new Size(width, heights.Max());
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var column = ColumnWidth(finalSize.Width);
        var top = new double[ColumnCount];
        var filled = new bool[ColumnCount];
        PlaceSpanning(column, top, filled, arrange: true);
        foreach (var card in CardsInOrder())
        {
            var c = ColumnOf(card);
            if (filled[c])
                top[c] += CardGap;
            card.Arrange(new Rect(c * (column + ColumnGap), top[c], column, card.DesiredSize.Height));
            top[c] += card.DesiredSize.Height;
            filled[c] = true;
        }
        foreach (var slot in Children.Where(c => GetIsSlot(c) && c.Visibility == Visibility.Visible))
        {
            var c = ColumnOf(slot);
            // A slot under a card would show through its corners: an occupied column gets none.
            slot.Arrange(filled[c] ? new Rect(c * (column + ColumnGap), 0, 0, 0) : new Rect(c * (column + ColumnGap), 0, column, slot.DesiredSize.Height));
        }
        return finalSize;
    }
}
