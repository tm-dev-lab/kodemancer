using Kodemancer.Core.Binding;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Autonomy;
using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Models;
using Kodemancer.Core.Tools.Files;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Core.Tests.Delivery.Autonomy;

/// <summary>M3-24: the pure pieces of Autonomous mode: the careful answer (4), the scope gate (2), the rewrite contract (3).</summary>
public sealed class AutonomyDecisionsTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private static readonly TaskDocument Task = new("T1", "Add export", [], ["src/**"], TaskTier.Normal, [], ["dotnet test"], ["C1"],
        "Export invoices", ["Exports a PDF", "Keeps totals"], []);

    private readonly string _repo = Directory.CreateTempSubdirectory("km-rewrite-").FullName;

    public void Dispose() => Directory.Delete(_repo, recursive: true);

    private static ExecutorResult Asked(ExecutorQuestion? q, ScopeRequest? s) => new([], [], [], "", s, q);

    [Fact]
    public void For_QuestionWithOptions_TakesTheFirstTheContractsMostCarefulAndListsTheOthers()
    {
        var (decision, note) = CarefulAnswer.For(Asked(new ExecutorQuestion("Delete old rows?", ["keep them", "delete them"]), null), Now);

        Assert.Equal((DecisionKind.QuestionAnswered, AutonomyCodes.MostCarefulOption, Now), (decision.Kind, decision.Reason, decision.At));
        Assert.Equal(["Delete old rows?", "chosen: keep them", "not taken: delete them"], decision.Details);
        Assert.Contains("keep them", note, StringComparison.Ordinal);
    }

    [Fact]
    public void For_QuestionWithoutOptions_InventsNoChoice()
    {
        var (decision, note) = CarefulAnswer.For(Asked(new ExecutorQuestion("How?", []), null), Now);

        Assert.Equal(AutonomyCodes.NoOptions, decision.Reason);
        Assert.Equal(["How?"], decision.Details);
        Assert.Contains("changes the least", note, StringComparison.Ordinal);
    }

    [Fact]
    public void For_NeedsScope_GoesOnTheReviewerJudges()
    {
        var (decision, note) = CarefulAnswer.For(Asked(null, new ScopeRequest(["docs/a.md"], "guide")), Now);

        Assert.Equal((DecisionKind.ScopeRequested, AutonomyCodes.ReviewerJudgesScope), (decision.Kind, decision.Reason));
        Assert.Equal(["guide", "docs/a.md"], decision.Details);
        Assert.Contains("the reviewer judges", note, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CheckWriteAsync_AutonomousOutsideScope_GoesAheadButNeverTheAppFolder_DLV024()
    {
        var gate = new ScopeWriteGate(["src/**"], acceptOutside: true);

        Assert.True((await gate.CheckWriteAsync(new WriteGateRequest("write_file", "docs/a.md", "x"), CancellationToken.None)).Allowed);
        Assert.False((await gate.CheckWriteAsync(new WriteGateRequest("write_file", ".kodemancer/state/S1.json", "x"), CancellationToken.None)).Allowed);
        Assert.False((await new ScopeWriteGate(["src/**"]).CheckWriteAsync(new WriteGateRequest("write_file", "docs/a.md", "x"), CancellationToken.None)).Allowed);
    }

    [Fact]
    public void Check_KeepsEveryCriterionFirstAndInOrder_MayAdd()
    {
        Assert.Null(new TaskRewrite("t", "o", ["Exports a PDF", "Keeps totals", "Handles empty"], ["src/**", "docs/**"], TaskTier.Complex).Check(Task));
        Assert.Equal(AutonomyCodes.RewriteInvalid, new TaskRewrite("t", "o", ["Exports a PDF"], ["src/**"], TaskTier.Normal).Check(Task)!.Code);
        Assert.NotNull(new TaskRewrite("t", "o", ["Keeps totals", "Exports a PDF"], ["src/**"], TaskTier.Normal).Check(Task));
        Assert.NotNull(new TaskRewrite("t", " ", ["Exports a PDF", "Keeps totals"], ["src/**"], TaskTier.Normal).Check(Task));
    }

    [Theory]
    [InlineData("Add export\nand more")] // DLV-063: the title is the commit subject, one line
    [InlineData("Add export\r")]
    public void Check_TitleNotOneLine_Refused_F03(string title) =>
        Assert.Equal(AutonomyCodes.RewriteInvalid, new TaskRewrite(title, "o", Task.Criteria, ["src/**"], TaskTier.Normal).Check(Task)!.Code);

    [Theory]
    [InlineData("/etc/**")]
    [InlineData("\\\\server\\share\\**")]
    [InlineData("C:/Users/**")]
    [InlineData("~/notes/**")]
    [InlineData("src/../../other/**")]
    [InlineData(".git/hooks/*")]
    [InlineData(".kodemancer/**")]
    [InlineData("src/a\tb")]
    public void Check_ScopeGlobNotRelativeInsideTheProject_Refused_F03(string glob)
    {
        var refused = new TaskRewrite("t", "o", Task.Criteria, ["src/**", glob], TaskTier.Normal).Check(Task);

        Assert.Equal(AutonomyCodes.RewriteInvalid, refused?.Code);
        Assert.Contains(glob, refused!.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("**")]
    [InlineData("./docs/*.md")]
    [InlineData("src\\export\\**")]
    public void Check_RelativeScopeGlob_Accepted_F03(string glob) =>
        Assert.Null(new TaskRewrite("t", "o", Task.Criteria, [glob], TaskTier.Normal).Check(Task));

    [Fact]
    public void AppliesTo_OnlyTheApprovalItWasMadeFrom_F01()
    {
        var rewrite = new TaskRewrite("t", "o", Task.Criteria, ["src/**"], TaskTier.Normal) { FromHash = "abc" };

        Assert.True(rewrite.AppliesTo("ABC", "abc"));
        Assert.False(rewrite.AppliesTo("def", "abc")); // approved again
        Assert.False(rewrite.AppliesTo("abc", "def")); // the file was edited
        Assert.False((rewrite with { FromHash = null }).AppliesTo(null, null)); // never bound: fail closed
        Assert.NotEqual(rewrite, rewrite with { FromHash = "def" });
    }

    [Fact]
    public void Apply_ProofDependenciesAndCoversNeverChange()
    {
        var applied = new TaskRewrite("t2", "o2", ["Exports a PDF", "Keeps totals", "More"], ["lib/**"], TaskTier.Complex).Apply(Task);

        Assert.Equal((Task.Id, Task.Proof, Task.Covers, Task.DependsOn), (applied.Id, applied.Proof, applied.Covers, applied.DependsOn));
        Assert.Equal(("t2", "o2", TaskTier.Complex), (applied.Title, applied.Objective, applied.Tier));
    }

    [Theory]
    [InlineData("""{"title":"t","objective":"o","criteria":["a"],"scope":["s"],"tier":"complex"}""", null)]
    [InlineData("""Sure: {"title":"t","objective":"o","criteria":["a"],"scope":[],"tier":"simple"} done""", null)]
    [InlineData("""{"title":"t","objective":"o","criteria":["a"],"scope":["s"],"tier":"huge"}""", "tier")]
    [InlineData("""{"title":"t","objective":"o","criteria":["a"],"scope":["s"],"tier":"normal","proof":["x"]}""", "unknown field")]
    [InlineData("""{"title":"t","objective":"o","criteria":"a","scope":["s"],"tier":"normal"}""", "arrays")]
    [InlineData("""[1]""", "no JSON object")]
    [InlineData("""no json""", "no JSON object")]
    public void Parse_StrictShape(string reply, string? error)
    {
        var parsed = ModelTaskRewriter.Parse(reply);

        Assert.Equal(error is null, parsed.IsSuccess);
        if (error is not null)
            Assert.Contains(error, parsed.Error.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RewriteAsync_OneJsonCallRedactedAndSpendRecorded_DLV048()
    {
        var key = "sk-" + "abcdefghijklmnop1234";
        var backend = new FakeModelBackend([ScriptedTurn.FromText("""{"title":"t","objective":"o","criteria":["Exports a PDF","Keeps totals"],"scope":["src/**"],"tier":"complex"}""",
            new Usage(100, 20, 0, 0, null))]);
        var model = new ResolvedModel(Tier.Deep, "c1", "deep-model", null, ProtocolFamily.ChatCompletions, null, backend);
        var block = new BlockInfo("rejections", BlockClass.Quality, "rejected 3 times");
        var findings = new[] { new Finding("F-1", FindingSeverity.High, "a.cs:1", "leaks " + key, "no leak", "fix", FindingStatus.Open) };

        var result = await new ModelTaskRewriter(() => model, () => Now).RewriteAsync(new RewriteRequest(_repo, "S1", Task, findings, block, "boom"), CancellationToken.None);

        Assert.True(result.IsSuccess, result.ToString());
        Assert.Equal(TaskTier.Complex, result.Value.Tier);
        var sent = Assert.Single(backend.Requests);
        Assert.True(sent.ResponseJson);
        Assert.Empty(sent.Tools);
        Assert.DoesNotContain(key, sent.Messages[1].Text, StringComparison.Ordinal);
        Assert.Contains("rejections: rejected 3 times", sent.Messages[1].Text, StringComparison.Ordinal);
        var spend = SpendLog.Read(new DeliveryPaths(_repo).SpendFile("S1")).Value;
        Assert.Equal(120, spend.ForTask("T1").InputTokens + spend.ForTask("T1").OutputTokens);
    }

    [Fact]
    public async Task RewriteAsync_ModelFails_CodedResult()
    {
        var backend = new FakeModelBackend([ScriptedTurn.FromError(new ProviderError.Timeout())]);
        var model = new ResolvedModel(Tier.Deep, "c1", "deep-model", null, ProtocolFamily.ChatCompletions, null, backend);

        var result = await new ModelTaskRewriter(() => model).RewriteAsync(
            new RewriteRequest(_repo, "S1", Task, [], new BlockInfo("rejections", BlockClass.Quality, "x"), null), CancellationToken.None);

        Assert.Equal(AutonomyCodes.RewriteFailed, result.Error.Code);
    }
}
