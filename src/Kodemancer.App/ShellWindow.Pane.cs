using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Kodemancer.App;

/// <summary>
/// M3-22d (gap4/SidebarOverlay): below the expanded width the navigation pane opens over the page. The theme's pane brushes are
/// transparent (Mica shows through the docked pane and the rail), so the open overlay gets its own solid raised surface, a border
/// on its right and a shadow; the page never shows through it. The rail and the docked pane stay as they are.
/// </summary>
public sealed partial class ShellWindow
{
    private Grid? _paneRoot;
    private SplitView? _split;
    private Brush? _paneBackground;
    private Button? _toggle;
    private readonly ThemeShadow _paneShadow = new();

    /// <summary>Called on every pane or display-mode change; runs after the navigation view's own visual states.</summary>
    private void StylePane() =>
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, ApplyPaneSurface);

    private void ApplyPaneSurface()
    {
        _split ??= Find<SplitView>(Nav, "RootSplitView");
        _paneRoot ??= _split is null ? null : Find<Grid>(_split, "PaneRoot");
        _toggle ??= Find<Button>(Nav, "TogglePaneButton");
        if (_toggle is not null) // the menu button says what it does (Narrator)
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_toggle, Nav.IsPaneOpen ? ShellText.CloseNavigation : ShellText.OpenNavigation);
        if (_split is null || _paneRoot is null)
            return; // the template is not applied yet; the next change styles it
        _paneBackground ??= _split.PaneBackground;
        var overlay = Nav.IsPaneOpen && Nav.DisplayMode != NavigationViewDisplayMode.Expanded;
        if (overlay)
        {
            _split.PaneBackground = PaneSurfaceSource.Background;
            _paneRoot.BorderBrush = PaneSurfaceSource.BorderBrush;
            _paneRoot.BorderThickness = new Thickness(0, 0, 1, 0);
            _paneRoot.Shadow = _paneShadow;
            _paneRoot.Translation = new System.Numerics.Vector3(0, 0, 32);
        }
        else
        {
            _split.PaneBackground = _paneBackground;
            _paneRoot.BorderThickness = new Thickness(0);
            _paneRoot.Shadow = null;
            _paneRoot.Translation = System.Numerics.Vector3.Zero;
        }
    }

    private static T? Find<T>(DependencyObject root, string name) where T : FrameworkElement
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match && match.Name == name)
                return match;
            if (Find<T>(child, name) is { } deeper)
                return deeper;
        }
        return null;
    }
}
