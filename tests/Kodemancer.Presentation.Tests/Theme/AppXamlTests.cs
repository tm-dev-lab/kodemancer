using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Kodemancer.Presentation.Review;
using Kodemancer.Presentation.Settings;
using Kodemancer.Presentation.Shell;
using Kodemancer.Testing.Repos;

namespace Kodemancer.Presentation.Tests.Theme;

/// <summary>
/// The app's XAML cannot be compiled on Linux (M3-01), so this checks what a Windows-only build would catch late:
/// well-formed files, every Km resource defined, every x:Bind path and function present, every handler written, the
/// S3b commands equal to what runs, and each embedded font's family equal to the name the resources ask for.
/// </summary>
public sealed partial class AppXamlTests
{
    private static readonly string AppDir = FixtureRepo.SourcePath("src/Kodemancer.App");

    private static IEnumerable<string> XamlFiles() => Directory.EnumerateFiles(AppDir, "*.xaml", SearchOption.AllDirectories)
        .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                    && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal));

    /// <summary>Which view model each file's <c>ViewModel.</c> paths bind to.</summary>
    private static readonly Dictionary<string, Type> ViewModels = new(StringComparer.Ordinal)
    {
        ["ShellWindow.xaml"] = typeof(ShellViewModel),
        ["StartView.xaml"] = typeof(StartViewModel),
        ["CreateGitDialog.xaml"] = typeof(StartViewModel),
        ["BoardView.xaml"] = typeof(BoardHostViewModel),
        ["LaneView.xaml"] = typeof(BoardHostViewModel),
        ["BoardListsView.xaml"] = typeof(BoardHostViewModel),
        ["CardView.xaml"] = typeof(CardViewModel),
        ["SpendDetailsView.xaml"] = typeof(LaneViewModel),
        ["AutonomyConsentDialog.xaml"] = typeof(AutonomyConsentViewModel),
        ["ConversationView.xaml"] = typeof(ConversationViewModel),
        ["NewFeaturePanel.xaml"] = typeof(NewFeatureViewModel),
        ["PausedBanner.xaml"] = typeof(BoardHostViewModel),
        ["SpendNoticeView.xaml"] = typeof(BoardHostViewModel),
        ["StoppedView.xaml"] = typeof(BoardHostViewModel),
        ["RaiseLimitPanel.xaml"] = typeof(RaiseLimitViewModel),
        ["SettingsView.xaml"] = typeof(SettingsViewModel),
        ["ServicesCard.xaml"] = typeof(SettingsViewModel),
        ["SpendingLimitsCard.xaml"] = typeof(SettingsViewModel),
        ["AppearanceCard.xaml"] = typeof(SettingsViewModel),
        ["AddServicePanel.xaml"] = typeof(AddServiceViewModel),
        ["ModelsPage.xaml"] = typeof(TiersViewModel),
        ["CommandsPage.xaml"] = typeof(CommandsViewModel),
        ["CloseRunningDialog.xaml"] = typeof(CloseRunningViewModel),
        ["IdentityForm.xaml"] = typeof(IdentityFormViewModel), // M3-38
        ["ApprovalPanel.xaml"] = typeof(ApprovalPanelViewModel),
        ["IntakePanel.xaml"] = typeof(Kodemancer.Presentation.Intake.IntakeViewModel), // M3-23
        ["ProfilePage.xaml"] = typeof(Kodemancer.Presentation.Intake.ProfileViewModel),
        ["DecisionPanel.xaml"] = typeof(DecisionPanelViewModel),
        ["BudgetPanel.xaml"] = typeof(BudgetPanelViewModel),
        ["WaitPanelView.xaml"] = typeof(WaitPanelViewModel),
        ["NeedsYouView.xaml"] = typeof(NeedsYouViewModel),
        ["ReviewView.xaml"] = typeof(ReviewViewModel),
        ["DiffView.xaml"] = typeof(ReviewViewModel),
        ["ProofPanel.xaml"] = typeof(ReviewViewModel),
        ["FinalCheckView.xaml"] = typeof(Kodemancer.Presentation.Finish.FinishViewModel),
        ["DeliveryView.xaml"] = typeof(Kodemancer.Presentation.Finish.FinishViewModel),
        ["ReportView.xaml"] = typeof(Kodemancer.Presentation.Finish.FinishViewModel),
        ["SameFileView.xaml"] = typeof(Kodemancer.Presentation.Finish.FinishViewModel), // M3-39
        ["FixView.xaml"] = typeof(Kodemancer.Presentation.Fix.FixViewModel), // M3-33
        ["HostSetupPage.xaml"] = typeof(HostSetupViewModel), // M3-11
        ["SetupCommandRowView.xaml"] = typeof(SetupCommandRow),
        ["FinalCheckPanel.xaml"] = typeof(BoardHostViewModel), // M3-22h
        ["EndingBannerView.xaml"] = typeof(EndingsViewModel),
        ["TryItCardView.xaml"] = typeof(Kodemancer.Presentation.Finish.FinishViewModel), // M3-22i
        ["PlanTryItView.xaml"] = typeof(ConversationViewModel),
    };

    /// <summary>The static classes whose members the XAML binds (<c>shell:ShellText.Board</c>).</summary>
    private static readonly Dictionary<string, Type> StaticTypes = new(StringComparer.Ordinal)
    {
        ["ShellText"] = typeof(ShellText),
        ["ShellCodes"] = typeof(ShellCodes),
        ["BoardText"] = typeof(BoardText),
        ["AutonomyText"] = typeof(AutonomyText),
        ["ConversationText"] = typeof(ConversationText),
        ["SettingsText"] = typeof(SettingsText),
        ["ModelsText"] = typeof(ModelsText),
        ["CommandsText"] = typeof(CommandsText),
        ["ServicePresets"] = typeof(ServicePresets),
        ["EffortOption"] = typeof(EffortOption),
        ["TiersViewModel"] = typeof(TiersViewModel),
        ["RunText"] = typeof(RunText),
        ["NeedsYouText"] = typeof(NeedsYouText),
        ["ReviewText"] = typeof(ReviewText),
        ["FinishText"] = typeof(Kodemancer.Presentation.Finish.FinishText),
        ["SameFileText"] = typeof(Kodemancer.Presentation.Finish.SameFileText), // M3-39
        ["SpendText"] = typeof(SpendText),
        ["HostSetupText"] = typeof(HostSetupText), // M3-11
        ["IntakeText"] = typeof(Kodemancer.Presentation.Intake.IntakeText), // M3-23
        ["ProfileText"] = typeof(Kodemancer.Presentation.Intake.ProfileText),
        ["FixText"] = typeof(Kodemancer.Presentation.Fix.FixText), // M3-33
        ["KeymapText"] = typeof(KeymapText), // M3-16: the access keys
    };

    [Fact]
    public void Files_AreWellFormedXml()
    {
        Assert.NotEmpty(XamlFiles());
        foreach (var file in XamlFiles())
            _ = XDocument.Load(file);
    }

    [Fact]
    public void StartTags_NoneSplitAfterAnotherElementOnItsLine()
    {
        // The XAML compiler puts the x:ConnectionId of such a tag inside the previous element's "/>" (WMC0610, M3-05).
        foreach (var file in XamlFiles())
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i].TrimEnd();
                var open = line.LastIndexOf('<');
                var split = open > 0 && open + 1 < line.Length && char.IsLetter(line[open + 1])
                            && !line.AsSpan(open).Contains('>') && line.AsSpan(0, open).Contains('>');
                Assert.False(split, $"{Path.GetFileName(file)}:{i + 1} starts a tag after another element and ends before its '>'");
            }
        }
    }

    [Fact]
    public void Runs_HaveNoXBind()
    {
        // One way to set inline text (M3-05): named Runs filled from code-behind, not x:Bind on Run.
        foreach (var file in XamlFiles())
        {
            var bound = XDocument.Load(file).Descendants().Where(e => e.Name.LocalName == "Run")
                .SelectMany(e => e.Attributes()).FirstOrDefault(a => a.Value.Contains("x:Bind", StringComparison.Ordinal));
            Assert.True(bound is null, $"{Path.GetFileName(file)}: Run.{bound?.Name.LocalName} uses x:Bind");
        }
    }

    [Fact]
    public void Attributes_NoneIsWhitespaceOnly()
    {
        // The XBF compiler rejects a whitespace-only attribute such as <Run Text=" " /> (WMC0610, 0xc00cee23).
        foreach (var file in XamlFiles())
        {
            var blank = XDocument.Load(file, LoadOptions.PreserveWhitespace).Descendants().SelectMany(e => e.Attributes())
                .FirstOrDefault(a => a.Value.Length > 0 && string.IsNullOrWhiteSpace(a.Value));
            Assert.True(blank is null, $"{Path.GetFileName(file)}: {blank?.Parent?.Name.LocalName}.{blank?.Name.LocalName} is whitespace-only");
        }
    }

    [Fact]
    public void Resources_EveryKmKeyUsedIsDefined()
    {
        var defined = XamlFiles().SelectMany(f => KeyAttribute().Matches(File.ReadAllText(f)).Select(m => m.Groups[1].Value)).ToHashSet();
        foreach (var file in XamlFiles())
        {
            foreach (Match m in ResourceUse().Matches(File.ReadAllText(file)))
                Assert.True(defined.Contains(m.Groups[1].Value), $"{Path.GetFileName(file)} uses {m.Groups[1].Value}, which no dictionary defines");
        }
    }

    [Fact]
    public void Bindings_StaticTextAndCodesExist()
    {
        foreach (var file in XamlFiles())
        {
            foreach (Match m in StaticMember().Matches(File.ReadAllText(file)))
            {
                var type = StaticTypes[m.Groups[1].Value];
                Assert.True(type.GetField(m.Groups[2].Value, BindingFlags.Public | BindingFlags.Static) is not null
                            || type.GetProperty(m.Groups[2].Value, BindingFlags.Public | BindingFlags.Static) is not null,
                    $"{Path.GetFileName(file)}: {type.Name}.{m.Groups[2].Value} does not exist");
            }
        }
    }

    [Fact]
    public void Bindings_UiFunctionsExist()
    {
        var ui = string.Concat(Directory.EnumerateFiles(Path.Combine(AppDir, "Views"), "Ui*.cs").Order(StringComparer.Ordinal).Select(File.ReadAllText)); // M3-13: Ui is partial
        foreach (var file in XamlFiles())
        {
            foreach (Match m in UiCall().Matches(File.ReadAllText(file)))
                Assert.Matches(new Regex(@"public static \w+\?? " + m.Groups[1].Value + @"\("), ui);
        }
    }

    /// <summary>M3-11: the host-setup page's own helpers (<c>local:SetupUi.Details(…)</c>) exist in <c>SetupUi.cs</c>.</summary>
    /// <summary>M3-23: the intake panel's own helpers (<c>local:IntakeUi.NewProject(…)</c>) exist in <c>IntakeUi.cs</c>.</summary>
    [Fact]
    public void Bindings_IntakeUiFunctionsExist()
    {
        var helpers = File.ReadAllText(Path.Combine(AppDir, "Views", "IntakeUi.cs"));
        var calls = 0;
        foreach (var file in XamlFiles())
        {
            foreach (Match m in IntakeUiCall().Matches(File.ReadAllText(file)))
            {
                Assert.Matches(new Regex(@"public static \w+\?? " + m.Groups[1].Value + @"\("), helpers);
                calls++;
            }
        }
        Assert.True(calls > 0, "the Board and the intake panel bind their helpers");
    }

    [Fact]
    public void Bindings_SetupUiFunctionsExist()
    {
        var helpers = File.ReadAllText(Path.Combine(AppDir, "Views", "SetupUi.cs"));
        var calls = 0;
        foreach (var file in XamlFiles())
        {
            foreach (Match m in SetupUiCall().Matches(File.ReadAllText(file)))
            {
                Assert.Matches(new Regex(@"public static \w+\?? " + m.Groups[1].Value + @"\("), helpers);
                calls++;
            }
        }
        Assert.True(calls > 0, "the host-setup page binds its helpers");
    }

    /// <summary>M3-22f: the narrow-window helpers (<c>local:Narrow.SideEdge(…)</c>) exist in <c>Narrow.cs</c>.</summary>
    [Fact]
    public void Bindings_NarrowFunctionsExist()
    {
        var helpers = File.ReadAllText(Path.Combine(AppDir, "Views", "Narrow.cs"));
        var calls = 0;
        foreach (var file in XamlFiles())
        {
            foreach (Match m in NarrowCall().Matches(File.ReadAllText(file)))
            {
                Assert.Matches(new Regex(@"public static \w+\?? " + m.Groups[1].Value + @"\("), helpers);
                calls++;
            }
        }
        Assert.True(calls > 0, "the stacked panes bind their edges and gaps");
    }

    [Fact]
    public void Bindings_ViewModelPathsExist()
    {
        foreach (var file in XamlFiles())
        {
            var text = File.ReadAllText(file);
            var paths = ViewModelPath().Matches(text).Select(m => m.Groups[1].Value).ToList();
            if (paths.Count == 0)
                continue;
            Assert.True(ViewModels.TryGetValue(Path.GetFileName(file), out var root), $"{Path.GetFileName(file)} binds ViewModel without a known type");
            foreach (var path in paths)
            {
                var type = root;
                foreach (var part in path.Split('.'))
                {
                    var property = type.GetProperty(part, BindingFlags.Public | BindingFlags.Instance);
                    Assert.True(property is not null, $"{Path.GetFileName(file)}: ViewModel.{path} ({type.Name}.{part}) does not exist");
                    type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
                }
            }
        }
    }

    [Fact]
    public void Bindings_RecentRowTemplateMembersExist()
    {
        var text = File.ReadAllText(Path.Combine(AppDir, "Views", "StartView.xaml"));
        var template = text[text.IndexOf("x:DataType=\"shell:RecentProjectRow\"", StringComparison.Ordinal)..];
        foreach (Match m in TemplateBinding().Matches(template))
            Assert.NotNull(typeof(RecentProjectRow).GetProperty(m.Groups[1].Value));
    }

    /// <summary>Every <c>DataTemplate x:DataType="shell:T"</c>: each plain path and each function argument is a property of T (M3-06 rows).</summary>
    [Fact]
    public void Bindings_EveryDataTemplateMemberExists()
    {
        var checkedTemplates = 0;
        foreach (var file in XamlFiles())
        {
            foreach (var template in XDocument.Load(file).Descendants().Where(e => e.Name.LocalName == "DataTemplate"))
            {
                var dataType = template.Attributes().FirstOrDefault(a => a.Name.LocalName == "DataType")?.Value;
                // M3-15: Settings' rows live in Presentation.Settings (settings:).
                var space = dataType?.StartsWith("shell:", StringComparison.Ordinal) == true ? "Shell"
                    : dataType?.StartsWith("settings:", StringComparison.Ordinal) == true ? "Settings"
                    : dataType?.StartsWith("review:", StringComparison.Ordinal) == true ? "Review" // M3-12
                    : dataType?.StartsWith("intake:", StringComparison.Ordinal) == true ? "Intake" // M3-23
                    : dataType?.StartsWith("finish:", StringComparison.Ordinal) == true ? "Finish" // M3-13
                    : dataType?.StartsWith("fix:", StringComparison.Ordinal) == true ? "Fix" : null; // M3-33
                if (dataType is null || space is null)
                    continue;
                var type = typeof(ShellText).Assembly.GetType("Kodemancer.Presentation." + space + "." + dataType[(dataType.IndexOf(':', StringComparison.Ordinal) + 1)..]);
                Assert.True(type is not null, $"{Path.GetFileName(file)}: {dataType} is not a Presentation type");
                // A template nested in this one (M3-14: a question's options) binds its own type: checked on its own.
                var own = new XElement(template);
                own.Descendants().Where(e => e.Name.LocalName == "DataTemplate").ToList().ForEach(e => e.Remove());
                var xml = own.ToString();
                var members = TemplateBinding().Matches(xml).Select(m => m.Groups[1].Value)
                    .Concat(TemplateFunctionArgument().Matches(xml).Select(m => m.Groups[1].Value));
                foreach (var member in members)
                    Assert.True(type.GetProperty(member) is not null, $"{Path.GetFileName(file)}: {type.Name}.{member} does not exist");
                checkedTemplates++;
            }
        }
        Assert.True(checkedTemplates >= 3, "the recent row, In line and Ideas templates are checked");
    }

    [Fact]
    public void Handlers_EveryEventHandlerIsWritten()
    {
        foreach (var file in XamlFiles())
        {
            var code = File.Exists(file + ".cs") ? File.ReadAllText(file + ".cs") : string.Empty;
            foreach (Match m in Handler().Matches(File.ReadAllText(file)))
                Assert.True(code.Contains(" " + m.Groups[1].Value + "(", StringComparison.Ordinal), $"{Path.GetFileName(file)}: handler {m.Groups[1].Value} is missing");
        }
    }

    [Fact]
    public void CreateGitDialog_ShowsExactlyTheCommandsThatRun()
    {
        var dialog = XDocument.Load(Path.Combine(AppDir, "Views", "CreateGitDialog.xaml"));
        var shown = dialog.Descendants().Select(e => (string?)e.Attribute("Text")).Where(t => t?.StartsWith("git ", StringComparison.Ordinal) == true).ToList();

        Assert.Equal(["git " + string.Join(' ', GitRepositoryCreator.InitArgs), "git commit --allow-empty -m \"Initial commit\""], shown);
        Assert.Equal(["commit", "--allow-empty", "-m", "Initial commit"], GitRepositoryCreator.CommitArgs);
    }

    [Fact]
    public void Fonts_FamilyAfterTheHashIsTheFontsOwnFamily()
    {
        var tokens = File.ReadAllText(Path.Combine(AppDir, "Themes", "Tokens.xaml"));
        var fonts = FontUri().Matches(tokens);
        Assert.Equal(2, fonts.Count);
        foreach (Match m in fonts)
        {
            var file = Path.Combine(AppDir, "Assets", "Fonts", m.Groups[1].Value);
            Assert.Equal(m.Groups[2].Value, FamilyName(File.ReadAllBytes(file)));
            Assert.True(File.Exists(Path.Combine(AppDir, "Assets", "Fonts", Path.GetFileNameWithoutExtension(file) + "-OFL.txt")), "licence next to " + file);
        }
    }

    /// <summary>The typographic family (name ID 16) when present, else the family (ID 1), Windows platform, UTF-16 BE.</summary>
    private static string? FamilyName(byte[] font)
    {
        static int U16(byte[] b, int at) => (b[at] << 8) | b[at + 1];
        static int U32(byte[] b, int at) => (U16(b, at) << 16) | U16(b, at + 2);
        var tables = U16(font, 4);
        for (var i = 0; i < tables; i++)
        {
            var record = 12 + (16 * i);
            if (Encoding.ASCII.GetString(font, record, 4) != "name")
                continue;
            var table = U32(font, record + 8);
            var count = U16(font, table + 2);
            var strings = table + U16(font, table + 4);
            var names = new Dictionary<int, string>();
            for (var j = 0; j < count; j++)
            {
                var n = table + 6 + (12 * j);
                if (U16(font, n) == 3 && U16(font, n + 6) is 1 or 16)
                    names[U16(font, n + 6)] = Encoding.BigEndianUnicode.GetString(font, strings + U16(font, n + 10), U16(font, n + 8));
            }
            return names.TryGetValue(16, out var typographic) ? typographic : names.GetValueOrDefault(1);
        }
        return null;
    }

    [GeneratedRegex("x:Key=\"(\\w+)\"")]
    private static partial Regex KeyAttribute();

    [GeneratedRegex(@"\{(?:StaticResource|ThemeResource) (Km\w+)\}")]
    private static partial Regex ResourceUse();

    [GeneratedRegex(@"(?:shell|settings|review|intake|finish|fix):(FixText|IntakeText|ProfileText|ShellText|ShellCodes|BoardText|AutonomyText|ConversationText|SettingsText|ModelsText|CommandsText|ServicePresets|EffortOption|TiersViewModel|RunText|NeedsYouText|ReviewText|HostSetupText|FinishText|KeymapText)\.(\w+)")]
    private static partial Regex StaticMember();

    [GeneratedRegex(@"(?:local|views):Ui\.(\w+)\(")]
    private static partial Regex UiCall();

    [GeneratedRegex(@"(?:local|views):SetupUi\.(\w+)\(")]
    private static partial Regex SetupUiCall();

    [GeneratedRegex(@"(?:local|views):IntakeUi\.(\w+)\(")]
    private static partial Regex IntakeUiCall();

    [GeneratedRegex(@"(?:local|views):Narrow\.(\w+)\(")]
    private static partial Regex NarrowCall();

    [GeneratedRegex(@"\bViewModel\.([A-Za-z][\w.]*)")]
    private static partial Regex ViewModelPath();

    [GeneratedRegex(@"\{x:Bind (\w+)(?:[,}])")]
    private static partial Regex TemplateBinding();

    [GeneratedRegex(@"\{x:Bind (?:local|views):Ui\.\w+\((\w+)\)")]
    private static partial Regex TemplateFunctionArgument();

    [GeneratedRegex("\\b(?:Click|Toggled|SelectionChanged|ItemInvoked|DisplayModeChanged|PaneOpened|PaneClosed|Loaded|LostFocus|GotFocus|KeyDown|Checked|ElementPrepared|ElementClearing|ItemClick|TextChanged|QuerySubmitted)=\"(\\w+)\"")]
    private static partial Regex Handler();

    [GeneratedRegex(@"ms-appx:///Assets/Fonts/([\w.]+)#([^<]+)<")]
    private static partial Regex FontUri();
}
