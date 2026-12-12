using Kodemancer.App.Platform;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Kodemancer.App.Views;

/// <summary>M3-22h: a step's, a proof's or a goal's mark (<see cref="StepMark"/>); still under reduced motion.</summary>
public sealed partial class StepMarkView : UserControl
{
    public static readonly DependencyProperty MarkProperty = DependencyProperty.Register(
        nameof(Mark), typeof(StepMark), typeof(StepMarkView), new PropertyMetadata(StepMark.Waiting, OnMarkChanged));

    public static readonly DependencyProperty StillProperty = DependencyProperty.Register(
        nameof(Still), typeof(bool), typeof(StepMarkView), new PropertyMetadata(false));

    public StepMarkView()
    {
        Still = IsStill();
        InitializeComponent();
    }

    // Read when the row is made and on each change of its mark: a change of the reduced-motion setting shows at the next one.
    private static bool IsStill() => Gate is { } gate && (gate.Reduced || !gate.Animates);

    private static void OnMarkChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((StepMarkView)d).Still = IsStill();

    /// <summary>The window's motion gate, set once by the shell: the marks of the panel read it when they are made.</summary>
    internal static MotionGate? Gate { get; set; }

    public StepMark Mark
    {
        get => (StepMark)GetValue(MarkProperty);
        set => SetValue(MarkProperty, value);
    }

    /// <summary>Reduced motion (or a screenshot): the static ring with a dot in place of the spinner.</summary>
    public bool Still
    {
        get => (bool)GetValue(StillProperty);
        private set => SetValue(StillProperty, value);
    }
}
