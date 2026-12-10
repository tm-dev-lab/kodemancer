using System.Diagnostics;
using System.Text;
using System.Text.Json;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Capturing;
using FlaUI.Core.Tools;
using FlaUI.UIA3;

namespace Kodemancer.App.UiTests;

/// <summary>
/// M3-01 spike on windows-latest: launch the unpackaged app, wait for its probes, drive it with FlaUI (UIA3) by
/// AutomationId and by Name, capture the window three ways and write <c>uia-report.json</c> and <c>report.md</c>.
/// Only launch, lookup and the greeting round trip are asserted; everything else is a measurement in the report.
/// </summary>
public sealed class SpikeTests
{
    private const string WindowTitle = "Kodemancer M3-01 spike";
    private static readonly TimeSpan LaunchTimeout = TimeSpan.FromSeconds(60);
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    [Fact]
    public void Spike_LaunchDriveAndCapture_WritesReport()
    {
        if (!System.OperatingSystem.IsWindows())
        {
            return;
        }

        var exe = Environment.GetEnvironmentVariable("KODEMANCER_APP_EXE");
        Assert.False(string.IsNullOrEmpty(exe), "KODEMANCER_APP_EXE is not set");
        Assert.True(File.Exists(exe), $"app not found: {exe}");
        var outDir = Environment.GetEnvironmentVariable("KODEMANCER_SPIKE_OUT")
                     ?? Path.Combine(Path.GetTempPath(), "kodemancer-spike");
        Directory.CreateDirectory(outDir);

        var report = new Dictionary<string, object?> { ["exe"] = exe };
        using var automation = new UIA3Automation();
        report["desktopBounds"] = automation.GetDesktop().BoundingRectangle.ToString();

        // First CI run: with the app started as a child sharing the test host's stdout/stderr pipes, a surviving app
        // kept `dotnet test` waiting for 43 minutes after "Test Run Failed", and the Process handed to FlaUI's
        // Application.Attach later threw "No process is associated with this object". So: shell-execute (no inherited
        // handles), keep our own Process, find the window by process id, and always kill the app in finally.
        var clock = Stopwatch.StartNew();
        using var process = Process.Start(new ProcessStartInfo(exe!)
                            {
                                UseShellExecute = true,
                                Arguments = $"--out \"{outDir}\"",
                            })
                            ?? throw new InvalidOperationException($"could not start {exe}");
        var pid = process.Id;
        report["pid"] = pid;
        try
        {
            var window = Retry.WhileNull(
                () => automation.GetDesktop().FindFirstChild(cf => cf.ByProcessId(pid).And(cf.ByName(WindowTitle)))?.AsWindow(),
                LaunchTimeout, TimeSpan.FromMilliseconds(100)).Result;
            Assert.NotNull(window);
            report["msToMainWindow"] = clock.ElapsedMilliseconds;
            report["windowTitle"] = window.Title;

            var status = Retry.WhileNull(() => window.FindFirstDescendant(cf => cf.ByAutomationId("SpikeStatus")),
                LaunchTimeout).Result;
            Assert.NotNull(status);
            var probesDone = Retry.WhileFalse(() => status.Name.StartsWith("done", StringComparison.Ordinal)
                                                    || status.Name == "report-failed", LaunchTimeout).Success;
            report["msToProbesDone"] = clock.ElapsedMilliseconds;
            report["appStatus"] = status.Name;
            report["probesFinishedInTime"] = probesDone;

            // Captures first: an input failure below must not cost the window images and the backdrop sample.
            Capture3Ways(window, outDir, report);
            Drive(window, report);

            // Recorded only, after the asserted round trips: does PrintWindow still draw the window half off screen,
            // and a window wider than the raised desktop (the Premium bar wants up to 2560 px of client width)?
            Run(report, "printWindowMoved", () => WindowImages.CaptureMoved(
                window.Properties.NativeWindowHandle.ValueOrDefault, outDir, 2576));

            Assert.Equal(true, report["foundByAutomationId"]);
            Assert.Equal(true, report["foundByName"]);
            Assert.Equal("Hello, Kodemancer!", report["greetingAfterInvoke"]);
        }
        finally
        {
            Stop(process, automation, report);
            WriteReports(outDir, report);
        }
    }

    /// <summary>Records whether the app was still alive, closes its window, and kills it (with its tree) if needed.</summary>
    private static void Stop(Process process, UIA3Automation automation, Dictionary<string, object?> report)
    {
        // A launch crash leaves only this: whether the process was gone before we closed it, and its exit code.
        Run(report, "exitedBeforeClose", () => process.HasExited);
        Run(report, "exitCodeIfExited", () => process.HasExited ? process.ExitCode : null);
        Run(report, "closedCleanly", () =>
        {
            if (process.HasExited)
            {
                return false;
            }

            automation.GetDesktop().FindFirstChild(cf => cf.ByProcessId(process.Id).And(cf.ByName(WindowTitle)))?.AsWindow().Close();
            return process.WaitForExit(TimeSpan.FromSeconds(5));
        });
        Run(report, "killed", () =>
        {
            if (process.HasExited)
            {
                return false;
            }

            process.Kill(entireProcessTree: true);
            return process.WaitForExit(TimeSpan.FromSeconds(10));
        });
    }

    private static void Drive(Window window, Dictionary<string, object?> report)
    {
        var input = window.FindFirstDescendant(cf => cf.ByAutomationId("NameInput"));
        var buttonById = window.FindFirstDescendant(cf => cf.ByAutomationId("GreetButton"));
        var buttonByName = window.FindFirstDescendant(cf => cf.ByName("Greet"));
        var greeting = window.FindFirstDescendant(cf => cf.ByAutomationId("GreetingText"));
        report["foundByAutomationId"] = input is not null && buttonById is not null && greeting is not null;
        report["foundByName"] = buttonByName is not null;
        report["nameInputUiaName"] = input?.Name;
        report["buttonUiaName"] = buttonById?.Name;
        if (input is null || buttonById is null || buttonByName is null || greeting is null)
        {
            return;
        }

        // Typing with the keyboard needs focus on an interactive desktop; the ValuePattern path does not.
        var textBox = input.AsTextBox();
        Run(report, "typedTextViaKeyboard", () =>
        {
            textBox.Enter("Kodemancer");
            return textBox.Text;
        });
        if (textBox.Text != "Kodemancer")
        {
            Run(report, "typedTextViaValuePattern", () =>
            {
                textBox.Text = "Kodemancer";
                return textBox.Text;
            });
        }

        Run(report, "greetingAfterInvoke", () =>
        {
            buttonByName.AsButton().Invoke();
            Retry.WhileFalse(() => greeting.Name.Length > 0, TimeSpan.FromSeconds(5));
            return greeting.Name;
        });

        // A real mouse click: proves synthetic input reaches the window on the runner's desktop.
        Run(report, "greetingAfterMouseClick", () =>
        {
            textBox.Text = "Mouse";
            buttonById.AsButton().Click(moveMouse: true);
            Retry.WhileFalse(() => greeting.Name == "Hello, Mouse!", TimeSpan.FromSeconds(5));
            return greeting.Name;
        });
    }

    private static void Capture3Ways(Window window, string outDir, Dictionary<string, object?> report)
    {
        var bounds = window.BoundingRectangle;
        report["windowBounds"] = bounds.ToString();
        Run(report, "foregroundAtCapture",
            () => WindowImages.IsForeground(window.Properties.NativeWindowHandle.ValueOrDefault));

        Run(report, "flauiWindowCapture", () =>
        {
            using var image = Capture.Element(window);
            image.ToFile(Path.Combine(outDir, "flaui-window.png"));
            return new Dictionary<string, object?>
            {
                ["pixelSize"] = $"{image.Bitmap.Width}x{image.Bitmap.Height}",
                ["backdropSample"] = WindowImages.SampleRegion(image.Bitmap, 0.80, 0.50),
                ["paneSample"] = WindowImages.SampleRegion(image.Bitmap, 0.10, 0.90),
            };
        });
        Run(report, "flauiScreenCapture", () =>
        {
            using var image = Capture.Screen();
            image.ToFile(Path.Combine(outDir, "flaui-screen.png"));
            return $"{image.Bitmap.Width}x{image.Bitmap.Height}";
        });
        Run(report, "printWindow", () => WindowImages.PrintWindowToFile(
            window.Properties.NativeWindowHandle.ValueOrDefault, bounds, Path.Combine(outDir, "printwindow.png")));
    }

    private static void Run(Dictionary<string, object?> report, string key, Func<object?> probe)
    {
        try
        {
            report[key] = probe();
        }
        catch (Exception ex)
        {
            report[key] = $"error: {ex.GetType().FullName}: {ex.Message}";
        }
    }

    private static void WriteReports(string outDir, Dictionary<string, object?> report)
    {
        var uia = JsonSerializer.Serialize(report, JsonOptions);
        File.WriteAllText(Path.Combine(outDir, "uia-report.json"), uia);

        var appReportPath = Path.Combine(outDir, "app-report.json");
        var crashPath = Path.Combine(outDir, "app-crash.txt");
        var md = new StringBuilder()
            .AppendLine("# M3-01 WinUI 3 CI spike")
            .AppendLine()
            .AppendLine("## UI automation (FlaUI UIA3) and window captures")
            .AppendLine("```json").AppendLine(uia).AppendLine("```")
            .AppendLine()
            .AppendLine("## In-app probes (app-report.json)")
            .AppendLine("```json")
            .AppendLine(File.Exists(appReportPath) ? File.ReadAllText(appReportPath) : "(missing)")
            .AppendLine("```");
        if (File.Exists(crashPath))
        {
            md.AppendLine().AppendLine("## App crash log").AppendLine("```").AppendLine(File.ReadAllText(crashPath))
                .AppendLine("```");
        }

        File.WriteAllText(Path.Combine(outDir, "report.md"), md.ToString());
    }
}
