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

    /// <summary>M3-16: screenshot mode with its motion kept (the harness's reduced- and full-motion captures); off by default.</summary>
    [Fact]
    public void Parse_LiveMotion_KeepsScreenshotAndTurnsMotionOn()
    {
        var parsed = LaunchOptions.Parse(["--screenshot", "--live-motion"]).Value;

        Assert.True(parsed.Screenshot && parsed.LiveMotion);
        Assert.False(LaunchOptions.Parse(["--screenshot"]).Value.LiveMotion);
    }

    [Theory]
    [InlineData("ok")]
    [InlineData("refused")]
    [InlineData("unreachable")]
    [InlineData("credit")]
    public void Parse_SettingsScene_ReadsTheCannedAnswer_M3_15(string answer) =>
        Assert.Equal(answer, LaunchOptions.Parse(["--screenshot", "--settings-scene", answer]).Value.SettingsScene);

    [Theory]
    [InlineData("off")]
    [InlineData("hold")]
    [InlineData("ask")]
    [InlineData("ask-composite")]
    public void Parse_Runs_ReadsTheWord_M3_28(string word) =>
        Assert.Equal(word, LaunchOptions.Parse(["--data-dir", "scene-data", "--runs", word]).Value.RunsInForce);

    /// <summary>M3-28: a screenshot run never hosts a real run unless a scene asks for the simulated one.</summary>
    [Fact]
    public void RunsInForce_ScreenshotWithoutRuns_IsOff_OtherwiseTheRealOne()
    {
        Assert.Equal("off", LaunchOptions.Parse(["--screenshot"]).Value.RunsInForce);
        Assert.Equal("hold", LaunchOptions.Parse(["--screenshot", "--runs", "hold"]).Value.RunsInForce);
        Assert.Null(LaunchOptions.Parse([]).Value.RunsInForce);
    }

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
    [InlineData("--runs", "real")]
    [InlineData("--intake", "real")]
    [InlineData("--ending", "won")]
    [InlineData("--ending", "delivered@conversation")]
    [InlineData("--working", "planner")]
    [InlineData("--working", "")]
    public void Parse_BadOption_IsInvalidArgument(string option, string value)
    {
        var parsed = LaunchOptions.Parse([option, value]);

        Assert.False(parsed.IsSuccess);
        Assert.Equal(LaunchCodes.InvalidArgument, parsed.Error.Code);
    }

    /// <summary>Review note 4 (M3-28): the scene switches never run against a user's own data folder.</summary>
    [Theory]
    [InlineData("--runs", "hold")]
    [InlineData("--runs", "ask")]
    [InlineData("--runs", "ask-composite")]
    [InlineData("--planner", "hold")]
    [InlineData("--settings-scene", "ok")]
    [InlineData("--intake", "hold")]
    [InlineData("--intake", "none")]
    [InlineData("--ending", "delivered@board")]
    [InlineData("--ending", "gap")]
    [InlineData("--working", "builder")]
    [InlineData("--working", "reviewer")]
    [InlineData("--working", "testing")]
    public void Parse_SceneSwitch_WithoutScreenshotOrDataDir_IsInvalidArgument(string option, string value)
    {
        Assert.Equal(LaunchCodes.InvalidArgument, LaunchOptions.Parse([option, value]).Error.Code);
        Assert.True(LaunchOptions.Parse(["--screenshot", option, value]).IsSuccess);
        Assert.True(LaunchOptions.Parse([option, value, "--data-dir", "scene-data"]).IsSuccess);
    }

    /// <summary>M3-22h scenes: the ending a scene raises, kept as given.</summary>
    [Theory]
    [InlineData("delivered")]
    [InlineData("gap@board")]
    [InlineData("held")]
    [InlineData("waits")]
    public void Parse_Ending_ReadsTheScene(string ending) =>
        Assert.Equal(ending, LaunchOptions.Parse(["--screenshot", "--ending", ending]).Value.Ending);

    /// <summary>M3-22j scenes: who the scene says is working, kept as given.</summary>
    [Theory]
    [InlineData("builder")]
    [InlineData("reviewer")]
    [InlineData("testing")]
    public void Parse_Working_ReadsTheScene(string working) =>
        Assert.Equal(working, LaunchOptions.Parse(["--screenshot", "--working", working]).Value.Working);

    [Fact]
    public void Parse_RunsOff_Alone_IsAccepted() => Assert.Equal("off", LaunchOptions.Parse(["--runs", "off"]).Value.RunsInForce);

    /// <summary>M3-23: no scene can start a real analysis; the app itself uses the real one.</summary>
    [Fact]
    public void IntakeInForce_ScreenshotWithoutChoice_IsTheHeldScript()
    {
        Assert.Equal("hold", LaunchOptions.Parse(["--screenshot"]).Value.IntakeInForce);
        Assert.Equal("none", LaunchOptions.Parse(["--screenshot", "--intake", "none"]).Value.IntakeInForce);
        Assert.Null(LaunchOptions.Default.IntakeInForce);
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
