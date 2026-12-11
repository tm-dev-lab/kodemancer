using System.Globalization;
using System.Text;
using System.Text.Json;
using Kodemancer.Core.Models;

namespace Kodemancer.Presentation.Theme;

/// <summary>
/// M3-05: writes the app's theme resources (<c>src/Kodemancer.App/Themes/Tokens.xaml</c>) from the brand's
/// <c>docs/brand/identity/tokens.json</c>. Runs and is tested on Linux; the generated file is committed and a test fails
/// when it differs from what the tokens give now. A token the app needs and the file lacks is <c>token_missing</c>
/// (no file is written), so the palette never falls back to a guess.
/// For each colour token it emits <c>Km&lt;Token&gt;Color</c> and <c>Km&lt;Token&gt;Brush</c> in the Default (dark) and Light theme
/// dictionaries, and in HighContrast the system colours (premium bar 5). It also derives the content pane
/// (<c>surface</c> at 50% over <c>background</c>, measured on frames 2 and 5) and maps the WinUI resources the shell
/// restyles (navigation pane, content area, selection, text) onto the tokens.
/// </summary>
public static class TokenThemeGenerator
{
    /// <summary>The colour tokens the app uses; each needs a <c>light</c> and a <c>dark</c> value.</summary>
    public static readonly IReadOnlyList<string> ColorTokens =
    [
        "brand", "brandHover", "brandSubtle", "background", "surface", "surfaceRaised", "border", "text", "textMuted",
        "success", "successSubtle", "warning", "warningSubtle", "error", "errorSubtle", "info", "infoSubtle",
    ];

    /// <summary>The font tokens the app embeds (brand guide §5).</summary>
    public static readonly IReadOnlyList<(string Token, string Key, string File)> FontTokens =
    [
        ("display", "KmDisplayFontFamily", "SpaceGrotesk.ttf"),
        ("mono", "KmMonoFontFamily", "JetBrainsMono.ttf"),
    ];

    /// <summary>High contrast: every token maps to a system colour resource, so Windows' contrast themes win.</summary>
    private static readonly Dictionary<string, string> HighContrast = new(StringComparer.Ordinal)
    {
        ["brand"] = "SystemColorHighlightColor", ["brandHover"] = "SystemColorHighlightColor",
        ["brandSubtle"] = "SystemColorWindowColor", ["background"] = "SystemColorWindowColor",
        ["surface"] = "SystemColorWindowColor", ["surfaceRaised"] = "SystemColorWindowColor",
        ["border"] = "SystemColorWindowTextColor", ["text"] = "SystemColorWindowTextColor",
        ["textMuted"] = "SystemColorWindowTextColor", ["success"] = "SystemColorWindowTextColor",
        ["successSubtle"] = "SystemColorWindowColor", ["warning"] = "SystemColorWindowTextColor",
        ["warningSubtle"] = "SystemColorWindowColor", ["error"] = "SystemColorWindowTextColor",
        ["errorSubtle"] = "SystemColorWindowColor", ["info"] = "SystemColorWindowTextColor",
        ["infoSubtle"] = "SystemColorWindowColor", ["contentPane"] = "SystemColorWindowColor",
        ["onBrand"] = "SystemColorHighlightTextColor",
    };

    /// <summary>WinUI resources the shell restyles, each to one token (key → token).</summary>
    private static readonly (string Key, string Token)[] WinUiBrushes =
    [
        ("NavigationViewContentBackground", "contentPane"),
        ("NavigationViewContentGridBorderBrush", "border"),
        ("NavigationViewItemBackgroundSelected", "brandSubtle"),
        ("NavigationViewItemBackgroundSelectedPointerOver", "brandSubtle"),
        ("NavigationViewItemBackgroundSelectedPressed", "brandSubtle"),
        ("NavigationViewSelectionIndicatorForeground", "brand"),
        ("TextFillColorPrimaryBrush", "text"),
        ("TextFillColorSecondaryBrush", "textMuted"),
    ];

    /// <summary>The disabled button's brushes: key, the token it uses in dark and light, the system colour in high contrast.</summary>
    public static readonly IReadOnlyList<(string Key, string Token, string HighContrast)> DisabledBrushes =
    [
        ("KmDisabledFillBrush", "surface", "SystemColorWindowColor"),
        ("KmDisabledBorderBrush", "border", "SystemColorGrayTextColor"),
        ("KmDisabledTextBrush", "textMuted", "SystemColorGrayTextColor"),
    ];

    private static readonly string[] TransparentBrushes =
    [
        "NavigationViewDefaultPaneBackground", "NavigationViewExpandedPaneBackground", "NavigationViewMinimalPaneBackground",
    ];

    public static Result<string, PresentationError> Generate(string tokensJson)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(tokensJson);
        }
        catch (JsonException ex)
        {
            return new PresentationError(ThemeCodes.TokensInvalid, ex.Message);
        }
        using (doc)
        {
            var dark = new Dictionary<string, string>(StringComparer.Ordinal);
            var light = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var token in ColorTokens)
            {
                foreach (var (mode, into) in new[] { ("dark", dark), ("light", light) })
                {
                    if (!TryGet(doc.RootElement, out var value, "color", token, mode))
                        return new PresentationError(ThemeCodes.TokenMissing, $"color.{token}.{mode}");
                    if (ParseHex(value) is not { } rgb)
                        return new PresentationError(ThemeCodes.TokenInvalid, $"color.{token}.{mode} = '{value}' is not #RRGGBB");
                    into[token] = rgb;
                }
            }
            var fonts = new List<(string Key, string Family, string File)>();
            foreach (var (token, key, file) in FontTokens)
            {
                if (!TryGet(doc.RootElement, out var family, "font", token, "family") || family.Length == 0)
                    return new PresentationError(ThemeCodes.TokenMissing, $"font.{token}.family");
                fonts.Add((key, family, file));
            }
            foreach (var palette in new[] { dark, light })
                palette["contentPane"] = Blend(palette["surface"], palette["background"], 0.5);
            // Text on a brand-filled button: the dark canvas on dark teal (S1), white on light teal (S6).
            dark["onBrand"] = dark["background"];
            light["onBrand"] = light["surface"];
            return Write(dark, light, fonts);
        }
    }

    private static bool TryGet(JsonElement root, out string value, params string[] path)
    {
        value = string.Empty;
        var e = root;
        foreach (var p in path)
        {
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(p, out e))
                return false;
        }
        if (e.ValueKind != JsonValueKind.String)
            return false;
        value = e.GetString()!.Trim();
        return true;
    }

    /// <summary>"#2AD1C9" → "2AD1C9" (upper case), else null.</summary>
    private static string? ParseHex(string text) =>
        text.Length == 7 && text[0] == '#' && text.Skip(1).All(Uri.IsHexDigit) ? text[1..].ToUpperInvariant() : null;

    /// <summary>
    /// <paramref name="top"/> at <paramref name="alpha"/> over <paramref name="bottom"/>, per channel, rounded to nearest. The
    /// frames' hand-picked panes (#11151B, #FBFBFC) are within one step of this in one channel.
    /// </summary>
    internal static string Blend(string top, string bottom, double alpha)
    {
        var sb = new StringBuilder(6);
        for (var i = 0; i < 6; i += 2)
        {
            var t = int.Parse(top.AsSpan(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            var b = int.Parse(bottom.AsSpan(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            sb.Append(((int)Math.Round(t * alpha + b * (1 - alpha), MidpointRounding.AwayFromZero)).ToString("X2", CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    /// <summary>"textMuted" → "KmTextMuted".</summary>
    public static string KeyStem(string token) => "Km" + char.ToUpperInvariant(token[0]) + token[1..];

    private static string Write(Dictionary<string, string> dark, Dictionary<string, string> light, List<(string Key, string Family, string File)> fonts)
    {
        var x = new StringBuilder();
        x.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n");
        x.Append("<!-- Generated by Kodemancer.Presentation.Theme.TokenThemeGenerator from docs/brand/identity/tokens.json. Do not edit:\n");
        x.Append("     change the tokens, then regenerate (see tests/Kodemancer.Presentation.Tests/Theme/TokenThemeGeneratorTests.cs). -->\n");
        x.Append("<ResourceDictionary\n    xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"\n");
        x.Append("    xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">\n");
        x.Append("    <ResourceDictionary.ThemeDictionaries>\n");
        Palette(x, "Default", dark.ToDictionary(kv => kv.Key, kv => "#FF" + kv.Value), literal: true);
        Palette(x, "Light", light.ToDictionary(kv => kv.Key, kv => "#FF" + kv.Value), literal: true);
        Palette(x, "HighContrast", HighContrast, literal: false);
        x.Append("    </ResourceDictionary.ThemeDictionaries>\n");
        foreach (var (key, family, file) in fonts)
            x.Append(CultureInfo.InvariantCulture, $"    <FontFamily x:Key=\"{key}\">ms-appx:///Assets/Fonts/{file}#{family}</FontFamily>\n");
        x.Append("</ResourceDictionary>\n");
        return x.ToString();
    }

    private static void Palette(StringBuilder x, string theme, Dictionary<string, string> colors, bool literal)
    {
        x.Append(CultureInfo.InvariantCulture, $"        <ResourceDictionary x:Key=\"{theme}\">\n");
        foreach (var token in ColorTokens.Concat(["contentPane", "onBrand"]))
        {
            var stem = KeyStem(token);
            var value = colors[token];
            x.Append(literal
                ? string.Create(CultureInfo.InvariantCulture, $"            <Color x:Key=\"{stem}Color\">{value}</Color>\n")
                : string.Create(CultureInfo.InvariantCulture, $"            <StaticResource x:Key=\"{stem}Color\" ResourceKey=\"{value}\" />\n"));
            x.Append(CultureInfo.InvariantCulture, $"            <SolidColorBrush x:Key=\"{stem}Brush\" Color=\"{{ThemeResource {stem}Color}}\" />\n");
        }
        foreach (var (key, token) in WinUiBrushes)
            x.Append(CultureInfo.InvariantCulture, $"            <SolidColorBrush x:Key=\"{key}\" Color=\"{{ThemeResource {KeyStem(token)}Color}}\" />\n");
        foreach (var key in TransparentBrushes)
            x.Append(CultureInfo.InvariantCulture, $"            <SolidColorBrush x:Key=\"{key}\" Color=\"Transparent\" />\n");
        // Hover and pressed tint for the app's buttons: the theme's text colour at 8%.
        x.Append(literal
            ? "            <SolidColorBrush x:Key=\"KmHoverOverlayBrush\" Color=\"{ThemeResource KmTextColor}\" Opacity=\"0.08\" />\n"
            : "            <SolidColorBrush x:Key=\"KmHoverOverlayBrush\" Color=\"{ThemeResource SystemColorHighlightColor}\" Opacity=\"0.3\" />\n");
        // M3-16 (M3-14 follow-up d): a disabled filled button is muted text on the surface with the border (WCAG AA, no
        // opacity); high contrast uses the system's disabled pair, GrayText on Window. Here, beside the colours, so each theme's
        // brush follows the element's theme like every other brush of this file.
        foreach (var (key, token, system) in DisabledBrushes)
        {
            x.Append(literal
                ? string.Create(CultureInfo.InvariantCulture, $"            <SolidColorBrush x:Key=\"{key}\" Color=\"{{ThemeResource {KeyStem(token)}Color}}\" />\n")
                : string.Create(CultureInfo.InvariantCulture, $"            <SolidColorBrush x:Key=\"{key}\" Color=\"{{ThemeResource {system}}}\" />\n"));
        }
        x.Append("        </ResourceDictionary>\n");
    }
}

public static class ThemeCodes
{
    public const string TokensInvalid = "tokens_invalid";
    public const string TokenMissing = "token_missing";
    public const string TokenInvalid = "token_invalid";
}
