using System.ComponentModel;
using Kodemancer.App.Platform;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml.Controls;

namespace Kodemancer.App.Views;

/// <summary>
/// M3-11: the shell's slot for the host-setup page. It holds the page of the step the shell opened
/// (<see cref="ShellViewModel.HostSetup"/>) and swaps it when another step opens; the new request card Appears.
/// </summary>
public sealed partial class HostSetupView : UserControl
{
    private readonly ShellViewModel _shell;
    private readonly MotionGate _motion;
    private HostSetupPage? _page;

    internal HostSetupView(ShellViewModel shell, MotionGate motion)
    {
        _shell = shell ?? throw new ArgumentNullException(nameof(shell));
        _motion = motion ?? throw new ArgumentNullException(nameof(motion));
        _shell.PropertyChanged += OnShellChanged;
        Show();
    }

    private void OnShellChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ShellViewModel.HostSetup))
            Show();
    }

    private void Show()
    {
        if (ReferenceEquals(_page?.ViewModel, _shell.HostSetup))
            return;
        _page = _shell.HostSetup is { } step ? new HostSetupPage(step, _motion) : null;
        Content = _page;
        if (_page is { } page)
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, page.Arrive);
    }

    internal void FocusPrimary() => _page?.FocusPrimary();
}
