using FlaUI.Core.WindowsAPI;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Settings;

namespace Kodemancer.App.UiTests;

/// <summary>
/// M3-16 review F-03: each keyboard behaviour of the task, pressed with real keys (SendInput) on the running app and read back
/// through UI Automation and the app's report. These are not scenes: no capture, no walk; each writes what it saw to
/// <c>keys-&lt;name&gt;.txt</c> next to the captures. They do not run in an accessibility pass.
/// </summary>
public sealed partial class Scenes
{
    /// <summary>
    /// F-01: behind the Autonomous consent dialog, Alt then A does not allow the waiting command (the run still waits, the
    /// dialog still up). The same keys once the dialog is closed (Cancel) do allow it: proof the keys reached the app.
    /// </summary>
    [Fact]
    public void Keys_AccessKeyBehindADialog_DoesNothing()
    {
        if (Pass is not null)
            return;
        using var world = new SceneWorld("keys-access");
        using var app = AppSession.Start(Asking(world, Dark, "ask"), world.DataDir);
        var log = new List<string>();
        app.WaitFor("board:no-feature");
        ApprovePlan(app);
        PanelDrawn(app);
        app.Press("Autonomous");
        app.WaitFor("board:autonomous-consent");

        app.Keys(VirtualKeyShort.ALT, VirtualKeyShort.KEY_A);
        Thread.Sleep(1500); // a refused key has nothing to wait for: give a wrongly allowed command time to show
        var behind = app.Report();
        log.Add($"Alt, A behind the dialog: scene {behind?.GetProperty("scene")}, run {behind?.GetProperty("run")}");
        Keep("access-behind-dialog", log);
        Assert.Equal("board:autonomous-consent", behind?.GetProperty("scene").GetString());
        Assert.Equal("waiting", behind?.GetProperty("run").GetString());

        app.Press("Cancel");
        app.WaitFor("board:content");
        app.Keys(VirtualKeyShort.ALT, VirtualKeyShort.KEY_A);
        // Allowed: the panel goes (and the run stops waiting); no scene pressed Allow before, so either sign counts.
        app.WaitUntil(() => app.BoundsOf("Allow", FlaUI.Core.Definitions.ControlType.Button) is null
                || app.Report() is { } r && r.GetProperty("run").GetString() != "waiting",
            () => "Alt, A without a dialog did not allow the command (the keys never reached the app?)");
        log.Add($"Alt, A without a dialog: run {app.Report()?.GetProperty("run")}");
        Keep("access-behind-dialog", log);
    }

    /// <summary>
    /// F-02: in Add an AI service, Esc with the Protocol list open closes the list only (the form and the typed name stay);
    /// the next Esc closes the form and focus lands on "Add an AI service".
    /// </summary>
    [Fact]
    public void Keys_EscInAddService_ClosesTheOpenListFirst()
    {
        if (Pass is not null)
            return;
        using var world = new SceneWorld("keys-esc");
        using var app = AppSession.Start(Settings(world, "dark"), world.DataDir);
        var log = new List<string>();
        app.WaitFor("board:no-feature");
        app.Navigate("Settings");
        app.WaitFor("settings");
        app.Press(SettingsText.AddService);
        app.WaitFor("settings:add-pick");
        app.Navigate("On this PC");
        app.WaitFor("settings:add-key");
        app.Press(SettingsText.AdvancedNameAddress);
        app.Type(SettingsText.Name, "kept-name");

        app.FocusOn(SettingsText.Protocol, FlaUI.Core.Definitions.ControlType.ComboBox);
        app.Chord(VirtualKeyShort.ALT, VirtualKeyShort.DOWN);
        app.WaitUntil(() => app.IsExpanded(SettingsText.Protocol) == true, () => "Alt+Down did not open the Protocol list");
        app.Keys(VirtualKeyShort.ESCAPE);
        app.WaitUntil(() => app.IsExpanded(SettingsText.Protocol) == false, () => "Esc did not close the Protocol list");
        Thread.Sleep(500);
        log.Add($"Esc on the open list: scene {app.Report()?.GetProperty("scene")}, name \"{app.TextOf(SettingsText.Name)}\"");
        Keep("esc-add-service", log);
        Assert.Equal("settings:add-key", app.Report()?.GetProperty("scene").GetString());
        Assert.Equal("kept-name", app.TextOf(SettingsText.Name));

        app.Keys(VirtualKeyShort.ESCAPE);
        app.WaitFor("settings");
        app.WaitUntil(() => app.FocusedStop()?.Name == SettingsText.AddService,
            () => $"after Esc, focus is on \"{app.FocusedStop()?.Name}\", not on \"{SettingsText.AddService}\"");
        log.Add($"Esc on the form: scene settings, focus \"{app.FocusedStop()?.Name}\"");
        Keep("esc-add-service", log);
    }

    /// <summary>F6: title bar (Pause), navigation (the selected item), page; then round again. Shift+F6 goes back.</summary>
    [Fact]
    public void Keys_F6_CyclesTitleBarNavigationPage()
    {
        if (Pass is not null)
            return;
        using var world = new SceneWorld("keys-f6");
        var path = world.Project("invoicer", "invoicer", "invoicer-live", "invoicer-autonomous");
        world.LiveRun(path, "012");
        using var app = AppSession.Start(Dark with { Path = path }, world.DataDir);
        app.WaitFor("board:content");
        app.WaitForReport("pause", "pause");
        var log = new List<string>();
        string Seen()
        {
            var stop = app.FocusedStop();
            log.Add(stop?.ToString() ?? "(nothing focused)");
            return stop is null ? string.Empty : $"{stop.ControlType}:{stop.Name}";
        }

        for (var i = 0; i < 3 && !Seen().StartsWith("Button:Pause", StringComparison.Ordinal); i++)
            app.Keys(VirtualKeyShort.F6);
        var title = Seen();
        app.Keys(VirtualKeyShort.F6);
        var navigation = Seen();
        app.Keys(VirtualKeyShort.F6);
        var page = Seen();
        app.Keys(VirtualKeyShort.F6);
        var again = Seen();
        app.Chord(VirtualKeyShort.SHIFT, VirtualKeyShort.F6);
        var back = Seen();
        Keep("f6-regions", log);

        Assert.StartsWith("Button:Pause", title, StringComparison.Ordinal);
        Assert.Equal("ListItem:" + ShellText.Board, navigation);
        Assert.True(page.Length > 0 && page != title && page != navigation, $"the third F6 reached \"{page}\", not the page");
        Assert.Equal(title, again);
        Assert.Equal(page, back);
    }

    /// <summary>
    /// The Board: Tab visits the cards column by column (read from the walk), Home and End go to the first and last card.
    /// </summary>
    [Fact]
    public void Keys_BoardCards_TabByColumnHomeEnd()
    {
        if (Pass is not null)
            return;
        using var world = new SceneWorld("keys-cards");
        using var app = AppSession.Start(Dark with { Path = Running(world), SpendCap = 15.00m }, world.DataDir);
        app.WaitFor("board:content");
        var (stops, ending) = app.TabWalk();
        var cards = stops.Select(s => (Stop: s, Column: ColumnOf(s.Name))).Where(c => c.Column >= 0).ToList();
        var log = new List<string> { ending };
        log.AddRange(cards.Select(c => $"{ShellText.Columns[c.Column],-10} {c.Stop.Name}"));
        Keep("board-cards", log);

        Assert.True(cards.Select(c => c.Column).Distinct().Count() >= 2, "the walk reached cards in fewer than two columns");
        // The walk is a cycle from wherever focus started: at most one step back (where it wrapped round), and from there on
        // the columns never go back.
        var backs = Enumerable.Range(1, cards.Count - 1).Where(i => cards[i].Column < cards[i - 1].Column).ToList();
        Assert.True(backs.Count == 0 || (backs.Count == 1 && ending.StartsWith("focus came back", StringComparison.Ordinal)),
            $"Tab went back to an earlier column: {string.Join("; ", backs.Select(i => $"\"{cards[i - 1].Stop.Name}\" then \"{cards[i].Stop.Name}\""))}");
        if (backs.Count == 1)
        {
            cards = [.. cards.Skip(backs[0]), .. cards.Take(backs[0])];
            Assert.True(Enumerable.Range(1, cards.Count - 1).All(i => cards[i].Column >= cards[i - 1].Column), "the cards' Tab order is not by column");
        }

        app.FocusOn(cards[cards.Count / 2].Stop.Name);
        app.Keys(VirtualKeyShort.HOME);
        var first = app.FocusedStop()?.Name;
        app.Keys(VirtualKeyShort.END);
        var last = app.FocusedStop()?.Name;
        log.Add($"Home: {first}");
        log.Add($"End: {last}");
        Keep("board-cards", log);
        Assert.Equal(cards[0].Stop.Name, first);
        Assert.Equal(cards[^1].Stop.Name, last);
    }

    /// <summary>The column of a card stop ("Title · Column · …"), or -1 for any other stop.</summary>
    private static int ColumnOf(string name)
    {
        var parts = name.Split(" · ");
        return parts.Length >= 2 ? ShellText.Columns.ToList().IndexOf(parts[1]) : -1;
    }

    private static void Keep(string name, List<string> lines) => File.WriteAllLines(Path.Combine(ScreensDir, "keys-" + name + ".txt"), lines);
}
