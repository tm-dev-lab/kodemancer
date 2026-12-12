using System.Runtime.InteropServices;
using Kodemancer.App.Platform;
using Kodemancer.Presentation.Shell;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.UI;

namespace Kodemancer.App;

/// <summary>
/// The window's chrome: the app-drawn title bar and caption colours, the theme on the root (Mica follows the root's
/// theme, M3-01), Mica Alt with a solid fallback (and solid in screenshot mode), the window size and the scene report.
/// M3-24: the title bar's Pause is a passthrough region, so a click reaches the button instead of dragging the window.
/// </summary>
public sealed partial class ShellWindow
{
    private const int MinClientWidth = Views.Narrow.MinWindowWidth; // M3-22f: narrow windows are supported
    private const int MinClientHeight = Views.Narrow.MinWindowHeight;
    private string _backdrop = "solid";
    private string _activation = "none";
    private SizeInt32? _clientTarget;
    private RectInt32? _pauseRegion;

    private void SetUpChrome()
    {
        Title = ShellText.AppName;
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "Kodemancer.ico");
        if (File.Exists(icon))
            AppWindow.SetIcon(icon);

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBar);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Standard;

        ApplyTheme();
        _motion.Reduced = MotionCatalog.IsReduced(Motion.SystemAnimationsEnabled, ViewModel.Preferences.ReducedMotion);
        Root.ActualThemeChanged += (_, _) => ApplyCaptionColors();
        ApplyCaptionColors();
        ApplyBackdrop();
        ApplySize();
        AppWindow.Changed += (_, args) =>
        {
            if (args.DidSizeChange)
            {
                UpdateCaptionInset();
                WriteReport();
            }
        };
        UpdateCaptionInset();
        Root.SizeChanged += (_, _) => UpdateChipSlot();
        UpdateChipSlot();
        // After every layout pass (a resize, the caption inset, the chip's width, DPI, the button shown or hidden move it
        // without resizing it); the region is set again only when its physical bounds changed.
        PauseButton.LayoutUpdated += (_, _) => UpdatePauseRegion();
        PauseButton.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => UpdatePauseRegion());
        // Mica draws only while the window is active; the report says which state a capture saw (M3-01).
        Activated += (_, e) =>
        {
            // The frame can change when the window is first shown; the launch size is checked once more then.
            if (_clientTarget is not null)
            {
                FitClient();
                _clientTarget = null;
            }
            _activation = e.WindowActivationState.ToString();
            WriteReport();
        };
    }

    /// <summary>Mica Alt behind the chrome where Windows supports it; the token background otherwise and in screenshots.</summary>
    /// <summary>The theme asked for (Dark by default; M3-15 changes it from Settings at once).</summary>
    private void ApplyTheme() => Root.RequestedTheme = ViewModel.Preferences.Theme switch
    {
        ThemeChoice.Light => ElementTheme.Light,
        ThemeChoice.System => ElementTheme.Default,
        _ => ElementTheme.Dark,
    };

    private void ApplyBackdrop()
    {
        if (_options.Screenshot)
        {
            _backdrop = "solid-screenshot";
            return;
        }
        if (!MicaController.IsSupported())
        {
            _backdrop = "solid-fallback";
            return;
        }
        SystemBackdrop = new MicaBackdrop { Kind = MicaKind.BaseAlt };
        Root.Background = new SolidColorBrush(Colors.Transparent);
        _backdrop = "mica-alt";
    }

    private void ApplySize()
    {
        var scale = Scale();
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var (width, height) = _options.ClientSize ?? (1440, 900);
        if (_options.ClientSize is null)
        {
            // A first window that fits the screen with room around it, never below the minimum.
            width = Math.Max(MinClientWidth, Math.Min(width, (int)(area.Width / scale * 0.9)));
            height = Math.Max(MinClientHeight, Math.Min(height, (int)(area.Height / scale * 0.9)));
        }
        _clientTarget = new SizeInt32((int)Math.Round(width * scale), (int)Math.Round(height * scale));
        FitClient();
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = (int)Math.Round(MinClientWidth * scale);
            presenter.PreferredMinimumHeight = (int)Math.Round(MinClientHeight * scale);
        }
        var size = AppWindow.Size;
        AppWindow.Move(new PointInt32(area.X + Math.Max(0, (area.Width - size.Width) / 2), area.Y + Math.Max(0, (area.Height - size.Height) / 2)));
    }

    /// <summary>
    /// Makes the client area exactly the target. With the content extended into the title bar, ResizeClient still
    /// subtracts the caption (CI: 900 asked, 931 got), so the outer size is corrected by the measured difference.
    /// </summary>
    private void FitClient()
    {
        if (_clientTarget is not { } target)
            return;
        AppWindow.ResizeClient(target);
        var client = AppWindow.ClientSize;
        if (client.Width != target.Width || client.Height != target.Height)
        {
            var outer = AppWindow.Size;
            AppWindow.Resize(new SizeInt32(outer.Width + target.Width - client.Width, outer.Height + target.Height - client.Height));
        }
    }

    /// <summary>
    /// M3-22f (gap4 question 4): below 600 px the title bar leaves the status chip out, so the app's name, the project and the
    /// caption buttons keep their room; Pause stays (it is an action, not a status). Instant: a resize is not a moment.
    /// </summary>
    private void UpdateChipSlot()
    {
        var shown = Root.ActualWidth <= 0 || Root.ActualWidth >= Views.Narrow.ChipShownFrom;
        var visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        if (Chip.Visibility == visibility)
            return;
        Chip.Visibility = visibility;
        ChipBar.Spacing = shown ? 12 : 0; // the empty slot leaves no gap before Pause
    }

    private void UpdateCaptionInset()
    {
        var inset = AppWindow.TitleBar.RightInset / Scale();
        if (inset > 0)
            CaptionInset.Width = new GridLength(inset + 8);
    }

    /// <summary>
    /// The Pause button's bounds, in physical pixels, as the title bar's one passthrough region (WinUI 3 makes the whole bar
    /// a drag region with <c>SetTitleBar</c>); no region while the button is hidden or not laid out yet.
    /// </summary>
    private void UpdatePauseRegion()
    {
        RectInt32? region = null;
        if (PauseButton.Visibility == Visibility.Visible && PauseButton.ActualWidth > 0 && PauseButton.XamlRoot is { } root)
        {
            var scale = root.RasterizationScale;
            var bounds = PauseButton.TransformToVisual(null).TransformBounds(new Windows.Foundation.Rect(0, 0, PauseButton.ActualWidth, PauseButton.ActualHeight));
            region = new RectInt32((int)Math.Round(bounds.X * scale), (int)Math.Round(bounds.Y * scale),
                (int)Math.Round(bounds.Width * scale), (int)Math.Round(bounds.Height * scale));
        }
        if (region == _pauseRegion)
            return;
        _pauseRegion = region;
        var source = InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
        if (region is { } rect)
            source.SetRegionRects(NonClientRegionKind.Passthrough, [rect]);
        else
            source.ClearRegionRects(NonClientRegionKind.Passthrough);
    }

    /// <summary>The caption buttons take the token colours of the root's theme (they are drawn by Windows, not XAML).</summary>
    private void ApplyCaptionColors()
    {
        var bar = AppWindow.TitleBar;
        var text = TokenColor("KmTextColor");
        var muted = TokenColor("KmTextMutedColor");
        bar.ButtonBackgroundColor = Colors.Transparent;
        bar.ButtonInactiveBackgroundColor = Colors.Transparent;
        bar.ButtonForegroundColor = text;
        bar.ButtonInactiveForegroundColor = muted;
        bar.ButtonHoverForegroundColor = text;
        bar.ButtonHoverBackgroundColor = Color.FromArgb(0x14, text.R, text.G, text.B);
        bar.ButtonPressedForegroundColor = text;
        bar.ButtonPressedBackgroundColor = Color.FromArgb(0x0C, text.R, text.G, text.B);
    }

    private Color TokenColor(string key)
    {
        var theme = Root.ActualTheme == ElementTheme.Light ? "Light" : "Default";
        foreach (var dictionary in Application.Current.Resources.MergedDictionaries.SelectMany(Flatten))
        {
            if (dictionary.ThemeDictionaries.TryGetValue(theme, out var found) && found is ResourceDictionary themed
                && themed.TryGetValue(key, out var value) && value is Color color)
                return color;
        }
        return Colors.Gray;
    }

    private static IEnumerable<ResourceDictionary> Flatten(ResourceDictionary dictionary) =>
        new[] { dictionary }.Concat(dictionary.MergedDictionaries.SelectMany(Flatten));

    private double Scale() => GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;

    /// <summary>The harness's report: written on every scene change when the app was started with <c>--report</c>.</summary>
    private void WriteReport()
    {
        if (_options.ReportFile is not { } file)
            return;
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        new SceneReport(
            ViewModel.SceneState,
            ViewModel.Preferences.Theme.ToString(),
            Root.ActualTheme.ToString(),
            Application.Current.RequestedTheme.ToString(),
            _backdrop,
            Motion.SystemAnimationsEnabled,
            _motion.Reduced,
            AppWindow.ClientSize.Width,
            AppWindow.ClientSize.Height,
            AppWindow.Size.Width,
            AppWindow.Size.Height,
            GetDpiForWindow(hwnd),
            Nav.IsPaneOpen && Nav.DisplayMode == Microsoft.UI.Xaml.Controls.NavigationViewDisplayMode.Expanded ? "expanded" : "rail",
            _activation,
            ViewModel.Board.Digest,
            ViewModel.Board.ModeWord,
            ViewModel.PauseWord,
            ViewModel.Board.NoticeWord,
            ViewModel.Board.ParkedWord,
            ViewModel.RunWord,
            new Windows.UI.ViewManagement.UISettings().TextScaleFactor,
            new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast,
            _options.LiveMotion,
            ViewModel.EndingWord,
            ViewModel.Endings.NoticesSent).Write(file);
    }

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint hwnd);
}
