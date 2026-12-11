using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;
using Kodemancer.Testing.Repos;

namespace Kodemancer.Presentation.Tests.Theme;

/// <summary>
/// M3-16: every text colour the app draws from the tokens meets WCAG 2.1 AA for normal text (4.5:1) on every fill it is drawn
/// on, in dark and light. High contrast uses Windows' own colour pairs (Tokens.xaml), so it is not computed here; the Win CI
/// high-contrast pass captures it. Disabled buttons draw muted text on the surface (no opacity over the button: M3-14
/// follow-up d), so that pair is checked too, and Tokens.xaml and Shell.xaml are read to prove the disabled look uses it.
/// </summary>
public sealed class ContrastTests
{
    private const double AaNormalText = 4.5;

    private static readonly string[] TextTokens = ["text", "textMuted", "brand", "success", "warning", "error", "info"];

    private static readonly string[] Fills =
        ["background", "surface", "surfaceRaised", "contentPane", "brandSubtle", "successSubtle", "warningSubtle", "errorSubtle", "infoSubtle"];

    public static TheoryData<string> Themes => new() { "dark", "light" };

    [Theory]
    [MemberData(nameof(Themes))]
    public void TextTokens_OnEveryFill_MeetAa(string theme)
    {
        var colors = Palette(theme);
        var failing = (
            from text in TextTokens
            from fill in Fills
            let ratio = Ratio(colors[text], colors[fill])
            where ratio < AaNormalText
            select $"{text} on {fill}: {ratio:0.00}").ToList();

        Assert.True(failing.Count == 0, $"{theme}: below 4.5:1: {string.Join("; ", failing)}");
    }

    [Theory]
    [MemberData(nameof(Themes))]
    public void OnBrand_OnTheBrandFill_MeetsAa(string theme)
    {
        var colors = Palette(theme);
        Assert.True(Ratio(colors["onBrand"], colors["brand"]) >= AaNormalText, $"{theme}: the primary button's text");
    }

    [Theory]
    [MemberData(nameof(Themes))]
    public void DisabledButton_MutedTextOnTheSurface_MeetsAa(string theme)
    {
        var colors = Palette(theme);
        Assert.True(Ratio(colors["textMuted"], colors["surface"]) >= AaNormalText, $"{theme}: a disabled button's text");
    }

    /// <summary>
    /// The filled disabled look is the pair checked above, in both themes, and GrayText in high contrast; no state dims the whole
    /// button (the subtle look dims only its content).
    /// </summary>
    [Fact]
    public void ShellButtons_Disabled_UseTheCheckedPairAndNoOpacity()
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        // The brushes sit in Tokens.xaml's theme dictionaries, beside the colours they use (a brush in another file's theme
        // dictionary could resolve its colour against the app's theme instead of the element's: review of M3-16).
        var tokens = XDocument.Load(TokenThemeGeneratorTests.GeneratedPath);
        var themes = tokens.Root!.Elements().Single(e => e.Name.LocalName == "ResourceDictionary.ThemeDictionaries").Elements().ToList();
        string ColorOf(string theme, string key) => (string)themes.Single(t => (string)t.Attribute(x + "Key")! == theme)
            .Elements().Single(e => (string)e.Attribute(x + "Key")! == key).Attribute("Color")!;

        foreach (var theme in new[] { "Default", "Light" })
        {
            Assert.Equal("{ThemeResource KmTextMutedColor}", ColorOf(theme, "KmDisabledTextBrush"));
            Assert.Equal("{ThemeResource KmSurfaceColor}", ColorOf(theme, "KmDisabledFillBrush"));
            Assert.Equal("{ThemeResource KmBorderColor}", ColorOf(theme, "KmDisabledBorderBrush"));
        }
        Assert.Equal("{ThemeResource SystemColorGrayTextColor}", ColorOf("HighContrast", "KmDisabledTextBrush"));
        Assert.Equal("{ThemeResource SystemColorWindowColor}", ColorOf("HighContrast", "KmDisabledFillBrush"));

        var xaml = XDocument.Load(FixtureRepo.SourcePath("src/Kodemancer.App/Themes/Shell.xaml"));
        Assert.DoesNotContain(xaml.Descendants(), e => ((string?)e.Attribute(x + "Key"))?.StartsWith("KmDisabled", StringComparison.Ordinal) == true);
        var disabledStates = xaml.Descendants().Where(e => e.Name.LocalName == "VisualState" && (string?)e.Attribute(x + "Name") == "Disabled").ToList();
        Assert.Equal(2, disabledStates.Count); // the filled template and the subtle one
        Assert.DoesNotContain(disabledStates.SelectMany(s => s.Descendants()), e => (string?)e.Attribute("Target") == "Root.Opacity");
        var filled = disabledStates.Single(s => s.Ancestors().Any(a => (string?)a.Attribute(x + "Key") == "KmButtonTemplate"));
        Assert.Contains(filled.Descendants(), e => (string?)e.Attribute("Target") == "ContentPresenter.Foreground"
            && (string?)e.Attribute("Value") == "{ThemeResource KmDisabledTextBrush}");
        Assert.Contains(filled.Descendants(), e => (string?)e.Attribute("Target") == "Root.Background"
            && (string?)e.Attribute("Value") == "{ThemeResource KmDisabledFillBrush}");
    }

    private static Dictionary<string, string> Palette(string theme)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(TokenThemeGeneratorTests.TokensPath));
        var colors = doc.RootElement.GetProperty("color").EnumerateObject()
            .Where(p => p.Value.ValueKind == JsonValueKind.Object && p.Value.TryGetProperty(theme, out _))
            .ToDictionary(p => p.Name, p => p.Value.GetProperty(theme).GetString()!, StringComparer.Ordinal);
        // The content pane is the surface at 50% over the background (TokenThemeGenerator); the primary's text is the
        // dark background in dark and white in light (Tokens.xaml, KmOnBrandColor).
        colors["contentPane"] = Blend(colors["surface"], colors["background"], 0.5);
        colors["onBrand"] = theme == "dark" ? colors["background"] : "#FFFFFF";
        return colors;
    }

    private static (double R, double G, double B) Rgb(string hex)
    {
        var h = hex.TrimStart('#');
        h = h.Length == 8 ? h[2..] : h;
        double C(int i) => int.Parse(h.AsSpan(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return (C(0), C(2), C(4));
    }

    private static string Blend(string top, string bottom, double alpha)
    {
        var (r1, g1, b1) = Rgb(top);
        var (r2, g2, b2) = Rgb(bottom);
        int M(double a, double b) => (int)Math.Round(a * alpha + b * (1 - alpha));
        return string.Create(CultureInfo.InvariantCulture, $"#{M(r1, r2):X2}{M(g1, g2):X2}{M(b1, b2):X2}");
    }

    private static double Luminance(string hex)
    {
        var (r, g, b) = Rgb(hex);
        static double Linear(double c)
        {
            c /= 255;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Linear(r) + 0.7152 * Linear(g) + 0.0722 * Linear(b);
    }

    /// <summary>WCAG 2.1 contrast ratio.</summary>
    private static double Ratio(string a, string b)
    {
        var (la, lb) = (Luminance(a), Luminance(b));
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }
}
