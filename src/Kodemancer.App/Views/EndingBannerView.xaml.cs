using System.ComponentModel;
using Kodemancer.App.Platform;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace Kodemancer.App.Views;

/// <summary>
/// M3-22h: the ending banner. It Appears (fade, 6 px rise, 180 ms) when an ending comes and leaves with S10's exit (fade out,
/// 120 ms); reduced motion: 100 ms cross-fades. Announced once per ending (role status, polite); it never takes focus, but when
/// focus was inside it as it goes, focus moves on to the page. Esc inside it dismisses it. No rule lives here.
/// </summary>
public sealed partial class EndingBannerView : UserControl
{
    private readonly MotionGate _motion;
    private readonly LiveAnnouncer _live = new();
    private string? _shownKey;

    internal EndingBannerView(EndingsViewModel viewModel, MotionGate motion)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _motion = motion ?? throw new ArgumentNullException(nameof(motion));
        InitializeComponent();
        Visibility = ViewModel.HasBanner ? Visibility.Visible : Visibility.Collapsed;
        ViewModel.PropertyChanged += OnChanged;
    }

    public EndingsViewModel ViewModel { get; }

    /// <summary>Focus left with the banner: the shell puts it back on the page.</summary>
    internal event Action? FocusLeft;

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(EndingsViewModel.Banner))
            return;
        if (ViewModel.Banner is { } banner)
        {
            var fresh = banner.Key != _shownKey;
            _shownKey = banner.Key;
            Visibility = Visibility.Visible;
            if (fresh && _motion.Animates)
                Motion.Appear(this, MotionMoment.EndingBannerEnters, _motion.Reduced);
            _live.Announce(BannerTitle, banner.AutomationName);
            return;
        }
        _shownKey = null;
        _live.Announce(BannerTitle, string.Empty);
        var hadFocus = HasFocusInside();
        void Hide()
        {
            Visibility = Visibility.Collapsed;
            if (hadFocus)
                FocusLeft?.Invoke();
        }
        if (_motion.Animates)
            Motion.Disappear(this, MotionMoment.EndingBannerLeaves, _motion.Reduced, Hide);
        else
            Hide();
    }

    private bool HasFocusInside()
    {
        if (XamlRoot is null || FocusManager.GetFocusedElement(XamlRoot) is not DependencyObject focused)
            return false;
        for (var node = focused; node is not null; node = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(node))
        {
            if (ReferenceEquals(node, this))
                return true;
        }
        return false;
    }

    /// <summary>Esc while focus is inside the banner: Dismiss (the page's own Esc does not see it).</summary>
    private void OnBannerKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Escape || !ViewModel.HasBanner)
            return;
        ViewModel.DismissCommand.Execute(null);
        e.Handled = true;
    }

    /// <summary>A status (role status): a UserControl has no peer of its own.</summary>
    protected override AutomationPeer OnCreateAutomationPeer() => new BannerPeer(this);

    private sealed partial class BannerPeer(EndingBannerView owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.StatusBar;

        protected override string GetNameCore() => owner.ViewModel.Banner?.AutomationName ?? string.Empty;

        protected override string GetClassNameCore() => nameof(EndingBannerView);
    }
}
