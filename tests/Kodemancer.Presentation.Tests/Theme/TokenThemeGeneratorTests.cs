using System.Text.Json.Nodes;
using System.Xml.Linq;
using Kodemancer.Presentation.Theme;
using Kodemancer.Testing.Repos;

namespace Kodemancer.Presentation.Tests.Theme;

/// <summary>
/// M3-05: the theme resources come from <c>tokens.json</c> and nothing else. To regenerate after a token change, run
/// <c>KODEMANCER_REGENERATE_THEME=1 scripts/test.sh --filter "FullyQualifiedName~TokenThemeGenerator"</c>; the test then
/// writes the file and still fails once, so a regeneration is never silent.
/// </summary>
public sealed class TokenThemeGeneratorTests
{
    internal static readonly string TokensPath = FixtureRepo.SourcePath("docs/brand/identity/tokens.json");
    internal static readonly string GeneratedPath = FixtureRepo.SourcePath("src/Kodemancer.App/Themes/Tokens.xaml");

    private static string Tokens => File.ReadAllText(TokensPath);

    private static IEnumerable<XElement> Themes(XDocument xaml) =>
        xaml.Root!.Elements().Single(e => e.Name.LocalName == "ResourceDictionary.ThemeDictionaries").Elements();

    [Fact]
    public void Generate_BrandTokens_MatchesTheCommittedFile()
    {
        var generated = TokenThemeGenerator.Generate(Tokens);
        Assert.True(generated.IsSuccess, generated.IsSuccess ? null : generated.Error.ToString());

        if (Environment.GetEnvironmentVariable("KODEMANCER_REGENERATE_THEME") == "1")
        {
            File.WriteAllText(GeneratedPath, generated.Value);
            Assert.Fail($"regenerated {GeneratedPath}; run the tests again without KODEMANCER_REGENERATE_THEME");
        }

        Assert.True(File.Exists(GeneratedPath), "Themes/Tokens.xaml is missing; regenerate it");
        Assert.Equal(generated.Value, File.ReadAllText(GeneratedPath).ReplaceLineEndings("\n"));
    }

    [Fact]
    public void Generate_BrandTokens_DefinesEveryTokenInEveryTheme()
    {
        var xaml = XDocument.Parse(TokenThemeGenerator.Generate(Tokens).Value);
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var themes = Themes(xaml).ToList();

        Assert.Equal(["Default", "Light", "HighContrast"], themes.Select(t => (string)t.Attribute(x + "Key")!));
        foreach (var theme in themes)
        {
            var keys = theme.Elements().Select(e => (string)e.Attribute(x + "Key")!).ToHashSet();
            foreach (var token in TokenThemeGenerator.ColorTokens.Concat(["contentPane", "onBrand"]))
            {
                Assert.Contains(TokenThemeGenerator.KeyStem(token) + "Color", keys);
                Assert.Contains(TokenThemeGenerator.KeyStem(token) + "Brush", keys);
            }
        }
    }

    [Theory]
    [InlineData("Default", "KmBrandColor", "#FF2AD1C9")]
    [InlineData("Light", "KmBrandColor", "#FF0B6E7D")]
    [InlineData("Default", "KmBackgroundColor", "#FF0D1015")]
    [InlineData("Light", "KmTextMutedColor", "#FF4A5668")]
    [InlineData("Default", "KmOnBrandColor", "#FF0D1015")]
    [InlineData("Light", "KmOnBrandColor", "#FFFFFFFF")]
    public void Generate_BrandTokens_WritesTheTokenValue(string theme, string key, string expected)
    {
        var xaml = XDocument.Parse(TokenThemeGenerator.Generate(Tokens).Value);
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var dict = Themes(xaml).Single(t => (string)t.Attribute(x + "Key")! == theme);

        Assert.Equal(expected, dict.Elements().Single(e => (string)e.Attribute(x + "Key")! == key).Value);
    }

    [Theory]
    [InlineData("Default", "#FF11151C")] // frame 2 draws #11151B: surface at 50% over background, one step off in blue
    [InlineData("Light", "#FFFBFBFC")] // frame 5 draws #FBFBFC
    public void Generate_ContentPane_IsSurfaceHalfOverBackground(string theme, string expected)
    {
        var xaml = XDocument.Parse(TokenThemeGenerator.Generate(Tokens).Value);
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var dict = Themes(xaml).Single(t => (string)t.Attribute(x + "Key")! == theme);

        Assert.Equal(expected, dict.Elements().Single(e => (string)e.Attribute(x + "Key")! == "KmContentPaneColor").Value);
    }

    [Fact]
    public void Generate_HighContrast_UsesSystemColours()
    {
        var xaml = TokenThemeGenerator.Generate(Tokens).Value;
        var hc = xaml[xaml.IndexOf("x:Key=\"HighContrast\"", StringComparison.Ordinal)..];

        Assert.Contains("<StaticResource x:Key=\"KmTextColor\" ResourceKey=\"SystemColorWindowTextColor\" />", hc, StringComparison.Ordinal);
        Assert.DoesNotContain("#FF", hc[..hc.IndexOf("</ResourceDictionary>", StringComparison.Ordinal)], StringComparison.Ordinal);
    }

    [Fact]
    public void Generate_Fonts_PointAtTheEmbeddedFiles()
    {
        var xaml = TokenThemeGenerator.Generate(Tokens).Value;

        Assert.Contains("<FontFamily x:Key=\"KmDisplayFontFamily\">ms-appx:///Assets/Fonts/SpaceGrotesk.ttf#Space Grotesk</FontFamily>", xaml, StringComparison.Ordinal);
        Assert.Contains("<FontFamily x:Key=\"KmMonoFontFamily\">ms-appx:///Assets/Fonts/JetBrainsMono.ttf#JetBrains Mono</FontFamily>", xaml, StringComparison.Ordinal);
        foreach (var (_, _, file) in TokenThemeGenerator.FontTokens)
            Assert.True(File.Exists(FixtureRepo.SourcePath("src/Kodemancer.App/Assets/Fonts/" + file)), file);
    }

    [Theory]
    [InlineData("color", "warningSubtle", "light", "color.warningSubtle.light")]
    [InlineData("color", "brand", null, "color.brand.dark")]
    [InlineData("font", "mono", null, "font.mono.family")]
    public void Generate_MissingToken_FailsWithItsName(string group, string token, string? mode, string expected)
    {
        var json = JsonNode.Parse(Tokens)!;
        if (mode is null)
            json[group]!.AsObject().Remove(token);
        else
            json[group]![token]!.AsObject().Remove(mode);

        var generated = TokenThemeGenerator.Generate(json.ToJsonString());

        Assert.False(generated.IsSuccess);
        Assert.Equal((ThemeCodes.TokenMissing, expected), (generated.Error.Code, generated.Error.Detail));
    }

    [Theory]
    [InlineData("2AD1C9")]
    [InlineData("#2AD1C")]
    [InlineData("#GGD1C9")]
    public void Generate_BadHex_IsTokenInvalid(string value)
    {
        var json = JsonNode.Parse(Tokens)!;
        json["color"]!["brand"]!["dark"] = value;

        var generated = TokenThemeGenerator.Generate(json.ToJsonString());

        Assert.Equal(ThemeCodes.TokenInvalid, generated.Error.Code);
    }

    [Fact]
    public void Generate_NotJson_IsTokensInvalid() =>
        Assert.Equal(ThemeCodes.TokensInvalid, TokenThemeGenerator.Generate("{ nope").Error.Code);
}
