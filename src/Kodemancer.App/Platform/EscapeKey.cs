using System.Windows.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Kodemancer.App.Platform;

/// <summary>
/// M3-16 (S11, "Panels, flyouts and dialogs"): Esc closes an open in-page panel while focus is inside it, as its own
/// Cancel would. Read on the way down (PreviewKeyDown), so the window's Esc for dialogs never sees it first. When the closed
/// part held the focus, focus goes to the first focusable element left in the panel, never to nowhere. Flyouts and the
/// window's dialogs close on Esc already (ShellWindow.Keys.cs).
/// </summary>
internal static class EscapeKey
{
    /// <summary>
    /// Esc inside <paramref name="scope"/> runs <paramref name="cancel"/> while <paramref name="isOpen"/>. When the closed part
    /// held the focus, it goes to <paramref name="landing"/> (the control that opened the part, or the first focusable element
    /// of a container), else to the first focusable element left in <paramref name="scope"/>.
    /// </summary>
    public static void Closes(UIElement scope, Func<bool> isOpen, ICommand cancel, UIElement? landing = null)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(isOpen);
        ArgumentNullException.ThrowIfNull(cancel);
        scope.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Escape || !isOpen() || !cancel.CanExecute(null) || OwnedByAPart(scope))
                return;
            e.Handled = true;
            cancel.Execute(null);
            scope.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (scope.XamlRoot is not { } root || FocusManager.GetFocusedElement(root) is not null)
                    return;
                if (landing is Control control && control.Focus(FocusState.Keyboard))
                    return;
                var target = landing is null or Control ? null : FocusManager.FindFirstFocusableElement(landing) as UIElement;
                if ((target ?? FocusManager.FindFirstFocusableElement(scope) as UIElement) is { } first)
                    first.Focus(FocusState.Keyboard);
            });
        };
    }

    /// <summary>
    /// Review F-02: an Esc that belongs to a part of the panel. Read on the way down, the panel would see it before an open
    /// drop-down (the Protocol box) and cancel the whole form, typed key included. So Esc is left alone when focus is in a
    /// combo box whose list is open, or outside the panel's tree (a popup: the drop-down's list, a menu); that part closes on it.
    /// </summary>
    private static bool OwnedByAPart(UIElement scope)
    {
        if (scope.XamlRoot is not { } root || FocusManager.GetFocusedElement(root) is not DependencyObject focused)
            return false;
        for (DependencyObject? node = focused; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is ComboBox { IsDropDownOpen: true })
                return true;
            if (ReferenceEquals(node, scope))
                return false;
        }
        return true; // not under the panel: a popup has the focus
    }
}
