using System.ComponentModel;
using Kodemancer.App.Platform;
using Kodemancer.Presentation.Finish;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Kodemancer.App.Views;

/// <summary>
/// M3-39 (gap3/SameFile 1-5): the same-file question's card on the Delivery page. The differences and the per-file choices open
/// with the finish pages' rise, the steps of frame 5 resolve with Confirm's cross-fade; what an answer or Restore did is said
/// once through <see cref="LiveAnnouncer"/>. No rule lives here.
/// </summary>
public sealed partial class SameFileView : UserControl
{
    public static readonly DependencyProperty ViewModelProperty =
        DependencyProperty.Register(nameof(ViewModel), typeof(FinishViewModel), typeof(SameFileView), new PropertyMetadata(null, OnViewModelSet));

    private readonly LiveAnnouncer _live = new();

    public SameFileView()
    {
        InitializeComponent();
    }

    public FinishViewModel? ViewModel
    {
        get => (FinishViewModel?)GetValue(ViewModelProperty);
        set => SetValue(ViewModelProperty, value);
    }

    /// <summary>The window's motion preference (the host sets it once).</summary>
    internal MotionGate? Gate { get; set; }

    /// <summary>The first choice on screen: Join both where offered, else Keep mine; Go on while an answer waits.</summary>
    internal Control? Primary => JoinAllButton.Visibility == Visibility.Visible ? JoinAllButton
        : GoOnButton.Visibility == Visibility.Visible ? GoOnButton
        : UseChoicesButton.Visibility == Visibility.Visible && PerFile.Visibility == Visibility.Visible ? UseChoicesButton
        : KeepMineButton;

    private static void OnViewModelSet(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var view = (SameFileView)d;
        if (e.OldValue is FinishViewModel old)
            old.PropertyChanged -= view.OnViewModelChanged;
        if (e.NewValue is FinishViewModel now)
            now.PropertyChanged += view.OnViewModelChanged;
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (ViewModel is not { } vm)
            return;
        switch (e.PropertyName)
        {
            case nameof(FinishViewModel.DifferencesOpen) when vm.DifferencesOpen:
                Play(Differences, MotionMoment.FinishAppear);
                break;
            case nameof(FinishViewModel.PerFileOpen) when vm.PerFileOpen:
                Play(PerFile, MotionMoment.FinishAppear);
                break;
            case nameof(FinishViewModel.Delivery) when vm.Delivery is { SameFileApplying: true }:
                Play(Applying, MotionMoment.RerunResolves);
                break;
            case nameof(FinishViewModel.SameFileOutcome):
                if (vm.SameFileOutcome.Length > 0)
                    Play(OutcomeText, MotionMoment.FinishAppear);
                if (vm.Delivery is { IsSameFile: true }) // the delivered card says what Restore did
                    _live.Announce(OutcomeText, vm.SameFileOutcome);
                break;
        }
    }

    private void Play(UIElement element, MotionMoment moment)
    {
        if (Gate is { Animates: true } gate)
            Motion.Appear(element, moment, gate.Reduced);
    }
}
