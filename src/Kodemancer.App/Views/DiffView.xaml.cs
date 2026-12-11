using System.ComponentModel;
using Kodemancer.App.Platform;
using Kodemancer.Presentation.Review;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Kodemancer.App.Views;

/// <summary>
/// M3-12: the native diff. Draws what <see cref="ReviewViewModel"/> built off the UI thread; switching one column and side
/// by side cross-fades the rows (120 ms), a new file starts at its top, and "The changes could not be shown" is announced
/// once when it appears.
/// </summary>
public sealed partial class DiffView : UserControl
{
    private readonly MotionGate _motion;
    private readonly LiveAnnouncer _live = new();

    internal DiffView(ReviewViewModel viewModel, MotionGate motion)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _motion = motion ?? throw new ArgumentNullException(nameof(motion));
        InitializeComponent();
        ViewModel.PropertyChanged += OnViewModelChanged;
    }

    public ReviewViewModel ViewModel { get; }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ReviewViewModel.SideBySide):
                if (_motion.Animates)
                    Motion.Appear(DiffBody, MotionMoment.DiffViewSwitch, _motion.Reduced);
                break;
            case nameof(ReviewViewModel.UnifiedRows):
                RowsScroller.ChangeView(null, 0, null, disableAnimation: true);
                break;
            case nameof(ReviewViewModel.DiffState):
            case nameof(ReviewViewModel.ChangesOpen):
                // StatesA's error is announced when it appears on screen (the diff sits in the closed changes otherwise).
                _live.Announce(ChangesNotShownTitle, ViewModel.ChangesOpen && ViewModel.DiffState == DiffState.Failed ? ReviewText.ChangesNotShown : string.Empty);
                break;
        }
    }

    private void OnFileClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: int index })
            ViewModel.SelectFileCommand.Execute(index);
    }
}
