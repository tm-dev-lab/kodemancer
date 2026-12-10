using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;
using Windows.UI.ViewManagement;

namespace Kodemancer.App.Probes;

/// <summary>Where the spike runs: OS, session, motion and transparency settings.</summary>
internal static class EnvironmentProbe
{
    public static Dictionary<string, object?> Read()
    {
        var ui = new UISettings();
        using var process = Process.GetCurrentProcess();
        return new Dictionary<string, object?>
        {
            ["os"] = Environment.OSVersion.VersionString,
            ["processArchitecture"] = RuntimeInformation.ProcessArchitecture.ToString(),
            ["dotnet"] = RuntimeInformation.FrameworkDescription,
            ["winUiProjection"] = typeof(Window).Assembly.GetName().Version?.ToString(),
            ["userInteractive"] = Environment.UserInteractive,
            ["sessionId"] = process.SessionId,
            ["animationsEnabled"] = ui.AnimationsEnabled,
            ["advancedEffectsEnabled"] = ui.AdvancedEffectsEnabled,
        };
    }
}

/// <summary>Screen and window sizes, and the attempt to give the window a 1440 x 900 client area.</summary>
internal static partial class WindowProbe
{
    public static Dictionary<string, object?> Read(Window window)
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
        var app = window.AppWindow;
        var area = DisplayArea.GetFromWindowId(app.Id, DisplayAreaFallback.Primary);
        return new Dictionary<string, object?>
        {
            ["screenPx"] = $"{GetSystemMetrics(0)}x{GetSystemMetrics(1)}",
            ["virtualScreenPx"] = $"{GetSystemMetrics(78)}x{GetSystemMetrics(79)}",
            ["displayOuterBounds"] = Describe(area.OuterBounds),
            ["displayWorkArea"] = Describe(area.WorkArea),
            ["windowPosition"] = $"{app.Position.X},{app.Position.Y}",
            ["windowSize"] = $"{app.Size.Width}x{app.Size.Height}",
            ["clientSize"] = $"{app.ClientSize.Width}x{app.ClientSize.Height}",
            ["dpi"] = GetDpiForWindow(hwnd),
            ["rasterizationScale"] = window.Content?.XamlRoot?.RasterizationScale,
        };
    }

    public static Dictionary<string, object?> MoveAndResizeClient(Window window, int width, int height)
    {
        window.AppWindow.Move(new PointInt32(0, 0));
        window.AppWindow.ResizeClient(new SizeInt32(width, height));
        return new Dictionary<string, object?> { ["requestedClientSize"] = $"{width}x{height}" };
    }

    private static string Describe(RectInt32 r) => $"{r.X},{r.Y} {r.Width}x{r.Height}";

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int index);

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint hwnd);
}
