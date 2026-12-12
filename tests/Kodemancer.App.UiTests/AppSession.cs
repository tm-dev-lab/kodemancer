using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Tools;
using FlaUI.UIA3;

namespace Kodemancer.App.UiTests;

/// <summary>What one launch of the app is given: the folder to open, theme, client size and the harness switches.</summary>
internal sealed record Launch(string Theme, int Width, int Height)
{
    public string? Path { get; init; }

    public bool HoldLoading { get; init; }

    /// <summary>M3-14: the scripted planner (<c>hold</c> or <c>busy</c>); never a real model.</summary>
    public string? Planner { get; init; }

    public decimal? SpendCap { get; init; }

    /// <summary>M3-15: Settings' canned test answer (<c>ok</c>, <c>refused</c>, ...); keys in memory, catalog offline.</summary>
    public string? SettingsScene { get; init; }

    /// <summary>M3-28: <c>hold</c> builds with the simulated model; null is <c>off</c> (screenshot runs host no run).</summary>
    public string? Runs { get; init; }

    /// <summary>M3-23: the scripted project analysis (<c>hold</c> or <c>none</c>); screenshot runs default to <c>hold</c>.</summary>
    public string? Intake { get; init; }

    /// <summary>M3-16: screenshot mode with its motion kept (<c>--live-motion</c>), for the reduced- and full-motion captures.</summary>
    public bool LiveMotion { get; init; }

    /// <summary>M3-22h: the ending the app raises for the followed feature (<c>delivered</c>, <c>gap@board</c>…); never a real run's.</summary>
    public string? Ending { get; init; }

    /// <summary>M3-22j: who the scene says works on the task in flight (<c>builder</c>, <c>reviewer</c>, <c>testing</c>); never a real run's.</summary>
    public string? Working { get; init; }

    public string Size => $"{Width}x{Height}";
}

/// <summary>
/// One running app under test. Started with shell-execute (no inherited handles: a child sharing the test host's pipes
/// kept <c>dotnet test</c> waiting 43 minutes in M3-01), found by process id, always killed with its tree in
/// <see cref="Dispose"/>. Screenshot mode: a solid background (no Mica) and no motion, so captures are deterministic.
/// </summary>
internal sealed partial class AppSession : IDisposable
{
    public const string Now = "2026-12-10T14:05:00+00:00";
    private static readonly TimeSpan LaunchTimeout = TimeSpan.FromSeconds(60);

    private readonly Process _process;
    private readonly string _report;

    private AppSession(Process process, UIA3Automation automation, Window window, string report, string dataDir)
    {
        _process = process;
        Automation = automation;
        Window = window;
        _report = report;
        DataDir = dataDir;
    }

    public UIA3Automation Automation { get; }

    public Window Window { get; }

    public string DataDir { get; }

    public bool HasExited => _process.HasExited;

    public int ProcessId => _process.Id;

    public nint Handle => Window.Properties.NativeWindowHandle.ValueOrDefault;

    public static AppSession Start(Launch launch, string dataDir)
    {
        var exe = Environment.GetEnvironmentVariable("KODEMANCER_APP_EXE");
        Assert.False(string.IsNullOrEmpty(exe), "KODEMANCER_APP_EXE is not set");
        Assert.True(File.Exists(exe), $"app not found: {exe}");
        Directory.CreateDirectory(dataDir);
        var report = System.IO.Path.Combine(dataDir, "scene.json");

        var info = new ProcessStartInfo(exe!) { UseShellExecute = true };
        foreach (var arg in Arguments(launch, dataDir, report))
            info.ArgumentList.Add(arg);
        var process = Process.Start(info) ?? throw new InvalidOperationException($"could not start {exe}");
        var automation = new UIA3Automation();
        try
        {
            var window = Retry.WhileNull(
                () => automation.GetDesktop().FindFirstChild(cf => cf.ByProcessId(process.Id).And(cf.ByName("Kodemancer")))?.AsWindow(),
                LaunchTimeout, TimeSpan.FromMilliseconds(100)).Result;
            Assert.True(window is not null, $"no window within {LaunchTimeout.TotalSeconds} s; exited: {process.HasExited}; {CrashText(dataDir)}");
            return new AppSession(process, automation, window, report, dataDir);
        }
        catch
        {
            Kill(process);
            automation.Dispose();
            throw;
        }
    }

    private static IEnumerable<string> Arguments(Launch launch, string dataDir, string report)
    {
        yield return "--screenshot";
        yield return "--theme";
        yield return launch.Theme;
        yield return "--client-size";
        yield return launch.Size;
        yield return "--data-dir";
        yield return dataDir;
        yield return "--report";
        yield return report;
        yield return "--now";
        yield return Now;
        if (launch.HoldLoading)
            yield return "--hold-loading";
        if (launch.SpendCap is { } cap)
        {
            yield return "--spend-cap";
            yield return cap.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        if (launch.Planner is { } planner)
        {
            yield return "--planner";
            yield return planner;
        }
        if (launch.SettingsScene is { } answer)
        {
            yield return "--settings-scene";
            yield return answer;
        }
        if (launch.Runs is { } runs)
        {
            yield return "--runs";
            yield return runs;
        }
        if (launch.Intake is { } intake)
        {
            yield return "--intake";
            yield return intake;
        }
        if (launch.LiveMotion)
            yield return "--live-motion";
        if (launch.Ending is { } ending)
        {
            yield return "--ending";
            yield return ending;
        }
        if (launch.Working is { } working)
        {
            yield return "--working";
            yield return working;
        }
        if (launch.Path is { } path)
            yield return path;
    }

    /// <summary>The app's scene report, retried while the app replaces the file.</summary>
    public JsonElement? Report()
    {
        for (var i = 0; i < 5; i++)
        {
            try
            {
                if (!File.Exists(_report))
                    return null;
                using var doc = JsonDocument.Parse(File.ReadAllText(_report));
                return doc.RootElement.Clone();
            }
            catch (Exception ex) when (ex is IOException or JsonException)
            {
                Thread.Sleep(50);
            }
        }
        return null;
    }

    /// <summary>Waits until the app reports <paramref name="scene"/> and keeps it for a moment (settled, M3-01 f).</summary>
    public JsonElement WaitFor(string scene)
    {
        var settled = Retry.WhileFalse(() =>
        {
            if (Report() is not { } first || first.GetProperty("scene").GetString() != scene)
                return false;
            Thread.Sleep(400);
            return Report() is { } again && again.GetProperty("scene").GetString() == scene;
        }, TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(100)).Success;
        var last = Report();
        Assert.True(settled, $"scene {scene} not reached; last report: {last?.ToString() ?? "none"}; {CrashText(DataDir)}");
        return last!.Value;
    }

    /// <summary>Waits (bounded) until the report's <paramref name="field"/> contains <paramref name="text"/>; the M3-06 lane digest.</summary>
    public JsonElement WaitForReport(string field, string text)
    {
        var reached = Retry.WhileFalse(
            () => Report() is { } r && r.TryGetProperty(field, out var value) && (value.GetString() ?? string.Empty).Contains(text, StringComparison.Ordinal),
            TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(100)).Success;
        var last = Report();
        Assert.True(reached, $"{field} never held \"{text}\"; last report: {last?.ToString() ?? "none"}; {CrashText(DataDir)}");
        return last!.Value;
    }

    /// <summary>
    /// Waits (bounded, polled; no fixed sleep) until <paramref name="condition"/> holds, e.g. a card's on-screen place after
    /// a reload; on time-out fails with <paramref name="failure"/>, built from the last values the condition saw.
    /// </summary>
    public void WaitUntil(Func<bool> condition, Func<string> failure)
    {
        var reached = Retry.WhileFalse(condition, TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(100)).Success;
        Assert.True(reached, failure() + "; " + CrashText(DataDir));
    }

    /// <summary>
    /// The on-screen bounds of the first element whose name starts with <paramref name="prefix"/> (of this control type, if
    /// given), or null when none is there now. One look, no wait: call it inside <see cref="WaitUntil"/>.
    /// </summary>
    public System.Drawing.Rectangle? BoundsOf(string prefix, FlaUI.Core.Definitions.ControlType? type = null)
    {
        try
        {
            var element = (type is { } t ? Window.FindAllDescendants(cf => cf.ByControlType(t)) : Window.FindAllDescendants())
                .FirstOrDefault(e => (e.Properties.Name.ValueOrDefault ?? string.Empty).StartsWith(prefix, StringComparison.Ordinal));
            return element?.BoundingRectangle;
        }
        catch (Exception ex) when (ex is COMException or FlaUI.Core.Exceptions.PropertyNotSupportedException)
        {
            return null; // the tree changed while it was walked (a reload re-laying the lane): the next look tells
        }
    }

    /// <summary>
    /// The UIA ItemStatus of the button with this exact name (M3-24: the switch's selected segment says "Selected"); null when
    /// the button is not there now. One look, no wait: call it inside <see cref="WaitUntil"/>.
    /// </summary>
    public string? ItemStatus(string name)
    {
        try
        {
            var button = Window.FindFirstDescendant(cf => cf.ByName(name).And(cf.ByControlType(FlaUI.Core.Definitions.ControlType.Button)));
            return button?.Properties.ItemStatus.ValueOrDefault ?? (button is null ? null : string.Empty);
        }
        catch (Exception ex) when (ex is COMException or FlaUI.Core.Exceptions.PropertyNotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Selects the list item with this exact name: a navigation item (M3-14: Conversation) or a Settings service tile (M3-15).</summary>
    public void Navigate(string name)
    {
        var item = Retry.WhileNull(
            () => Window.FindFirstDescendant(cf => cf.ByName(name).And(cf.ByControlType(FlaUI.Core.Definitions.ControlType.ListItem))),
            TimeSpan.FromSeconds(10)).Result;
        Assert.True(item is not null, $"no navigation item named \"{name}\"");
        item.Patterns.SelectionItem.Pattern.Select();
    }

    /// <summary>M3-22d: selects the first radio button with this exact name (a planning question's "Other: write your own answer").</summary>
    public void Choose(string name)
    {
        var radio = Retry.WhileNull(
            () => Window.FindFirstDescendant(cf => cf.ByName(name).And(cf.ByControlType(FlaUI.Core.Definitions.ControlType.RadioButton))),
            TimeSpan.FromSeconds(10)).Result;
        Assert.True(radio is not null, $"no radio button named \"{name}\"");
        radio.Patterns.SelectionItem.Pattern.Select();
    }

    /// <summary>Sets the text of the edit box with this exact name, as typing would (UIA ValuePattern).</summary>
    public void Type(string name, string text)
    {
        var box = Retry.WhileNull(
            () => Window.FindFirstDescendant(cf => cf.ByName(name).And(cf.ByControlType(FlaUI.Core.Definitions.ControlType.Edit))),
            TimeSpan.FromSeconds(10)).Result;
        Assert.True(box is not null, $"no edit box named \"{name}\"");
        box.Patterns.Value.Pattern.SetValue(text);
    }

    /// <summary>Invokes the button with this exact name (the frames' words are the buttons' names).</summary>
    public void Press(string name)
    {
        var button = Retry.WhileNull(
            // M3-13: a HyperlinkButton ("See the final check", "Open the delivery") is a Hyperlink to UI Automation; it invokes alike.
            () => Window.FindFirstDescendant(cf => cf.ByName(name).And(cf.ByControlType(FlaUI.Core.Definitions.ControlType.Button)
                .Or(cf.ByControlType(FlaUI.Core.Definitions.ControlType.Hyperlink))))?.AsButton(),
            TimeSpan.FromSeconds(10)).Result;
        Assert.True(button is not null, $"no button named \"{name}\"");
        button.Invoke();
    }

    /// <summary>
    /// M3-10: invokes the button whose name starts with <paramref name="prefix"/> (the navigation's Needs-you card reads
    /// "Needs you, 1 item: …", its words following the list).
    /// </summary>
    public void PressStartingWith(string prefix)
    {
        var button = Retry.WhileNull(
            () => Window.FindAllDescendants(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.Button))
                .FirstOrDefault(b => b.Properties.Name.ValueOrDefault?.StartsWith(prefix, StringComparison.Ordinal) == true)?.AsButton(),
            TimeSpan.FromSeconds(10)).Result;
        Assert.True(button is not null, $"no button whose name starts with \"{prefix}\"");
        button.Invoke();
    }

    /// <summary>Every enabled, keyboard-focusable element on screen has a name Narrator can read (premium bar).</summary>
    /// <summary>
    /// Windows App SDK's own island hosts: the HWND-level panes that carry the XAML content into the window. They are
    /// focusable, have no name and are not ours to name (CI run M3-05e: every scene reported only
    /// DesktopChildSiteBridge). Matched by exact class name, so none of our elements is exempt.
    /// </summary>
    private static readonly HashSet<string> FrameworkHosts = new(StringComparer.Ordinal)
    {
        "Microsoft.UI.Content.DesktopChildSiteBridge",
        "Microsoft.UI.Content.DesktopPopupSiteBridge",
    };

    public IReadOnlyList<string> UnnamedFocusable()
    {
        var missing = new List<string>();
        foreach (var e in Window.FindAllDescendants())
        {
            try
            {
                if (!e.Properties.IsKeyboardFocusable.ValueOrDefault || !e.Properties.IsEnabled.ValueOrDefault || e.Properties.IsOffscreen.ValueOrDefault)
                    continue;
                if (string.IsNullOrWhiteSpace(e.Properties.Name.ValueOrDefault)
                    && !FrameworkHosts.Contains(e.Properties.ClassName.ValueOrDefault ?? string.Empty))
                    missing.Add($"{e.Properties.ControlType.ValueOrDefault} {e.Properties.ClassName.ValueOrDefault} id={e.Properties.AutomationId.ValueOrDefault}");
            }
            catch (Exception ex) when (ex is COMException or FlaUI.Core.Exceptions.PropertyNotSupportedException)
            {
                // An element that went away while walking the tree has nothing to check.
            }
        }
        return missing;
    }

    public static string CrashText(string dataDir)
    {
        var crash = System.IO.Path.Combine(dataDir, "crash.txt");
        return File.Exists(crash) ? "crash.txt: " + File.ReadAllText(crash) : "no crash.txt";
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(TimeSpan.FromSeconds(10));
            }
        }
        catch (InvalidOperationException)
        {
            // Already gone.
        }
    }

    public void Dispose()
    {
        Kill(_process);
        _process.Dispose();
        Automation.Dispose();
    }
}
