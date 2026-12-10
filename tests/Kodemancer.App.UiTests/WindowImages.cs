using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Kodemancer.App.UiTests;

/// <summary>
/// Whole-window capture with PrintWindow (<c>PW_RENDERFULLCONTENT</c>) and pixel sampling. Whether it draws parts of
/// the window that are off screen, or a window wider than the desktop, is measured by <see cref="CaptureMoved"/>,
/// not assumed.
/// </summary>
internal static partial class WindowImages
{
    private const uint PrintWindowRenderFullContent = 2;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;

    public static Dictionary<string, object?> PrintWindowToFile(nint hwnd, Rectangle bounds, string path)
    {
        using var bitmap = PrintWindowBitmap(hwnd, bounds.Width, bounds.Height, out var ok);
        bitmap.Save(path, ImageFormat.Png);
        return new Dictionary<string, object?>
        {
            ["file"] = Path.GetFileName(path),
            ["printWindowReturned"] = ok,
            ["pixelSize"] = $"{bitmap.Width}x{bitmap.Height}",
            ["backdropSample"] = SampleRegion(bitmap, 0.80, 0.50),
            ["paneSample"] = SampleRegion(bitmap, 0.10, 0.90),
        };
    }

    /// <summary>Whether the window with this handle is the foreground window (active windows draw Mica).</summary>
    public static bool IsForeground(nint hwnd) => GetForegroundWindow() == hwnd;

    /// <summary>
    /// Recorded only: captures the window on screen, then moved half off the left edge of the desktop, then resized
    /// to <paramref name="oversizeWidth"/> px wide (wider than the raised desktop), compares the on-screen and the
    /// moved capture pixel by pixel, and puts the window back.
    /// </summary>
    public static Dictionary<string, object?> CaptureMoved(nint hwnd, string outDir, int oversizeWidth)
    {
        var result = new Dictionary<string, object?>();
        if (!GetWindowRect(hwnd, out var start))
        {
            result["error"] = "GetWindowRect failed";
            return result;
        }

        result["startBounds"] = Describe(start);

        // Drive ends with a real click, so the pointer hovers the Greet button; park it outside the window in both
        // positions, or the hover state alone would make the two captures differ.
        result["pointerParked"] = SetCursorPos(GetSystemMetrics(0) - 1, GetSystemMetrics(1) - 1);
        Thread.Sleep(300);
        try
        {
            using var onScreen = PrintWindowBitmap(hwnd, start.Width, start.Height, out var okOn);
            onScreen.Save(Path.Combine(outDir, "printwindow-onscreen-before-move.png"), ImageFormat.Png);
            result["onScreenPrintWindowReturned"] = okOn;

            var moved = SetWindowPos(hwnd, 0, -(start.Width / 2), start.Top, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);
            Thread.Sleep(500);
            result["moveReturned"] = moved;
            if (GetWindowRect(hwnd, out var off))
            {
                result["offScreenBounds"] = Describe(off);
                using var offScreen = PrintWindowBitmap(hwnd, off.Width, off.Height, out var okOff);
                offScreen.Save(Path.Combine(outDir, "printwindow-offscreen.png"), ImageFormat.Png);
                result["offScreenPrintWindowReturned"] = okOff;
                result["offScreenBackdropSample"] = SampleRegion(offScreen, 0.80, 0.50);
                result["offScreenPaneSample"] = SampleRegion(offScreen, 0.10, 0.90);
                result["identicalToOnScreen"] = IdenticalFraction(onScreen, offScreen, 0, onScreen.Width);
                result["identicalToOnScreenOffScreenHalf"] = IdenticalFraction(onScreen, offScreen, 0, onScreen.Width / 2);
            }

            var resized = SetWindowPos(hwnd, 0, 0, 0, oversizeWidth, start.Height, SwpNoZOrder | SwpNoActivate);
            Thread.Sleep(500);
            result["oversizeRequested"] = $"{oversizeWidth}x{start.Height}";
            result["oversizeReturned"] = resized;
            if (GetWindowRect(hwnd, out var wide))
            {
                result["oversizeBounds"] = Describe(wide);
                using var oversize = PrintWindowBitmap(hwnd, wide.Width, wide.Height, out var okWide);
                oversize.Save(Path.Combine(outDir, "printwindow-oversize.png"), ImageFormat.Png);
                result["oversizePrintWindowReturned"] = okWide;
                result["oversizeRightEdgeSample"] = SampleRegion(oversize, 0.97, 0.50);
                result["oversizePaneSample"] = SampleRegion(oversize, 0.05, 0.90);
            }
        }
        finally
        {
            result["restoreReturned"] = SetWindowPos(hwnd, 0, start.Left, start.Top, start.Width, start.Height,
                SwpNoZOrder | SwpNoActivate);
        }

        return result;
    }

    /// <summary>Average colour of a 20 x 20 square centred at the given fractions of the image (hex #RRGGBB).</summary>
    public static string SampleRegion(Bitmap bitmap, double fx, double fy)
    {
        var cx = (int)(bitmap.Width * fx);
        var cy = (int)(bitmap.Height * fy);
        long r = 0, g = 0, b = 0, n = 0;
        for (var x = Math.Max(0, cx - 10); x < Math.Min(bitmap.Width, cx + 10); x++)
        {
            for (var y = Math.Max(0, cy - 10); y < Math.Min(bitmap.Height, cy + 10); y++)
            {
                var c = bitmap.GetPixel(x, y);
                r += c.R;
                g += c.G;
                b += c.B;
                n++;
            }
        }

        return n == 0 ? "empty" : $"#{r / n:X2}{g / n:X2}{b / n:X2} at {cx},{cy}";
    }

    private static Bitmap PrintWindowBitmap(nint hwnd, int width, int height, out bool ok)
    {
        var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(bitmap);
        var hdc = graphics.GetHdc();
        ok = PrintWindow(hwnd, hdc, PrintWindowRenderFullContent);
        graphics.ReleaseHdc(hdc);
        return bitmap;
    }

    /// <summary>Share of pixels with the same RGB in columns [x0, x1) of two same-size images; null if sizes differ.</summary>
    private static double? IdenticalFraction(Bitmap a, Bitmap b, int x0, int x1)
    {
        if (a.Width != b.Width || a.Height != b.Height || x1 <= x0)
        {
            return null;
        }

        var pa = Pixels(a);
        var pb = Pixels(b);
        long same = 0, total = 0;
        for (var y = 0; y < a.Height; y++)
        {
            for (var x = x0; x < x1; x++)
            {
                var i = (y * a.Width) + x;
                if ((pa[i] & 0x00FFFFFF) == (pb[i] & 0x00FFFFFF))
                {
                    same++;
                }

                total++;
            }
        }

        return Math.Round((double)same / total, 4);
    }

    private static int[] Pixels(Bitmap bitmap)
    {
        var data = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.ReadOnly,
            PixelFormat.Format32bppArgb);
        try
        {
            var pixels = new int[bitmap.Width * bitmap.Height];
            for (var y = 0; y < bitmap.Height; y++)
            {
                Marshal.Copy(data.Scan0 + (y * data.Stride), pixels, y * bitmap.Width, bitmap.Width);
            }

            return pixels;
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    private static string Describe(NativeRect r) => $"{r.Left},{r.Top} {r.Width}x{r.Height}";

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

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PrintWindow(nint hwnd, nint hdc, uint flags);

    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int index);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetCursorPos(int x, int y);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(nint hwnd, out NativeRect rect);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int cx, int cy, uint flags);
}
