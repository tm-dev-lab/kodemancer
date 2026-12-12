using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Kodemancer.App.Views;

/// <summary>
/// M3-22f (narrow windows): a page's two panes, side by side while both keep their minimum width, one above the other
/// otherwise. Side by side it lays out like the two-column Grid it replaces: the side pane has a fixed width
/// (<see cref="SideWidth"/>) or a star share (<see cref="MainStar"/>, <see cref="SideStar"/>, <see cref="MainMaxWidth"/>),
/// the main pane takes the rest, and <see cref="Spacing"/> is the ColumnSpacing. Stacked, the main pane comes first (the
/// reading and Tab order stay the same) and the gap is the same Spacing; with <see cref="FillHeight"/> and a bounded
/// height (panes that scroll on their own and keep a bar at their foot) each gets its share of the height
/// (<see cref="MainShare"/>), otherwise each is as tall as it wants (a page that scrolls as a whole).
/// <see cref="IsStacked"/> lets a pane put its dividing edge on top instead of on its left. Layout only.
/// </summary>
public sealed partial class PaneSplit : Panel
{
    public static readonly DependencyProperty SpacingProperty = Register(nameof(Spacing), 0.0);
    public static readonly DependencyProperty SideWidthProperty = Register(nameof(SideWidth), double.NaN);
    public static readonly DependencyProperty MainStarProperty = Register(nameof(MainStar), 1.0);
    public static readonly DependencyProperty SideStarProperty = Register(nameof(SideStar), 1.0);
    public static readonly DependencyProperty MainMinWidthProperty = Register(nameof(MainMinWidth), 0.0);
    public static readonly DependencyProperty SideMinWidthProperty = Register(nameof(SideMinWidth), 0.0);
    public static readonly DependencyProperty MainMaxWidthProperty = Register(nameof(MainMaxWidth), double.PositiveInfinity);
    public static readonly DependencyProperty MainShareProperty = Register(nameof(MainShare), 0.5);
    public static readonly DependencyProperty SideAutoProperty = DependencyProperty.Register(
        nameof(SideAuto), typeof(bool), typeof(PaneSplit), new PropertyMetadata(false, OnLayoutChanged));
    public static readonly DependencyProperty FillHeightProperty = DependencyProperty.Register(
        nameof(FillHeight), typeof(bool), typeof(PaneSplit), new PropertyMetadata(false, OnLayoutChanged));
    public static readonly DependencyProperty IsStackedProperty = DependencyProperty.Register(
        nameof(IsStacked), typeof(bool), typeof(PaneSplit), new PropertyMetadata(false));

    public double Spacing { get => (double)GetValue(SpacingProperty); set => SetValue(SpacingProperty, value); }

    /// <summary>The side pane's fixed width; NaN (the default) shares the width by the two stars.</summary>
    public double SideWidth { get => (double)GetValue(SideWidthProperty); set => SetValue(SideWidthProperty, value); }

    public double MainStar { get => (double)GetValue(MainStarProperty); set => SetValue(MainStarProperty, value); }

    public double SideStar { get => (double)GetValue(SideStarProperty); set => SetValue(SideStarProperty, value); }

    /// <summary>Below this width for the main pane, the panes stack.</summary>
    public double MainMinWidth { get => (double)GetValue(MainMinWidthProperty); set => SetValue(MainMinWidthProperty, value); }

    /// <summary>Below this width for the side pane, the panes stack.</summary>
    public double SideMinWidth { get => (double)GetValue(SideMinWidthProperty); set => SetValue(SideMinWidthProperty, value); }

    /// <summary>The main pane's widest share (a star column's MaxWidth); the side pane takes what is left.</summary>
    public double MainMaxWidth { get => (double)GetValue(MainMaxWidthProperty); set => SetValue(MainMaxWidthProperty, value); }

    /// <summary>Stacked with <see cref="FillHeight"/>: the main pane's part of the height.</summary>
    public double MainShare { get => (double)GetValue(MainShareProperty); set => SetValue(MainShareProperty, value); }

    /// <summary>The side pane is as wide as it wants (an Auto column): its own width, none while it is collapsed.</summary>
    public bool SideAuto { get => (bool)GetValue(SideAutoProperty); set => SetValue(SideAutoProperty, value); }

    /// <summary>Stacked in a bounded height: share it between the panes instead of giving each its own height.</summary>
    public bool FillHeight { get => (bool)GetValue(FillHeightProperty); set => SetValue(FillHeightProperty, value); }

    /// <summary>True while the panes are one above the other (set by the panel; views read it for their dividing edge).</summary>
    public bool IsStacked { get => (bool)GetValue(IsStackedProperty); private set => SetValue(IsStackedProperty, value); }

    private static DependencyProperty Register(string name, double fallback) => DependencyProperty.Register(
        name, typeof(double), typeof(PaneSplit), new PropertyMetadata(fallback, OnLayoutChanged));

    private static void OnLayoutChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((PaneSplit)d).InvalidateMeasure();

    private double _autoSide;

    private UIElement? Main => Children.Count > 0 ? Children[0] : null;

    private UIElement? Side => Children.Count > 1 ? Children[1] : null;

    /// <summary>The two column widths side by side, and whether both keep their minimum.</summary>
    private (double Main, double Side, bool Fits) Columns(double width)
    {
        var fixedSide = SideAuto ? _autoSide : SideWidth;
        if (double.IsInfinity(width))
            return (double.PositiveInfinity, double.IsNaN(fixedSide) ? double.PositiveInfinity : fixedSide, true);
        var room = Math.Max(0, width - Spacing);
        double main, side;
        if (!double.IsNaN(fixedSide))
        {
            side = fixedSide;
            main = room - side;
        }
        else
        {
            // As a star Grid with MinWidths: the shares first, then a pane under its minimum takes it from the other.
            var stars = Math.Max(0.0001, MainStar + SideStar);
            main = Math.Min(room * MainStar / stars, MainMaxWidth);
            if (main < MainMinWidth)
                main = Math.Min(MainMinWidth, room);
            if (room - main < SideMinWidth)
                main = Math.Max(MainMinWidth, room - SideMinWidth);
            side = room - main;
        }
        return (Math.Max(0, main), Math.Max(0, side), main >= MainMinWidth && side >= SideMinWidth);
    }

    private static bool Shown(UIElement? pane) => pane is { Visibility: Visibility.Visible };

    /// <summary>Stacked in a bounded height: the main pane's height and the side pane's.</summary>
    private (double Main, double Side) Shares(double height)
    {
        var room = Math.Max(0, height - Spacing);
        var main = Math.Round(room * Math.Clamp(MainShare, 0, 1));
        return (main, room - main);
    }

    private bool Fills(double height) => FillHeight && !double.IsInfinity(height) && Shown(Main) && Shown(Side);

    protected override Size MeasureOverride(Size availableSize)
    {
        if (SideAuto)
        {
            Side?.Measure(new Size(double.PositiveInfinity, availableSize.Height));
            _autoSide = Shown(Side) ? Side?.DesiredSize.Width ?? 0 : 0;
        }
        var (mainWidth, sideWidth, fits) = Columns(availableSize.Width);
        if (IsStacked == fits)
            IsStacked = !fits;
        foreach (var other in Children.Skip(2))
            other.Measure(new Size(0, 0));
        if (fits)
        {
            Main?.Measure(new Size(mainWidth, availableSize.Height));
            Side?.Measure(new Size(sideWidth, availableSize.Height));
            var high = Math.Max(Main?.DesiredSize.Height ?? 0, Side?.DesiredSize.Height ?? 0);
            var wide = double.IsInfinity(availableSize.Width)
                ? (Main?.DesiredSize.Width ?? 0) + Spacing + (Side?.DesiredSize.Width ?? 0)
                : availableSize.Width;
            return new Size(wide, high);
        }
        if (Fills(availableSize.Height))
        {
            var (top, bottom) = Shares(availableSize.Height);
            Main?.Measure(new Size(availableSize.Width, top));
            Side?.Measure(new Size(availableSize.Width, bottom));
            return new Size(availableSize.Width, availableSize.Height);
        }
        Main?.Measure(new Size(availableSize.Width, double.PositiveInfinity));
        Side?.Measure(new Size(availableSize.Width, double.PositiveInfinity));
        var gap = Shown(Main) && Shown(Side) ? Spacing : 0;
        return new Size(availableSize.Width, (Main?.DesiredSize.Height ?? 0) + gap + (Side?.DesiredSize.Height ?? 0));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var (mainWidth, sideWidth, fits) = Columns(finalSize.Width);
        foreach (var other in Children.Skip(2))
            other.Arrange(new Rect(0, 0, 0, 0));
        if (fits)
        {
            Main?.Arrange(new Rect(0, 0, mainWidth, finalSize.Height));
            Side?.Arrange(new Rect(mainWidth + Spacing, 0, sideWidth, finalSize.Height));
            return finalSize;
        }
        if (Fills(finalSize.Height))
        {
            var (top, bottom) = Shares(finalSize.Height);
            Main?.Arrange(new Rect(0, 0, finalSize.Width, top));
            Side?.Arrange(new Rect(0, top + Spacing, finalSize.Width, bottom));
            return finalSize;
        }
        var (main, side) = (Main, Side);
        var mainHeight = main?.DesiredSize.Height ?? 0;
        var gap = Shown(main) && Shown(side) ? Spacing : 0;
        main?.Arrange(new Rect(0, 0, finalSize.Width, mainHeight));
        side?.Arrange(new Rect(0, mainHeight + gap, finalSize.Width, side.DesiredSize.Height));
        return finalSize;
    }
}
