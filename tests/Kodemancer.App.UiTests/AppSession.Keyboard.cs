using System.Runtime.InteropServices;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.Tools;
using FlaUI.Core.WindowsAPI;

namespace Kodemancer.App.UiTests;

/// <summary>One stop of the Tab walk: what UI Automation (and so Narrator) reports for the focused element.</summary>
internal sealed record TabStop(int Index, string ControlType, string Name, string AutomationId, string ClassName, bool InApp)
{
    public override string ToString() =>
        $"{Index,3}  {ControlType,-12} {(Name.Length > 0 ? Name : $"(no name; class {ClassName})")}" + (AutomationId.Length > 0 ? $"  [{AutomationId}]" : string.Empty)
        + (InApp ? string.Empty : "  OUTSIDE THE APP");
}

/// <summary>
/// M3-16: the keyboard walk. Real Tab presses (SendInput) on the app's window, read back through UI Automation's focused
/// element after each, until focus comes back to the first stop, leaves the app, or the cap is reached. Keys go only to
/// the app: the window is brought to the front first, and the walk stops (and says so) if it is not in front before a press.
/// </summary>
internal sealed partial class AppSession
{
    private const int TabCap = 160;

    public (IReadOnlyList<TabStop> Stops, string Ending) TabWalk()
    {
        var stops = new List<TabStop>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? first = null;
        for (var i = 0; i < TabCap; i++)
        {
            if (!InFront())
                return (stops, $"stopped: the app's window was not in front before press {i + 1}");
            Keyboard.Type(VirtualKeyShort.TAB);
            Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(80));
            var focused = Focused();
            if (focused is null)
                return (stops, $"stopped: nothing had focus after press {i + 1}");
            var (stop, id) = focused.Value;
            if (first is null)
                first = id;
            else if (id == first)
                return (stops, $"focus came back to the first stop after {stops.Count} stops");
            stops.Add(stop with { Index = stops.Count + 1 });
            if (!stop.InApp)
                return (stops, "stopped: focus left the app");
            if (!seen.Add(id))
                return (stops, $"stopped: focus returned to stop \"{stop.Name}\" without passing the first one (a trap)");
        }
        return (stops, $"stopped at the cap of {TabCap} stops");
    }

    /// <summary>M3-16 review F-03: real keys, one after the other (Alt then A is <c>Keys(ALT, KEY_A)</c>), each on the app only.</summary>
    public void Keys(params VirtualKeyShort[] keys)
    {
        foreach (var key in keys)
        {
            Assert.True(InFront(), "the app's window was not in front before a key press");
            Keyboard.Type(key);
            Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(120));
        }
    }

    /// <summary>Keys held together (Shift+F6, Alt+Down), on the app only.</summary>
    public void Chord(params VirtualKeyShort[] keys)
    {
        Assert.True(InFront(), "the app's window was not in front before a key press");
        Keyboard.TypeSimultaneously(keys);
        Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(120));
    }

    /// <summary>What has the keyboard focus now, as UI Automation reads it; null when nothing has.</summary>
    public TabStop? FocusedStop() => Focused()?.Stop;

    /// <summary>
    /// Gives the keyboard focus to the element with this exact name (of this control type, if given: a label can share the
    /// name) through UIA SetFocus, after bringing the app to the front.
    /// </summary>
    public void FocusOn(string name, FlaUI.Core.Definitions.ControlType? type = null)
    {
        var element = Retry.WhileNull(
            () => Window.FindFirstDescendant(cf => type is { } t ? cf.ByName(name).And(cf.ByControlType(t)) : cf.ByName(name)),
            TimeSpan.FromSeconds(10)).Result;
        Assert.True(element is not null, $"no element named \"{name}\"");
        Assert.True(InFront(), "the app's window was not in front");
        element.Focus();
        Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(120));
    }

    /// <summary>Whether the combo box with this exact name has its list open (UIA ExpandCollapse); null when it is not there.</summary>
    public bool? IsExpanded(string name)
    {
        try
        {
            var box = Window.FindFirstDescendant(cf => cf.ByName(name).And(cf.ByControlType(FlaUI.Core.Definitions.ControlType.ComboBox)));
            return box is null ? null : box.Patterns.ExpandCollapse.Pattern.ExpandCollapseState.Value == FlaUI.Core.Definitions.ExpandCollapseState.Expanded;
        }
        catch (Exception ex) when (ex is COMException or FlaUI.Core.Exceptions.PropertyNotSupportedException or FlaUI.Core.Exceptions.PatternNotSupportedException)
        {
            return null;
        }
    }

    /// <summary>The value of the edit box with this exact name; null when it is not there.</summary>
    public string? TextOf(string name)
    {
        try
        {
            var box = Window.FindFirstDescendant(cf => cf.ByName(name).And(cf.ByControlType(FlaUI.Core.Definitions.ControlType.Edit)));
            return box?.Patterns.Value.Pattern.Value.Value;
        }
        catch (Exception ex) when (ex is COMException or FlaUI.Core.Exceptions.PropertyNotSupportedException or FlaUI.Core.Exceptions.PatternNotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// Brings the window to the front (bounded) and says whether the app is there: any window of its process counts (an open
    /// flyout or menu is a popup window of its own).
    /// </summary>
    private bool InFront()
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (ForegroundIsApp())
                return true;
            try
            {
                Window.SetForeground();
            }
            catch (COMException)
            {
                // The next look tells.
            }
            Thread.Sleep(150);
        }
        return ForegroundIsApp();
    }

    private bool ForegroundIsApp() => GetWindowThreadProcessId(GetForegroundWindow(), out var pid) != 0 && pid == (uint)ProcessId;

    private (TabStop Stop, string Id)? Focused()
    {
        try
        {
            AutomationElement element = Automation.FocusedElement();
            var p = element.Properties;
            var id = string.Join('.', p.RuntimeId.ValueOrDefault ?? []);
            var stop = new TabStop(0, p.ControlType.ValueOrDefault.ToString(), (p.Name.ValueOrDefault ?? string.Empty).Trim(),
                p.AutomationId.ValueOrDefault ?? string.Empty, p.ClassName.ValueOrDefault ?? string.Empty,
                p.ProcessId.ValueOrDefault == ProcessId);
            return (stop, id);
        }
        catch (Exception ex) when (ex is COMException or FlaUI.Core.Exceptions.PropertyNotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Whether a stop needs no name of ours: Windows App SDK's own island hosts (see <see cref="UnnamedFocusable"/>).</summary>
    public static bool IsFrameworkHost(TabStop stop) => FrameworkHosts.Contains(stop.ClassName);

    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint hwnd, out uint processId);
}
