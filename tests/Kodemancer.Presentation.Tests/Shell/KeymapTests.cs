using System.Reflection;
using System.Text.RegularExpressions;
using Kodemancer.Presentation.Shell;
using Kodemancer.Testing.Repos;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>
/// M3-16: the keymap as data covers the approved S11 frame, its documentation lists every row, and (review F-03) it is what
/// the app binds: the window's accelerators in <c>ShellWindow.Keys.cs</c> and the access keys in the XAML, read from source
/// (the app does not build on Linux), both ways.
/// </summary>
public sealed partial class KeymapTests
{
    private static readonly string AppDir = FixtureRepo.SourcePath("src/Kodemancer.App");

    /// <summary>S11's shortcuts and keys (slice/11-keymap.png), each still bound; Ctrl+C and Ctrl+Tab are the owner's (see the doc).</summary>
    [Theory]
    [InlineData("Ctrl+O")]
    [InlineData("Ctrl+1")]
    [InlineData("Ctrl+2")]
    [InlineData("Ctrl+3")]
    [InlineData("Ctrl+4")]
    [InlineData("Ctrl+,")]
    [InlineData("Ctrl+N")]
    [InlineData("F6 / Shift+F6")]
    [InlineData("Alt+Left")]
    [InlineData("Left / Right")]
    [InlineData("Up / Down")]
    [InlineData("Home / End")]
    [InlineData("Esc")]
    [InlineData("Enter")]
    [InlineData("Space")]
    public void All_TheS11Keys_AreBound(string keys) => Assert.Contains(KeymapText.All, k => k.Keys == keys || k.Keys.StartsWith(keys + " ", StringComparison.Ordinal));

    [Fact]
    public void AccessKeys_AreSingleLettersAndUnique()
    {
        string[] keys = [KeymapText.AllowKey, KeymapText.ForThisTryKey, KeymapText.AlwaysKey, KeymapText.DontAllowKey, KeymapText.NewFeatureKey, KeymapText.SettingsKey];

        Assert.All(keys, k => Assert.Matches("^[A-Z]$", k));
        Assert.Equal(keys.Length, keys.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(keys.Length, KeymapText.All.Count(k => k.Scope == KeyScope.AccessKey));
    }

    /// <summary>Every window accelerator is a row of the keymap, and every "anywhere" row but Tab (the framework's) is bound.</summary>
    [Fact]
    public void WindowAccelerators_AreTheAnywhereRows()
    {
        var bound = WindowAccelerators();
        var listed = KeymapText.All.Where(k => k.Scope == KeyScope.Anywhere && k.Keys != "Tab / Shift+Tab")
            .SelectMany(k => k.Keys.Split(" / ")).ToHashSet(StringComparer.Ordinal);

        Assert.Equal(listed.Order(StringComparer.Ordinal), bound.Where(k => k != "Esc").Order(StringComparer.Ordinal));
        Assert.Contains("Esc", bound); // the dialogs' Esc (a Panel row)
    }

    /// <summary>The access keys the XAML and the window set are exactly the keymap's, and each one goes through the dialog gate.</summary>
    [Fact]
    public void AccessKeys_BoundInTheApp_AreTheKeymapsAndGuarded()
    {
        var constants = typeof(KeymapText).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral).ToDictionary(f => f.Name, f => (string)f.GetRawConstantValue()!, StringComparer.Ordinal);
        var bound = new List<string>();
        foreach (var file in Directory.EnumerateFiles(AppDir, "*.xaml", SearchOption.AllDirectories)
                     .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal)))
        {
            foreach (Match tag in StartTag().Matches(File.ReadAllText(file)))
            {
                if (XamlAccessKey().Match(tag.Value) is not { Success: true } key)
                    continue;
                bound.Add(constants[key.Groups[1].Value]);
                Assert.True(tag.Value.Contains("AccessKeyInvoked=\"OnAccessKeyInvoked\"", StringComparison.Ordinal),
                    $"{Path.GetFileName(file)}: the {key.Groups[1].Value} element does not hand AccessKeyInvoked to the gate");
            }
        }
        var keys = File.ReadAllText(Path.Combine(AppDir, "ShellWindow.Keys.cs"));
        bound.AddRange(CodeAccessKey().Matches(keys).Select(m => constants[m.Groups[1].Value]));
        Assert.Contains("AccessKeyGate.Refuses(args)", keys, StringComparison.Ordinal);
        Assert.Contains("AccessKeyGate.Install(", keys, StringComparison.Ordinal);

        var listed = KeymapText.All.Where(k => k.Scope == KeyScope.AccessKey).Select(k => k.Keys["Alt, ".Length..]);
        Assert.Equal(listed.Order(StringComparer.Ordinal), bound.Order(StringComparer.Ordinal));
    }

    /// <summary>The Board rows are handled where the cards are (LaneView.xaml.cs).</summary>
    [Fact]
    public void BoardKeys_AreHandledOnTheCards()
    {
        var lane = File.ReadAllText(Path.Combine(AppDir, "Views", "LaneView.xaml.cs"));

        Assert.Contains("VirtualKey.Home", lane, StringComparison.Ordinal);
        Assert.Contains("VirtualKey.End", lane, StringComparison.Ordinal);
    }

    /// <summary>"Ctrl+Shift+P"-style names of the window's accelerators (<c>Add(VirtualKey.X, VirtualKeyModifiers.Y, ...)</c>).</summary>
    private static List<string> WindowAccelerators()
    {
        var source = File.ReadAllText(Path.Combine(AppDir, "ShellWindow.Keys.cs"));
        var names = new List<string>();
        foreach (Match m in Accelerator().Matches(source))
        {
            var key = m.Groups["key"].Value switch
            {
                "Comma" => ",",
                "VirtualKey.Escape" => "Esc",
                var k when k.StartsWith("VirtualKey.Number", StringComparison.Ordinal) => k["VirtualKey.Number".Length..],
                var k => k["VirtualKey.".Length..],
            };
            var modifiers = m.Groups["mods"].Value;
            var prefix = string.Concat(
                modifiers.Contains("Control", StringComparison.Ordinal) ? "Ctrl+" : string.Empty,
                modifiers.Contains("Shift", StringComparison.Ordinal) ? "Shift+" : string.Empty,
                modifiers.Contains("Menu", StringComparison.Ordinal) ? "Alt+" : string.Empty);
            names.Add(prefix + key);
        }
        Assert.NotEmpty(names);
        return names;
    }

    [GeneratedRegex(@"\bAdd\((?<key>Comma|VirtualKey\.\w+), (?<mods>VirtualKeyModifiers\.\w+(?: \| VirtualKeyModifiers\.\w+)*)")]
    private static partial Regex Accelerator();

    [GeneratedRegex(@"<\w[^<>]*?(?:/>|>)", RegexOptions.Singleline)]
    private static partial Regex StartTag();

    [GeneratedRegex(@"\bAccessKey=""\{x:Bind shell:KeymapText\.(\w+)\}""")]
    private static partial Regex XamlAccessKey();

    [GeneratedRegex(@"\.AccessKey = KeymapText\.(\w+);")]
    private static partial Regex CodeAccessKey();

    /// <summary>The documentation is the list: every binding's keys appear in <c>docs/design/keymap.md</c>.</summary>
    [Fact]
    public void Documentation_ListsEveryBinding()
    {
        var doc = File.ReadAllText(FixtureRepo.SourcePath("docs/design/keymap.md"));

        Assert.All(KeymapText.All, k => Assert.Contains($"| `{k.Keys}` |", doc, StringComparison.Ordinal));
    }
}
