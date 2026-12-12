using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Kodemancer.App.Views;

/// <summary>
/// M3-22f (narrow windows): a horizontal row that goes on to the next line when its children no longer fit, in place of a
/// horizontal StackPanel that would clip them. When everything fits it lays out exactly like that StackPanel (one line, the
/// same spacing, each child as tall as the line so its VerticalAlignment still applies). Each child is measured with the row's
/// width, so a wrapping text longer than a whole line wraps inside it. Layout only; the order of the children (and so the
/// Tab order) never changes.
/// </summary>
public sealed partial class WrapRow : Panel
{
    public static readonly DependencyProperty SpacingProperty = DependencyProperty.Register(
        nameof(Spacing), typeof(double), typeof(WrapRow), new PropertyMetadata(8.0, OnLayoutChanged));

    public static readonly DependencyProperty LineSpacingProperty = DependencyProperty.Register(
        nameof(LineSpacing), typeof(double), typeof(WrapRow), new PropertyMetadata(4.0, OnLayoutChanged));

    /// <summary>The gap between two children on one line (a StackPanel's Spacing).</summary>
    public double Spacing
    {
        get => (double)GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    /// <summary>The gap between two lines.</summary>
    public double LineSpacing
    {
        get => (double)GetValue(LineSpacingProperty);
        set => SetValue(LineSpacingProperty, value);
    }

    private static void OnLayoutChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((WrapRow)d).InvalidateMeasure();

    private List<UIElement> Shown() => Children.Where(c => c.Visibility == Visibility.Visible).ToList();

    protected override Size MeasureOverride(Size availableSize)
    {
        var shown = Shown();
        foreach (var child in shown)
            child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
        var lines = Lines(shown, availableSize.Width);
        var width = lines.Count == 0 ? 0 : lines.Max(l => l.Width);
        var height = lines.Sum(l => l.Height) + (Math.Max(0, lines.Count - 1) * LineSpacing);
        return new Size(double.IsInfinity(availableSize.Width) ? width : Math.Min(width, availableSize.Width), height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var top = 0.0;
        foreach (var line in Lines(Shown(), finalSize.Width))
        {
            var left = 0.0;
            foreach (var child in line.Children)
            {
                child.Arrange(new Rect(left, top, child.DesiredSize.Width, line.Height));
                left += child.DesiredSize.Width + Spacing;
            }
            top += line.Height + LineSpacing;
        }
        foreach (var hidden in Children.Where(c => c.Visibility != Visibility.Visible))
            hidden.Arrange(new Rect(0, 0, 0, 0));
        return finalSize;
    }

    /// <summary>The children split into lines: a child starts a new line when it would pass the row's width (never the first of a line).</summary>
    private List<Line> Lines(List<UIElement> shown, double width)
    {
        var lines = new List<Line>();
        Line? line = null;
        foreach (var child in shown)
        {
            var size = child.DesiredSize;
            if (line is null || line.Width + Spacing + size.Width > width + 0.5)
            {
                line = new Line();
                lines.Add(line);
            }
            else
            {
                line.Width += Spacing;
            }
            line.Children.Add(child);
            line.Width += size.Width;
            line.Height = Math.Max(line.Height, size.Height);
        }
        return lines;
    }

    private sealed class Line
    {
        public List<UIElement> Children { get; } = [];

        public double Width { get; set; }

        public double Height { get; set; }
    }
}
