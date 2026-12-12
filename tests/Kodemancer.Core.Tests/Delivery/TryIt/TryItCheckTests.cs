using System.Text.Json;
using Kodemancer.Core.Delivery.TryIt;
using Kodemancer.Core.Tests.Tools.Files;

namespace Kodemancer.Core.Tests.Delivery.TryIt;

/// <summary>
/// M3-22i (owner: "the plan proposes, the final check confirms; it corrects or drops"): the try-it checked against the finished
/// work's files, never inventing a command. The project here is a plain folder; the check reads it as the final check's copy.
/// </summary>
public sealed class TryItCheckTests : IDisposable
{
    private const string Readme = """
        # Robot dog shop

        ## Running the shop

        ```
        $ npm ci
        npm start
        npm test
        ```

        Then open http://localhost:3000. The catalog as data: `curl http://localhost:3000/api/parts`

        ## Contributing

        ```
        npm run lint
        ```
        """;

    private readonly TempWorkspace _ws = new();

    public void Dispose() => _ws.Dispose();

    private static TryItPlan Plan(object value) => TryItFields.Parse(JsonSerializer.SerializeToElement(value)).Value;

    private TryItConfirmation Confirm(object plan, params string[] ran) => TryItCheck.Confirm(Plan(plan), _ws.Root, ran);

    [Fact]
    public void Confirm_EveryCommandInTheReadme_KeepsTheWholeRunTryIt()
    {
        _ws.Write("README.md", Readme);

        var result = Confirm(TryItFieldsTests.Run);

        Assert.Empty(result.Dropped);
        Assert.Empty(result.Replaced);
        Assert.Equal(["npm ci", "npm start", "npm test"], result.Confirmed!.Steps.Select(s => s.Command));
        Assert.Equal("http://localhost:3000", result.Confirmed.LookAt?.Address);
        Assert.Equal("curl http://localhost:3000/api/parts", result.Confirmed.Request?.Command);
        Assert.Equal(new TryItSource("README.md", "Running the shop"), result.Confirmed.Source);
    }

    [Fact]
    public void Confirm_AStepNotInTheProject_IsReplacedByTheOneUnusedLineOfTheSectionWithTheSameAction()
    {
        _ws.Write("README.md", Readme);

        var result = Confirm(new
        {
            kind = "run", summary = "Start it.",
            steps = new object[] { new { label = "Install", command = "npm ci" }, new { label = "Start the shop", command = "npm run start" }, new { label = "Test", command = "npm test" } },
            source = new { file = "README.md", section = "Running the shop" },
        });

        Assert.Equal(["npm ci", "npm start", "npm test"], result.Confirmed!.Steps.Select(s => s.Command));
        Assert.Equal("Start the shop", result.Confirmed.Steps[1].Label);
        Assert.Single(result.Replaced);
    }

    [Fact]
    public void Confirm_AStepWithNoSingleCandidate_IsDropped_NeverInvented()
    {
        _ws.Write("README.md", Readme);

        var result = Confirm(new
        {
            kind = "run", summary = "Start it.",
            steps = new object[] { new { label = "Start", command = "npm run dev" }, new { label = "Serve", command = "python -m http.server" } },
            source = new { file = "README.md", section = "Running the shop" },
        });

        // "npm run dev" has npm lines (ci, start, test) but none that runs `dev`: dropped; python has none.
        Assert.Null(result.Confirmed);
        Assert.Equal(2, result.Dropped.Count);
    }

    [Fact]
    public void Confirm_AnotherCommandOfTheSameProgram_NeverTakesTheStepsTitle_ReviewF02()
    {
        _ws.Write("README.md", "# Shop\n\n## Getting started\n\n```\nnpm install\nnpm test\n```\n");

        var result = Confirm(new
        {
            kind = "run", summary = "Start it.",
            steps = new object[]
            {
                new { label = "Install", command = "npm ci" }, new { label = "Start the shop", command = "npm start" },
                new { label = "Test", command = "npm test" },
            },
            source = new { file = "README.md", section = "Getting started" },
        });

        Assert.Equal([("Test", "npm test")], result.Confirmed!.Steps.Select(s => (s.Label, s.Command)));
        Assert.Empty(result.Replaced);
        Assert.Equal(2, result.Dropped.Count);
    }

    [Fact]
    public void Confirm_TwoLinesWithTheSameAction_IsAmbiguous_Dropped()
    {
        _ws.Write("README.md", "# Shop\n\n## Start\n\n```\nnpm start\nnpm start -- --port 4000\n```\n");

        var result = Confirm(new
        {
            kind = "run", summary = "Start it.",
            steps = new object[] { new { label = "Start", command = "npm run start -- --port 5000" } },
            source = new { file = "README.md", section = "Start" },
        });

        Assert.Null(result.Confirmed);
    }

    [Fact]
    public void Confirm_SourceNamingThePlansOwnSpec_ConfirmsNothingFromIt_ReviewF01()
    {
        // The approved spec holds the planner's commands in backticks: it must never vouch for them.
        _ws.Write(".kodemancer/specs/012/spec.md", "# Spec\n\n## How to try it\nRun `shop serve --demo`.\n\n```\nshop serve --demo\n```\n");
        var plan = new TryItPlan(TryItKind.Run, "Run `shop serve --demo`.")
        {
            Steps = [new TryItStep("Start the shop", "shop serve --demo", null)],
            LookAt = new TryItLookAt("The shop.", "shop serve --demo"),
            Source = new TryItSource(".kodemancer/specs/012/spec.md", "How to try it"),
        };

        var result = TryItCheck.Confirm(plan, _ws.Root, []);

        Assert.Null(result.Confirmed);
        Assert.Contains(result.Dropped, d => d.Contains("shop serve --demo", StringComparison.Ordinal));
    }

    [Fact]
    public void Confirm_LibraryWhereInTheAppFolder_IsNotTheFinishedWork()
    {
        _ws.Write(".kodemancer/specs/012/tasks/T01.md", "export function costOf() {}\n");
        var plan = new TryItPlan(TryItKind.Library, "A part.")
        {
            Where = new TryItWhere(".kodemancer/specs/012/tasks/T01.md", "costOf", "the function"), Usage = "costOf(cart)",
        };

        Assert.Null(TryItCheck.Confirm(plan, _ws.Root, []).Confirmed);
    }

    [Fact]
    public void Confirm_IndentedCodeBlock_Counts_AListItemsIndentedLineDoesNot()
    {
        _ws.Write("README.md", "# Shop\n\nStart it:\n\n    npm start\n\n- a list item\n\n    npm run lint\n");

        var result = Confirm(new
        {
            kind = "run", summary = "Start it.",
            steps = new object[] { new { label = "Start", command = "npm start" }, new { label = "Lint", command = "npm run lint" } },
        });

        Assert.Equal(["npm start"], result.Confirmed!.Steps.Select(s => s.Command));
    }

    [Fact]
    public void Confirm_ACommandTheAppRanAndPassed_IsKeptWithoutAnyGuide()
    {
        var result = Confirm(new
        {
            kind = "none", summary = "Nothing to run.", area = "the order code", why_nothing = "Only the order code is split into parts.",
            proof_command = "npm test -- orders",
        }, "npm test -- orders");

        Assert.Equal("npm test -- orders", result.Confirmed?.ProofCommand);
    }

    [Fact]
    public void Confirm_AddressAndRequestNoGuideHas_AreLeftOut_TheStepsStay()
    {
        _ws.Write("README.md", "# Shop\n\n```\nnpm start\n```\n");

        var result = Confirm(TryItFieldsTests.Run, "npm ci", "npm test");

        Assert.Equal(3, result.Confirmed!.Steps.Count);
        Assert.Null(result.Confirmed.LookAt?.Address);
        Assert.NotNull(result.Confirmed.LookAt); // the planner's sentence stays; only the address needs the project to name it
        Assert.Null(result.Confirmed.Request);
        Assert.Null(result.Confirmed.Source?.Section); // "Running the shop" is not a heading there
    }

    [Fact]
    public void Confirm_TheCodeLineOfAnotherSection_StillCounts_ButOnlyCodeDoes()
    {
        _ws.Write("README.md", Readme + "\nRun npm run build to build it.\n");

        var result = Confirm(new
        {
            kind = "run", summary = "Lint it.",
            steps = new object[] { new { label = "Lint", command = "npm run lint" }, new { label = "Build", command = "npm run build" } },
        });

        Assert.Equal(["npm run lint"], result.Confirmed!.Steps.Select(s => s.Command)); // prose is not a command
    }

    [Fact]
    public void Confirm_LibraryPart_KeepsWhereAndUsageOnlyWhenTheFileHasTheSymbol()
    {
        _ws.Write("src/shipping/cost.ts", "export function shippingCost(cart: Cart, zone: Zone): number { return 0; }\n");
        object Library(string symbol) => new
        {
            kind = "library", summary = "A part to call.", usage = $"{symbol}(cart, \"EU\")   // 12.40, or 0 for orders over 150",
            where = new { path = "src/shipping/cost.ts", symbol, text = "one function that the checkout can call." },
            proof_command = "npm test -- shipping",
        };

        var kept = Confirm(Library("shippingCost"), "npm test -- shipping");
        var gone = Confirm(Library("shippingCosts"));

        Assert.Equal("src/shipping/cost.ts", kept.Confirmed?.Where?.Path);
        Assert.NotNull(kept.Confirmed?.Usage);
        Assert.Null(gone.Confirmed); // neither the part nor a test command is left: nothing to try
    }

    [Fact]
    public void Confirm_WhereOutsideTheProjectOrThroughALink_IsNotRead()
    {
        File.WriteAllText(Path.Combine(_ws.Outside, "cost.ts"), "export function shippingCost() {}\n");
        Assert.Null(TryItCheck.ReadText(_ws.Root, "../" + Path.GetFileName(_ws.Outside) + "/cost.ts", 1024));
        try
        {
            Directory.CreateSymbolicLink(_ws.PathOf("linked"), _ws.Outside);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return; // No symlink privilege (Windows without developer mode): nothing more to prove here.
        }

        Assert.Null(TryItCheck.ReadText(_ws.Root, "linked/cost.ts", 1024));
    }

    [Fact]
    public void Redacted_RunsEveryText()
    {
        var plan = Plan(TryItFieldsTests.Run);

        var redacted = TryItCheck.Redacted(plan, t => t.ToUpperInvariant());

        Assert.Equal("NPM START", redacted.Steps[1].Command);
        Assert.Equal("HTTP://LOCALHOST:3000", redacted.LookAt?.Address);
        Assert.Equal("README.MD", redacted.Source?.File);
    }

    [Theory]
    [InlineData("$ npm ci", "npm ci")]
    [InlineData("  npm   test  -- orders ", "npm test -- orders")]
    [InlineData("PS> dotnet run", "dotnet run")]
    [InlineData(@"PS C:\shop> dotnet run", "dotnet run")]
    [InlineData("npm start # serves on 3000", "npm start")]
    [InlineData("echo \"a #b\"", "echo \"a #b\"")]
    [InlineData("curl http://localhost:3000/#top", "curl http://localhost:3000/#top")]
    public void Normalize_DropsAPromptAndExtraSpaces(string raw, string expected) => Assert.Equal(expected, TryItCheck.Normalize(raw));

    [Theory]
    [InlineData("npm start", "npm start")]
    [InlineData("npm run start -- --port 4000", "npm start")]
    [InlineData("npm run dev", "npm dev")]
    [InlineData("python -m http.server 8000", "python -m http.server")]
    [InlineData("dotnet run --project src/App", "dotnet run")]
    [InlineData("make", "make")]
    public void Action_IsTheProgramAndWhatItRuns(string command, string expected) => Assert.Equal(expected, TryItCheck.Action(command));
}
