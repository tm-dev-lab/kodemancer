using Kodemancer.App.Platform;
using Kodemancer.App.Views;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;

namespace Kodemancer.App;

/// <summary>
/// M3-22h (gap5): a feature's ending in the window. The window's activity and the Windows notifications are the endings'
/// seams (<see cref="IWindowActivity"/>, <see cref="ISystemNotices"/>); a screenshot or scene run gets an idle window in front
/// and no notification at all, so no scene touches Windows' notification center. The banner sits above every page; the
/// announcement before the report opens by itself is said once in the window's polite region.
/// </summary>
public sealed partial class ShellWindow
{
    private WindowActivityTracker? _activity;
    private SystemNotices? _notices;
    private EndingBannerView? _endingBanner;
    private readonly LiveAnnouncer _endingLive = new();

    /// <summary>Before the view model: the seams it is built with.</summary>
    private (IWindowActivity Window, ISystemNotices Notices) EndingSeams(LaunchOptions options, TimeProvider time)
    {
        if (options.Screenshot || Simulated(options))
            return (IdleWindow.Instance, NoSystemNotices.Instance);
        _activity = new WindowActivityTracker(this, time);
        _notices = new SystemNotices(DispatcherQueue, OnNoticeInvoked);
        return (_activity, _notices);
    }

    /// <summary>After InitializeComponent: the banner, the activity hooks, the announcement and the report's word.</summary>
    private void SetUpEndings()
    {
        _activity?.Attach(Root);
        _endingBanner = new EndingBannerView(ViewModel.Endings, _motion);
        _endingBanner.FocusLeft += FocusPrimary;
        EndingSlot.Children.Add(_endingBanner);
        ViewModel.Endings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(EndingsViewModel.Announcement))
            {
                EndingAnnouncer.Text = ViewModel.Endings.Announcement;
                _endingLive.Announce(EndingAnnouncer, ViewModel.Endings.Announcement);
            }
        };
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ShellViewModel.EndingWord))
                WriteReport();
        };
        Closed += (_, _) => _notices?.Unregister();
    }

    /// <summary>A click on a notification or its button: the window comes back to the front, then the page it names opens (only
    /// for the project that sent it).</summary>
    private void OnNoticeInvoked(string argument)
    {
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            presenter.Restore();
        Activate();
        // Review F-02: another project's notification (or an older one) only brings the window forward.
        _ = ViewModel.ActivateNotice(argument);
    }
}
