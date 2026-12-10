using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Kodemancer.App.Views;

/// <summary>
/// M3-06: the lane's seven columns as one panel (frames 2 and 5, slice S8). Every card is a child of this one panel and
/// is stacked in its column (6 px apart, in spec order), so a card that changes column keeps its element and only its
/// layout offset changes: that is what the Composition implicit offset animation slides. A Grid with Auto rows would
/// push a short card under a tall neighbour in another column. A slot (the dashed placeholder) shows only in an empty
/// column. Layout only; which column a card is in comes from the view model.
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

    private List<UIElement> CardsInOrder() =>
        Children.Where(c => !GetIsSlot(c) && c.Visibility == Visibility.Visible).OrderBy(GetOrder).ToList();

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width;
        var column = ColumnWidth(width);
        var heights = new double[ColumnCount];
        var filled = new bool[ColumnCount];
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
