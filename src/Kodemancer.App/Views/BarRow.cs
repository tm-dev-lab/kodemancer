using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Kodemancer.App.Views;

/// <summary>
/// M3-22f (narrow windows, review F1): an action bar, in place of a one-row Grid with one child per column, all Auto
/// but the one marked <see cref="GetFills">Fills</see> (the star column: a note between the buttons and Show details).
/// While the Auto children fit side by side it lays out exactly like that Grid: each child at its own width, <see
/// cref="Spacing"/> between every two columns (a collapsed child keeps its gap, as an empty Grid column does), the
/// filling child takes the rest, each child as tall as the row. When they do not fit, or leave a shown filling child
/// less than <see cref="FillMinWidth"/> (a Grid would push the last ones out of the panel, or squeeze the note), each
/// shown child goes on its own line at the bar's full width, in the same order, so a <see cref="WrapRow"/> of buttons
/// is measured with a real width and wraps. Layout only: the order of the children, and so the Tab order, never
/// changes.
/// </summary>
public sealed partial class BarRow : Panel
{
    public static readonly DependencyProperty SpacingProperty = DependencyProperty.Register(
        nameof(Spacing), typeof(double), typeof(BarRow), new PropertyMetadata(10.0, OnLayoutChanged));

    public static readonly DependencyProperty LineSpacingProperty = DependencyProperty.Register(
        nameof(LineSpacing), typeof(double), typeof(BarRow), new PropertyMetadata(8.0, OnLayoutChanged));

    public static readonly DependencyProperty FillMinWidthProperty = DependencyProperty.Register(
        nameof(FillMinWidth), typeof(double), typeof(BarRow), new PropertyMetadata(0.0, OnLayoutChanged));

    public static readonly DependencyProperty FillsProperty = DependencyProperty.RegisterAttached(
        "Fills", typeof(bool), typeof(BarRow), new PropertyMetadata(false, OnChildChanged));

    private readonly Dictionary<UIElement, double> _natural = [];
    private bool _stacked;

    /// <summary>The gap between two columns side by side (the Grid's ColumnSpacing).</summary>
    public double Spacing
    {
        get => (double)GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    /// <summary>The gap between two lines once stacked.</summary>
    public double LineSpacing
    {
        get => (double)GetValue(LineSpacingProperty);
        set => SetValue(LineSpacingProperty, value);
    }

    /// <summary>
    /// The least width a shown filling child keeps side by side (review F2: a wrapping note is never squeezed to a column of
    /// single letters); with less, the bar stacks. 0 for a note that trims. Each bar's value stays under the room its note has
    /// at a 1024 px window, so the wide layout does not change.
    /// </summary>
    public double FillMinWidth
    {
        get => (double)GetValue(FillMinWidthProperty);
        set => SetValue(FillMinWidthProperty, value);
    }

    public static bool GetFills(UIElement element) => (bool)element.GetValue(FillsProperty);

    public static void SetFills(UIElement element, bool value) => element.SetValue(FillsProperty, value);

    private static void OnLayoutChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((BarRow)d).InvalidateMeasure();

    private static void OnChildChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is FrameworkElement { Parent: BarRow bar })
            bar.InvalidateMeasure();
    }

    private static bool Shown(UIElement child) => child.Visibility == Visibility.Visible;

    /// <summary>The Auto columns' widths and their gaps: what the row needs before the filling child gets any room.</summary>
    private double FixedWidth() =>
        Children.Where(c => !GetFills(c)).Sum(c => _natural.GetValueOrDefault(c)) + (Math.Max(0, Children.Count - 1) * Spacing);

    protected override Size MeasureOverride(Size availableSize)
    {
        _natural.Clear();
        foreach (var child in Children.Where(c => !GetFills(c)))
        {
            child.Measure(new Size(double.PositiveInfinity, availableSize.Height));
            _natural[child] = Shown(child) ? child.DesiredSize.Width : 0;
        }
        var fixedWidth = FixedWidth();
        var fillRoom = Children.Any(c => GetFills(c) && Shown(c)) ? FillMinWidth : 0;
        _stacked = !double.IsInfinity(availableSize.Width) && fixedWidth + fillRoom > availableSize.Width + 0.5;
        if (_stacked)
        {
            var height = 0.0;
            var lines = 0;
            foreach (var child in Children)
            {
                child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
                if (!Shown(child))
                    continue;
                height += child.DesiredSize.Height;
                lines++;
            }
            return new Size(availableSize.Width, height + (Math.Max(0, lines - 1) * LineSpacing));
        }
        var rest = double.IsInfinity(availableSize.Width) ? double.PositiveInfinity : Math.Max(0, availableSize.Width - fixedWidth);
        var tallest = 0.0;
        var fillWidth = 0.0;
        foreach (var child in Children)
        {
            if (GetFills(child))
            {
                child.Measure(new Size(rest, availableSize.Height));
                fillWidth = Math.Max(fillWidth, child.DesiredSize.Width);
            }
            if (Shown(child))
                tallest = Math.Max(tallest, child.DesiredSize.Height);
        }
        return new Size(fixedWidth + fillWidth, tallest);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (_stacked)
        {
            var top = 0.0;
            foreach (var child in Children)
            {
                if (!Shown(child))
                {
                    child.Arrange(new Rect(0, 0, 0, 0));
                    continue;
                }
                child.Arrange(new Rect(0, top, finalSize.Width, child.DesiredSize.Height));
                top += child.DesiredSize.Height + LineSpacing;
            }
            return finalSize;
        }
        var fill = Math.Max(0, finalSize.Width - FixedWidth());
        var left = 0.0;
        foreach (var child in Children)
        {
            var width = GetFills(child) ? fill : _natural.GetValueOrDefault(child);
            child.Arrange(Shown(child) ? new Rect(left, 0, width, finalSize.Height) : new Rect(0, 0, 0, 0));
            left += width + Spacing;
        }
        return finalSize;
    }
}
