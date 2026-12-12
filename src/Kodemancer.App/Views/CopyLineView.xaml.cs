using System.ComponentModel;
using Kodemancer.App.Platform;
using Kodemancer.Presentation.Finish;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Kodemancer.App.Views;

/// <summary>
/// M3-22i: one copyable command of "Try it". Copy runs the line's own command (clipboard only); the label cross-fades
/// (<see cref="MotionMoment.KeyStateChanges"/>, 120 ms; reduced motion 100 ms) when it turns to "Copied" and back. No rule lives here.
/// </summary>
public sealed partial class CopyLineView : UserControl
{
    public static readonly DependencyProperty LineProperty = DependencyProperty.Register(
        nameof(Line), typeof(CopyLine), typeof(CopyLineView), new PropertyMetadata(null, OnLineChanged));

    public static readonly DependencyProperty CopiedProperty = DependencyProperty.Register(
        nameof(Copied), typeof(bool), typeof(CopyLineView), new PropertyMetadata(false));

    public CopyLineView() => InitializeComponent();

    /// <summary>The window's motion gate, set once by the shell (as <see cref="StepMarkView.Gate"/>).</summary>
    internal static MotionGate? Gate { get; set; }

    public CopyLine? Line
    {
        get => (CopyLine?)GetValue(LineProperty);
        set => SetValue(LineProperty, value);
    }

    /// <summary>The line's Copied, mirrored here so the label and its glyph follow it.</summary>
    public bool Copied
    {
        get => (bool)GetValue(CopiedProperty);
        private set => SetValue(CopiedProperty, value);
    }

    private static void OnLineChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var view = (CopyLineView)d;
        if (e.OldValue is CopyLine old)
            old.PropertyChanged -= view.OnCopiedChanged;
        if (e.NewValue is CopyLine now)
            now.PropertyChanged += view.OnCopiedChanged;
        view.Copied = (e.NewValue as CopyLine)?.Copied == true;
    }

    private void OnCopiedChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(CopyLine.Copied) || sender is not CopyLine line)
            return;
        Copied = line.Copied;
        if (Gate is { Animates: true } gate)
        {
            Motion.Appear(CopyLabel, MotionMoment.KeyStateChanges, gate.Reduced);
            Motion.Appear(CopyIcon, MotionMoment.KeyStateChanges, gate.Reduced);
        }
    }

    private void OnCopyClick(object sender, RoutedEventArgs e) => Line?.CopyCommand.Execute(null);
}
