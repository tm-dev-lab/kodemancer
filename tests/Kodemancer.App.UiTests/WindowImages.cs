using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Kodemancer.App.UiTests;

/// <summary>
/// The capture path M3-01 chose: PrintWindow with <c>PW_RENDERFULLCONTENT</c> (draws XAML and Composition content without
/// the window being in front), cropped to the client rectangle so captures are exactly the requested client size.
/// </summary>
internal static partial class WindowImages
{
    private const uint PrintWindowRenderFullContent = 2;

    /// <summary>Captures the client area to a PNG; returns its size in pixels and whether PrintWindow succeeded.</summary>
    public static (int Width, int Height, bool Printed) CaptureClient(nint hwnd, string path)
    {
        if (!GetWindowRect(hwnd, out var window) || !GetClientRect(hwnd, out var client))
            throw new InvalidOperationException("the window's rectangles could not be read");
        var origin = new NativePoint();
        if (!ClientToScreen(hwnd, ref origin))
            throw new InvalidOperationException("the client origin could not be read");

        using var whole = new Bitmap(window.Width, window.Height, PixelFormat.Format32bppArgb);
        bool printed;
        using (var graphics = Graphics.FromImage(whole))
        {
            var hdc = graphics.GetHdc();
            printed = PrintWindow(hwnd, hdc, PrintWindowRenderFullContent);
            graphics.ReleaseHdc(hdc);
        }
        var crop = new Rectangle(origin.X - window.Left, origin.Y - window.Top, client.Width, client.Height);
        crop.Intersect(new Rectangle(0, 0, whole.Width, whole.Height));
        using var image = whole.Clone(crop, PixelFormat.Format24bppRgb);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        image.Save(path, ImageFormat.Png);
        return (image.Width, image.Height, printed);
    }

    /// <summary>Whether a capture is one flat colour (a blank render), sampled on a grid.</summary>
    public static bool IsBlank(string path)
    {
        using var image = new Bitmap(path);
        var first = image.GetPixel(0, 0);
        for (var x = 0; x < image.Width; x += Math.Max(1, image.Width / 40))
        {
            for (var y = 0; y < image.Height; y += Math.Max(1, image.Height / 40))
            {
                if (image.GetPixel(x, y) != first)
                    return false;
            }
        }
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public readonly int Width => Right - Left;

        public readonly int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PrintWindow(nint hwnd, nint hdc, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(nint hwnd, out NativeRect rect);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetClientRect(nint hwnd, out NativeRect rect);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ClientToScreen(nint hwnd, ref NativePoint point);
}
