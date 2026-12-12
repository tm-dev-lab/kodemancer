using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Kodemancer.App.Views;

/// <summary>
/// M3-22f (narrow windows): one line of texts side by side, like a horizontal StackPanel, but when they do not fit the
/// children marked <see cref="GetShrinks">Shrinks</see> give way, the last one first: each is measured narrower, so a
/// trimming text ends in an ellipsis instead of being clipped, and one left narrower than <see cref="MinShown"/> is left out
/// of the line (with its gap). Everything else keeps its own width. When everything fits it lays out exactly like that
/// StackPanel. Layout only (the title bar's project and branch, a queue row's title and detail).
/// </summary>
public sealed partial class ShrinkRow : Panel
{
    /// <summary>A shrinking child narrower than this is left out rather than shown as a sliver.</summary>
    public const double MinShown = 28;

    public static readonly DependencyProperty SpacingProperty = DependencyProperty.Register(
        nameof(Spacing), typeof(double), typeof(ShrinkRow), new PropertyMetadata(8.0, OnLayoutChanged));

    public static readonly DependencyProperty ShrinksProperty = DependencyProperty.RegisterAttached(
        "Shrinks", typeof(bool), typeof(ShrinkRow), new PropertyMetadata(false, OnChildChanged));

    private readonly Dictionary<UIElement, double> _widths = [];

    public double Spacing
    {
        get => (double)GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    public static bool GetShrinks(UIElement element) => (bool)element.GetValue(ShrinksProperty);

    public static void SetShrinks(UIElement element, bool value) => element.SetValue(ShrinksProperty, value);

    private static void OnLayoutChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((ShrinkRow)d).InvalidateMeasure();

    private static void OnChildChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is FrameworkElement { Parent: ShrinkRow row })
            row.InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        _widths.Clear();
        var shown = Children.Where(c => c.Visibility == Visibility.Visible).ToList();
        foreach (var child in shown)
        {
            child.Measure(new Size(double.PositiveInfinity, availableSize.Height));
            _widths[child] = child.DesiredSize.Width;
        }
        var total = shown.Sum(c => _widths[c]) + (Math.Max(0, shown.Count - 1) * Spacing);
        var excess = double.IsInfinity(availableSize.Width) ? 0 : total - availableSize.Width;
        for (var i = shown.Count - 1; i >= 0 && excess > 0; i--)
        {
            var child = shown[i];
            if (!GetShrinks(child))
                continue;
            var left = _widths[child] - excess;
            if (left >= MinShown)
            {
                _widths[child] = left;
                excess = 0;
            }
            else
            {
                excess -= _widths[child] + Spacing; // left out: its width and its gap come back
                _widths[child] = 0;
            }
            child.Measure(new Size(_widths[child], availableSize.Height));
        }
        var placed = shown.Where(c => _widths[c] > 0).ToList();
        var width = placed.Sum(c => _widths[c]) + (Math.Max(0, placed.Count - 1) * Spacing);
        var height = shown.Count == 0 ? 0 : shown.Max(c => c.DesiredSize.Height);
        return new Size(double.IsInfinity(availableSize.Width) ? width : Math.Min(width, availableSize.Width), height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var left = 0.0;
        foreach (var child in Children)
        {
            if (child.Visibility != Visibility.Visible || !_widths.TryGetValue(child, out var width) || width <= 0)
            {
                child.Arrange(new Rect(left, 0, 0, 0));
                continue;
            }
            child.Arrange(new Rect(left, 0, width, finalSize.Height));
            left += width + Spacing;
        }
        return finalSize;
    }
}
