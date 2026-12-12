using System.Runtime.InteropServices;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Dispatching;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace Kodemancer.App.Platform;

/// <summary>
/// M3-22h (gap5/DeliveredToasts): one Windows notification per feature ending, through the Windows App SDK (its look is
/// Windows' own; Do not disturb and the per-app settings are Windows'). A click on it or its button comes back on the UI
/// thread with the notice's argument (<see cref="EndingDisplay.Argument"/>). Never in screenshot or scene runs: the shell gives
/// those <see cref="NoSystemNotices"/>. A notification that cannot be registered or shown is logged, never thrown.
/// </summary>
internal sealed class SystemNotices : ISystemNotices
{
    /// <summary>The notification's and its button's argument key: the value is the ending's own argument.</summary>
    public const string Key = "ending";

    private readonly DispatcherQueue _queue;
    private readonly Action<string> _invoked;
    private readonly bool _registered;

    public SystemNotices(DispatcherQueue queue, Action<string> invoked)
    {
        _queue = queue ?? throw new ArgumentNullException(nameof(queue));
        _invoked = invoked ?? throw new ArgumentNullException(nameof(invoked));
        try
        {
            if (!AppNotificationManager.IsSupported())
                return;
            // The handler goes on before Register, as the Windows App SDK asks.
            AppNotificationManager.Default.NotificationInvoked += OnInvoked;
            AppNotificationManager.Default.Register();
            _registered = true;
        }
        catch (Exception ex) when (Expected(ex))
        {
            CrashLog.Write("notices", ex); // the banner still says it; only the Windows notification is missing; the app starts
        }
    }

    public void Show(SystemNotice notice)
    {
        ArgumentNullException.ThrowIfNull(notice);
        if (!_registered)
            return;
        try
        {
            var built = new AppNotificationBuilder()
                .AddArgument(Key, notice.Argument)
                .AddText(notice.Title)
                .AddText(notice.Body)
                .AddButton(new AppNotificationButton(notice.Button).AddArgument(Key, notice.Argument))
                .BuildNotification();
            AppNotificationManager.Default.Show(built);
        }
        catch (Exception ex) when (Expected(ex))
        {
            CrashLog.Write("notice", ex);
        }
    }

    /// <summary>On a thread of the notification platform: marshalled to the window's UI thread.</summary>
    private void OnInvoked(AppNotificationManager sender, AppNotificationActivatedEventArgs args)
    {
        if (args.Arguments.TryGetValue(Key, out var argument))
            _ = _queue.TryEnqueue(() => _invoked(argument));
    }

    /// <summary>When the window closes (its Closed event, as the window's other teardown): no more clicks come to this process.</summary>
    public void Unregister()
    {
        if (!_registered)
            return;
        AppNotificationManager.Default.NotificationInvoked -= OnInvoked;
        try
        {
            AppNotificationManager.Default.Unregister();
        }
        catch (Exception ex) when (Expected(ex))
        {
            CrashLog.Write("notices", ex);
        }
    }

    /// <summary>What the notification platform can throw on a machine without it (or with it turned off): logged, never fatal.</summary>
    private static bool Expected(Exception ex) => ex is COMException or InvalidOperationException or UnauthorizedAccessException
        or ArgumentException or NotSupportedException or NotImplementedException or TypeInitializationException or DllNotFoundException
        or EntryPointNotFoundException or System.IO.FileNotFoundException;
}
