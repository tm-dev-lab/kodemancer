using Kodemancer.Presentation.Shell;

namespace Kodemancer.Presentation.Tests.Shell;

public sealed class LaunchOptionsTests
{
    [Fact]
    public void Parse_NoArguments_IsDefault() => Assert.Equal(LaunchOptions.Default, LaunchOptions.Parse([]).Value);

    [Fact]
    public void Parse_PathAndHarnessOptions_ReadsEach()
    {
        var parsed = LaunchOptions.Parse(["C:\\dev\\invoicer", "--theme", "light", "--screenshot", "--client-size", "1440x900",
            "--data-dir", "d", "--report", "r.json", "--now", "2026-12-10T14:05:00+00:00", "--hold-loading", "--reduced-motion",
            "--spend-cap", "15.00"]).Value;

        Assert.Equal("C:\\dev\\invoicer", parsed.Path);
        Assert.Equal(ThemeChoice.Light, parsed.Theme);
        Assert.True(parsed.Screenshot && parsed.HoldLoading && parsed.ReducedMotion == true);
        Assert.Equal((1440, 900), parsed.ClientSize);
        Assert.Equal(("d", "r.json", 15.00m), (parsed.DataDir, parsed.ReportFile, parsed.SpendCapUsd));
        Assert.Equal(new DateTimeOffset(2026, 12, 10, 14, 5, 0, TimeSpan.Zero), parsed.Now);
    }

    [Theory]
    [InlineData("ok")]
    [InlineData("refused")]
    [InlineData("unreachable")]
    [InlineData("credit")]
    public void Parse_SettingsScene_ReadsTheCannedAnswer_M3_15(string answer) =>
        Assert.Equal(answer, LaunchOptions.Parse(["--settings-scene", answer]).Value.SettingsScene);

    [Theory]
    [InlineData("--theme", "blue")]
    [InlineData("--theme", "1")]
    [InlineData("--client-size", "100x100")]
    [InlineData("--client-size", "wide")]
    [InlineData("--spend-cap", "-1")]
    [InlineData("--now", "yesterday")]
    [InlineData("--data-dir", "")]
    [InlineData("--unknown", "x")]
    [InlineData("--settings-scene", "maybe")]
    public void Parse_BadOption_IsInvalidArgument(string option, string value)
    {
        var parsed = LaunchOptions.Parse([option, value]);

        Assert.False(parsed.IsSuccess);
        Assert.Equal(LaunchCodes.InvalidArgument, parsed.Error.Code);
    }

    [Fact]
    public void Parse_OptionWithoutValue_IsInvalidArgument() =>
        Assert.Equal(LaunchCodes.InvalidArgument, LaunchOptions.Parse(["--theme"]).Error.Code);

    [Fact]
    public void Parse_TwoFolders_IsInvalidArgument() =>
        Assert.Equal(LaunchCodes.InvalidArgument, LaunchOptions.Parse(["a", "b"]).Error.Code);

    [Fact]
    public void PreferencesWith_CommandLineWinsOverSaved()
    {
        var saved = new AppPreferences(ThemeChoice.Light, ReducedMotion: false);

        var applied = saved.With(LaunchOptions.Default with { Theme = ThemeChoice.Dark, ReducedMotion = true });

        Assert.Equal(new AppPreferences(ThemeChoice.Dark, true), applied);
        Assert.Equal(saved, saved.With(LaunchOptions.Default));
    }
}
