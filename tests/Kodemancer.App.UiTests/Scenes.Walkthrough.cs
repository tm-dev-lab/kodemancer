using System.Globalization;
using System.Text.Json;

namespace Kodemancer.App.UiTests;

/// <summary>
/// M3-16: what every scene adds after its capture, so new scenes are covered without listing them.
/// <list type="bullet">
/// <item>The keyboard walk (premium bar 4 and 5): once per screen and state (the first variant run; themes and sizes
/// share the order), real Tab presses from where focus starts, every stop written to <c>&lt;name&gt;.tab.txt</c> next to the
/// capture (the names are what Narrator reads) and a capture with focus where the walk left it (<c>&lt;name&gt;.focus.png</c>,
/// the visible focus ring), then asserted: each stop has a name, focus never leaves the app, no trap.</item>
/// <item>The accessibility passes, chosen by <c>KODEMANCER_PASS</c> (the workflow sets Windows up first and restores it):
/// <c>hc</c> (a high-contrast theme), <c>text-150</c> and <c>text-200</c> (Windows' text size; 100% is the normal run),
/// <c>motion-reduced</c> and <c>motion-full</c> (motion kept in screenshot mode, <c>--live-motion</c>, with Windows'
/// animations off or on). A pass runs only the dark 1440 x 900 variant of a scene, suffixes its captures with the pass and
/// first checks, from the app's report, that Windows really is in that state. A motion pass also compares its capture with
/// the still one of the normal run: after the moments played, nothing may be left invisible or out of place.</item>
/// </list>
/// </summary>
public sealed partial class Scenes
{
    /// <summary>A motion capture may differ from the still one only this much (a spinner's frame, a caret).</summary>
    private const double MotionTolerance = 0.03;

    private static readonly HashSet<string> Walked = new(StringComparer.Ordinal);

    private static string? Pass => Environment.GetEnvironmentVariable("KODEMANCER_PASS") is { Length: > 0 } pass ? pass : null;

    /// <summary>In a pass only the dark 1440 x 900 variant runs; the others return at once.</summary>
    private static bool SkippedInPass(Launch launch) => Pass is not null && (launch.Theme != "dark" || launch.Size != "1440x900");

    private static string PassSuffix => Pass is { } pass ? "-" + pass : string.Empty;

    private static Launch ForPass(Launch launch) => Pass is "motion-reduced" or "motion-full" ? launch with { LiveMotion = true } : launch;

    /// <summary>Whether the theme the scene asked for is the one to expect (a high-contrast theme replaces it).</summary>
    private static bool ChecksTheme => Pass != "hc";

    /// <summary>The pass's state, read back from the app: the capture is evidence only if Windows really was set up.</summary>
    private static void CheckPass(string name, JsonElement report, string capture)
    {
        switch (Pass)
        {
            case null:
                return;
            case not "hc" when report.GetProperty("highContrast").GetBoolean():
                Assert.Fail($"{name}: a high-contrast theme is still on in the {Pass} pass");
                return;
            case "hc":
                Assert.True(report.GetProperty("highContrast").GetBoolean(), $"{name}: the app does not see a high-contrast theme");
                return;
            case var text when text.StartsWith("text-", StringComparison.Ordinal):
                var expected = double.Parse(text["text-".Length..], CultureInfo.InvariantCulture) / 100;
                var actual = report.GetProperty("textScale").GetDouble();
                Assert.True(Math.Abs(actual - expected) < 0.01, $"{name}: Windows' text size is {actual:0.00}, the pass asks for {expected:0.00}");
                return;
            case "motion-reduced" or "motion-full":
                Assert.True(report.GetProperty("liveMotion").GetBoolean(), $"{name}: the app was not started with its motion kept");
                Assert.Equal(Pass == "motion-reduced", report.GetProperty("reducedMotion").GetBoolean());
                var still = capture.Replace(PassSuffix + ".png", ".png", StringComparison.Ordinal);
                if (!File.Exists(still))
                    return; // the normal run did not capture this scene here (a filtered run): nothing to compare
                var difference = WindowImages.Difference(still, capture);
                File.WriteAllText(Path.ChangeExtension(capture, ".motion.txt"),
                    string.Create(CultureInfo.InvariantCulture, $"differs from {Path.GetFileName(still)} in {difference:P2} of its pixels\n"));
                Assert.True(difference <= MotionTolerance,
                    $"{name}: after the motion, {difference:P2} of the screen differs from the still capture (a part left invisible or out of place?)");
                return;
            default:
                Assert.Fail($"unknown KODEMANCER_PASS \"{Pass}\" (hc, text-150, text-200, motion-reduced, motion-full)");
                return;
        }
    }

    /// <summary>
    /// The keyboard walk of one screen and state (see the class summary). Not in a pass. Returns what failed, asserted by the
    /// caller after the scene's own steps and checks, so a walk finding never hides them.
    /// </summary>
    private static string? Walk(AppSession app, string screen, string state, string name)
    {
        if (Pass is not null || !Walked.Add(screen + "-" + state))
            return null;
        var (stops, ending) = app.TabWalk();
        var lines = new List<string> { $"{name}: Tab order, as UI Automation (Narrator) reads each stop", ending, string.Empty };
        lines.AddRange(stops.Select(s => s.ToString()));
        File.WriteAllLines(Path.Combine(ScreensDir, name + ".tab.txt"), lines);
        // Evidence of a visible focus ring (premium bar 4): the screen with focus where the walk left it.
        WindowImages.CaptureClient(app.Handle, Path.Combine(ScreensDir, name + ".focus.png"));

        var unnamed = stops.Where(s => s.Name.Length == 0 && !AppSession.IsFrameworkHost(s)).ToList();
        var problems = new List<string>();
        if (stops.Count == 0)
            problems.Add($"the Tab walk reached nothing ({ending})");
        if (unnamed.Count > 0)
            problems.Add($"Tab stops without a name: {string.Join("; ", unnamed)}");
        if (!stops.All(s => s.InApp) || ending.Contains("trap", StringComparison.Ordinal) || ending.Contains("not in front", StringComparison.Ordinal))
            problems.Add(ending);
        return problems.Count == 0 ? null : $"{name}: " + string.Join(" | ", problems);
    }
}
