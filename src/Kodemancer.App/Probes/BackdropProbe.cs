using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace Kodemancer.App.Probes;

/// <summary>
/// Mica Alt through <see cref="Window.SystemBackdrop"/> (the path M3-05 ships), with the solid brand
/// <c>background</c> (dark #0D1015) as the fallback when Mica is unsupported or setting it throws. Whether Mica is
/// actually drawn is read from the window captures' backdrop pixel sample, not from this API.
/// </summary>
internal static class BackdropProbe
{
    private static readonly Color Fallback = Microsoft.UI.ColorHelper.FromArgb(0xFF, 0x0D, 0x10, 0x15);

    public static Dictionary<string, object?> Apply(Window window, Panel host)
    {
        var supported = MicaController.IsSupported();
        var result = new Dictionary<string, object?>
        {
            ["micaIsSupported"] = supported,
            ["advancedEffectsEnabled"] = new UISettings().AdvancedEffectsEnabled,
        };

        try
        {
            if (supported)
            {
                window.SystemBackdrop = new MicaBackdrop { Kind = MicaKind.BaseAlt };
            }
        }
        catch (Exception ex)
        {
            result["micaError"] = $"{ex.GetType().FullName}: {ex.Message} (0x{ex.HResult:X8})";
        }

        var mica = window.SystemBackdrop is MicaBackdrop;
        if (!mica)
        {
            host.Background = new SolidColorBrush(Fallback);
        }

        result["applied"] = mica ? "MicaBackdrop BaseAlt" : "solid fallback #0D1015";
        return result;
    }

    /// <summary>
    /// Which theme the backdrop can follow: the root content's, the application's and the system's (UISettings
    /// background #000000 = dark, #FFFFFF = light). The stage alone is dark in this spike. A separate report entry, so
    /// a failure here cannot cost the backdrop entry.
    /// </summary>
    public static Dictionary<string, object?> ReadThemes(Window window)
    {
        var root = window.Content as FrameworkElement;
        var system = new UISettings().GetColorValue(UIColorType.Background);
        return new Dictionary<string, object?>
        {
            ["rootRequestedTheme"] = root?.RequestedTheme.ToString(),
            ["rootActualTheme"] = root?.ActualTheme.ToString(),
            ["applicationRequestedTheme"] = Application.Current.RequestedTheme.ToString(),
            ["systemBackgroundColor"] = $"#{system.R:X2}{system.G:X2}{system.B:X2}",
        };
    }
}
