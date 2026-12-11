using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;

namespace Kodemancer.App.Platform;

/// <summary>
/// M3-16 review F-01: the access keys (Alt, then a letter: <see cref="Presentation.Shell.KeymapText"/>) act only when no
/// dialog is up. The consent dialogs and the close dialog are layers over the page, not windows, so the page's key tips stay
/// live behind them; while one is open, Alt shows no tips and a letter does nothing. The window installs the gate once with
/// its "is a dialog open" question; every element with an <c>AccessKey</c> hands its <c>AccessKeyInvoked</c> to
/// <see cref="OnInvoked"/> (a XAML test checks that none is missing).
/// </summary>
internal static class AccessKeyGate
{
    private static Func<bool> ModalOpen { get; set; } = static () => false;

    /// <summary>Called once by the window: <paramref name="modalOpen"/> is its "is a dialog open" question.</summary>
    public static void Install(Func<bool> modalOpen)
    {
        ArgumentNullException.ThrowIfNull(modalOpen);
        ModalOpen = modalOpen;
        AccessKeyManager.IsDisplayModeEnabledChanged += (_, _) =>
        {
            if (AccessKeyManager.IsDisplayModeEnabled && ModalOpen())
                AccessKeyManager.ExitDisplayMode(); // no tips over a dialog: none of them would act
        };
    }

    /// <summary>
    /// True when the key is refused (a dialog is open): the event is then handled, so the element's own action (a button's
    /// Invoke) does not run. False leaves the event to the element.
    /// </summary>
    public static bool Refuses(AccessKeyInvokedEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (!ModalOpen())
            return false;
        args.Handled = true;
        return true;
    }

    /// <summary>The handler every access-keyed element names in XAML.</summary>
    public static void OnInvoked(UIElement sender, AccessKeyInvokedEventArgs args) => Refuses(args);
}
