using Kodemancer.Presentation.Shell;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace Kodemancer.App.Platform;

/// <summary>
/// M3-22h: what the window can tell about the person, for "the report opens by itself only on an idle Board" and "a Windows
/// notification only when the window is not in front": the window's activation (and minimized state), the focused element,
/// the open popups, a pressed pointer and the last key. Read on the UI thread only (the endings call it there).
/// </summary>
internal sealed class WindowActivityTracker(Window window, TimeProvider time) : IWindowActivity
{
    private bool _active = true;
    private bool _pressed;
    private DateTimeOffset? _lastKey;

    /// <summary>Hooks the window's activation and its root's pointer and key events (handled ones too).</summary>
    public void Attach(UIElement root)
    {
        ArgumentNullException.ThrowIfNull(root);
        window.Activated += (_, e) => _active = e.WindowActivationState != WindowActivationState.Deactivated;
        root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => _pressed = true), handledEventsToo: true);
        root.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => _pressed = false), handledEventsToo: true);
        root.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler((_, _) => _pressed = false), handledEventsToo: true);
        root.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler((_, _) => _pressed = false), handledEventsToo: true);
        root.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, _) => _lastKey = time.GetUtcNow()), handledEventsToo: true);
    }

    public WindowActivity Now()
    {
        var minimized = window.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized };
        var root = window.Content?.XamlRoot;
        var focused = root is null ? null : FocusManager.GetFocusedElement(root);
        var typing = focused is TextBox or PasswordBox or RichEditBox or AutoSuggestBox;
        var popups = root is not null && VisualTreeHelper.GetOpenPopupsForXamlRoot(root).Any(p => p.Child is not ToolTip);
        return new WindowActivity(_active && !minimized, typing, popups, _pressed, _lastKey);
    }
}
