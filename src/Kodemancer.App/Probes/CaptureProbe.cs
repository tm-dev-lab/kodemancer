using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Kodemancer.App.Probes;

/// <summary>
/// In-app capture: <see cref="RenderTargetBitmap"/> of an element, encoded to PNG. It renders the XAML tree at its
/// layout size whatever the screen size, but draws neither the Mica backdrop nor the system chrome.
/// </summary>
internal static class CaptureProbe
{
    /// <summary>
    /// Renders <paramref name="element"/>; with a size, asks RenderTargetBitmap for that pixel size. The first CI run
    /// rendered a 1440 x 900 stage as 1416 x 900, so the element's and XamlRoot's sizes are reported next to it.
    /// </summary>
    public static async Task<object?> RenderAsync(UIElement element, string path, int width = 0, int height = 0)
    {
        var bitmap = new RenderTargetBitmap();
        if (width > 0 && height > 0)
        {
            await bitmap.RenderAsync(element, width, height);
        }
        else
        {
            await bitmap.RenderAsync(element);
        }

        var pixels = (await bitmap.GetPixelsAsync()).ToArray();

        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, pixels);
        await encoder.FlushAsync();

        var png = new byte[stream.Size];
        using (var reader = new DataReader(stream.GetInputStreamAt(0)))
        {
            await reader.LoadAsync((uint)stream.Size);
            reader.ReadBytes(png);
        }

        await File.WriteAllBytesAsync(path, png);
        return new Dictionary<string, object?>
        {
            ["file"] = Path.GetFileName(path),
            ["requestedSize"] = width > 0 ? $"{width}x{height}" : "layout",
            ["pixelSize"] = $"{bitmap.PixelWidth}x{bitmap.PixelHeight}",
            ["elementActualSize"] = $"{element.ActualSize.X}x{element.ActualSize.Y}",
            ["xamlRootSize"] = element.XamlRoot is { } root ? $"{root.Size.Width}x{root.Size.Height}" : null,
            ["bytes"] = png.Length,
        };
    }
}
