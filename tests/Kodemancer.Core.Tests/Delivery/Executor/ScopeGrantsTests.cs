using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Models;
using Kodemancer.Core.Tools.Files;

namespace Kodemancer.Core.Tests.Delivery.Executor;

/// <summary>M3-34: what a scope request can be granted, the grant as an answer, and the gate that enforces it.</summary>
public sealed class ScopeGrantsTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 11, 9, 0, 0, TimeSpan.Zero);

    private static TaskState Asking(params string[] paths) => new()
    {
        TaskId = "T1",
        Status = DeliveryTaskStatus.NeedsYou,
        ResumeStatus = DeliveryTaskStatus.InProgress,
        NeedsYou = [new NeedsYouRecord(NeedsYouKind.NeedsScope, "needs_scope: " + string.Join(", ", paths) + ": why", At)],
        LastResult = new ExecutorResult([], [], [], "s", new ScopeRequest(paths, "why"), null),
    };

    [Theory]
    [InlineData("docs/api.md", "docs/api.md")]
    [InlineData("docs\\api.md", "docs/api.md")]
    [InlineData("./CHANGELOG.md", "CHANGELOG.md")]
    public void Check_ExactRelativePath_IsGrantableNormalised(string raw, string expected)
    {
        var check = ScopeGrants.Check([raw]);

        Assert.Equal([expected], check.Grantable);
        Assert.Empty(check.Refused);
    }

    [Theory]
    [InlineData("../outside.txt", ScopeGrants.OutsideRepository)]
    [InlineData("/etc/passwd", ScopeGrants.OutsideRepository)]
    [InlineData("C:\\Windows\\win.ini", ScopeGrants.OutsideRepository)]
    [InlineData("\\\\server\\share\\x", ScopeGrants.OutsideRepository)]
    [InlineData("docs/../../x", ScopeGrants.OutsideRepository)]
    [InlineData("", ScopeGrants.OutsideRepository)]
    [InlineData(".git/config", ScopeGrants.ProtectedPath)]
    [InlineData("src/.GIT/hooks/pre-commit", ScopeGrants.ProtectedPath)]
    [InlineData(".kodemancer/state/S1.json", ScopeGrants.ProtectedPath)]
    [InlineData(".github/workflows/ci.yml", ScopeGrants.ProtectedPath)]
    [InlineData(".vscode/tasks.json", ScopeGrants.ProtectedPath)]
    [InlineData("GIT~1/config", ScopeGrants.ProtectedPath)]
    [InlineData("src/*.ts", ScopeGrants.NotOneFile)]
    [InlineData("docs/**", ScopeGrants.NotOneFile)]
    [InlineData("docs/", ScopeGrants.NotOneFile)]
    [InlineData(".", ScopeGrants.NotOneFile)]
    [InlineData("docs/api\u202Edm.md", ScopeGrants.UnsafeName)] // a right-to-left override shows another name
    [InlineData("docs/a\u200Bpi.md", ScopeGrants.UnsafeName)] // a zero-width space
    [InlineData("docs/api.md.", ScopeGrants.UnsafeName)] // Windows writes docs/api.md
    [InlineData("docs /api.md", ScopeGrants.UnsafeName)] // Windows drops the space: docs/api.md
    public void Check_OutsideProtectedOrPattern_IsRefusedWithACode_LTP041(string raw, string code)
    {
        var check = ScopeGrants.Check([raw]);

        Assert.Empty(check.Grantable);
        Assert.Equal(code, Assert.Single(check.Refused).Code);
    }

    [Fact]
    public void Requested_TheSameFileAskedTwice_IsListedOnce_SoTheCountsAgree()
    {
        var task = Asking("docs/api.md", "./Docs/API.md", "docs\\api.md", "CHANGELOG.md");

        Assert.Equal(["docs/api.md", "CHANGELOG.md"], ScopeGrants.Requested(task));
        Assert.Equal(2, ScopeGrants.Offer(task).Grantable.Count);
    }

    [Fact]
    public void Apply_AllowFiles_ShownPathsStillAsked_Grants()
    {
        var applied = Unblock.Apply(Asking("docs/api.md", "CHANGELOG.md"), TaskTier.Normal, Unblock.AllowFilesId, null, At, ["changelog.md", "./docs/api.md"]);

        Assert.Equal(["docs/api.md", "CHANGELOG.md"], ScopeGrants.Granted(applied.Value));
    }

    [Theory]
    [InlineData("docs/api.md")] // one of them only
    [InlineData("docs/other.md,CHANGELOG.md")] // another request
    [InlineData("")] // nothing shown
    public void Apply_AllowFiles_ShownPathsDifferFromTheSavedRequest_RefusedAndNothingGranted_F01(string shown)
    {
        var task = Asking("docs/api.md", "CHANGELOG.md");

        var refused = Unblock.Apply(task, TaskTier.Normal, Unblock.AllowFilesId, null, At, shown.Split(',', StringSplitOptions.RemoveEmptyEntries));

        Assert.Equal(ScopeGrants.RequestChanged, refused.Error.Code);
    }

    [Fact]
    public void Apply_AllowFiles_ShownButNowEverythingRefused_SaysTheRequestChanged_F01()
    {
        Assert.Equal(ScopeGrants.RequestChanged, Unblock.Apply(Asking(".git/config"), TaskTier.Normal, Unblock.AllowFilesId, null, At, ["docs/api.md"]).Error.Code);
    }

    [Fact]
    public void Brief_OnlyGrantsNoScope_SaysSoInsteadOfAnEmptyHeading()
    {
        var brief = ExecutorBrief.Build(new BriefInput(ExecutorBriefTests.Task(scope: []), [], []) { Granted = ["docs/api.md"] });

        Assert.Contains("## Scope (you may write only here)\n- (none beyond the files the human allowed, below)\n", brief, StringComparison.Ordinal);
    }

    [Fact]
    public void OptionsFor_ScopeRequestWithAGrantablePath_OffersAllowFilesFirst()
    {
        Assert.Equal([Unblock.AllowFilesId, "continue", "revise_task"], Unblock.OptionsFor(Asking("docs/api.md"), TaskTier.Normal).Select(o => o.Id));
    }

    [Fact]
    public void OptionsFor_OnlyRefusedPaths_DoesNotOfferTheGrant()
    {
        Assert.Equal(["continue", "revise_task"], Unblock.OptionsFor(Asking(".git/config", "src/*.ts"), TaskTier.Normal).Select(o => o.Id));
    }

    [Fact]
    public void OptionsFor_Question_NeverOffersTheGrant()
    {
        var question = Asking("docs/api.md") with { NeedsYou = [new NeedsYouRecord(NeedsYouKind.Question, "question: A or B?", At)] };

        Assert.Equal(["continue", "revise_task"], Unblock.OptionsFor(question, TaskTier.Normal).Select(o => o.Id));
    }

    [Fact]
    public void Apply_AllowFiles_GrantsOnlyTheAllowedExactPathsAndResumes()
    {
        var applied = Unblock.Apply(Asking("docs/api.md", ".github/workflows/ci.yml", "CHANGELOG.md"), TaskTier.Normal, Unblock.AllowFilesId, null, At).Value;

        Assert.Equal(DeliveryTaskStatus.InProgress, applied.Status);
        Assert.Null(applied.ResumeStatus);
        var grant = Assert.Single(applied.ScopeGrants);
        Assert.Equal(["docs/api.md", "CHANGELOG.md"], grant.Paths);
        Assert.Equal(At, grant.At);
        Assert.Equal(["docs/api.md", "CHANGELOG.md"], ScopeGrants.Granted(applied));
        Assert.Equal("These paths were not allowed and must stay unchanged: .github/workflows/ci.yml.", applied.Note);
    }

    [Fact]
    public void Apply_AllowFiles_EverythingAllowed_KeepsTheHumansNoteAsIs()
    {
        Assert.Equal("go", Unblock.Apply(Asking("docs/api.md"), TaskTier.Normal, Unblock.AllowFilesId, "go", At).Value.Note);
        Assert.Null(Unblock.Apply(Asking("docs/api.md"), TaskTier.Normal, Unblock.AllowFilesId, null, At).Value.Note);
    }

    [Fact]
    public void Apply_AllowFiles_WithNothingGrantable_IsRefused()
    {
        var refused = Unblock.Apply(Asking(".git/config"), TaskTier.Normal, Unblock.AllowFilesId, null, At);

        Assert.Equal(ScopeGrants.NothingToGrant, refused.Error.Code);
        Assert.Contains(".git/config (grant_protected_path)", refused.Error.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("retry")]
    [InlineData("retry_higher_tier")]
    [InlineData("revise_task")]
    public void Apply_ReopenAfterAGrant_KeepsTheGrant(string option)
    {
        var granted = Unblock.Apply(Asking("docs/api.md"), TaskTier.Normal, Unblock.AllowFilesId, null, At).Value;
        var blocked = granted with
        {
            Status = DeliveryTaskStatus.Blocked,
            Block = new BlockInfo("rejections", BlockClass.Quality, "x"),
            AttemptLog = [new AttemptRecord(1, TaskTier.Normal, "m", At)],
        };

        var reopened = Unblock.Apply(blocked, TaskTier.Normal, option, "note").Value;

        Assert.Equal(["docs/api.md"], ScopeGrants.Granted(reopened));
    }

    [Fact]
    public void Granted_SavedAndLoaded_RoundTripsThroughTheStateFile()
    {
        var task = Unblock.Apply(Asking("docs/api.md"), TaskTier.Normal, Unblock.AllowFilesId, null, At).Value;
        var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(task, DeliveryJson.Options);

        var loaded = System.Text.Json.JsonSerializer.Deserialize<TaskState>(bytes, DeliveryJson.Options)!;

        Assert.Equal(["docs/api.md"], ScopeGrants.Granted(loaded));
        Assert.Contains("\"scope_grants\"", System.Text.Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
    }

    private static async Task<bool> Allowed(IReadOnlyList<string> granted, string path, string? real = null) =>
        (await new ScopeWriteGate(["src/**"], granted: granted)
            .CheckWriteAsync(new WriteGateRequest("write_file", path, "task scope") { RealRelativePath = real }, default)).Allowed;

    [Theory]
    [InlineData("docs/api.md", true)]
    [InlineData("docs/api.md.bak", false)]
    [InlineData("docs/other.md", false)]
    [InlineData("docs/api.md/x", false)]
    [InlineData("api.md", false)]
    [InlineData("src/a.ts", true)] // the task's own scope still applies
    public async Task Gate_GrantedPath_IsInScopeAsAnExactPathOnly(string path, bool allowed)
    {
        Assert.Equal(allowed, await Allowed(["docs/api.md"], path));
    }

    [Fact]
    public async Task Gate_GrantedLinkToAnotherFile_IsRefused_LTP041()
    {
        Assert.False(await Allowed(["docs/api.md"], "docs/api.md", real: "lib/secret.txt"));
    }

    [Fact]
    public async Task Gate_GrantNeverOpensTheAppFolder_DLV024()
    {
        Assert.False(await Allowed([".kodemancer/state/S1.json"], ".kodemancer/state/S1.json"));
    }

    [Fact]
    public async Task Gate_RefusalNamesTheGrantedFiles()
    {
        var d = await new ScopeWriteGate(["src/**"], granted: ["docs/api.md"]).CheckWriteAsync(new WriteGateRequest("write_file", "lib/x.txt", "task scope"), default);

        Assert.Contains("allowed by the person: `docs/api.md`", d.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Brief_Granted_ListsTheFilesTheHumanAllowed()
    {
        var brief = ExecutorBrief.Build(new BriefInput(ExecutorBriefTests.Task(scope: ["src/**"]), [], []) { Granted = ["docs/api.md"] });

        Assert.Contains("## Files the human allowed for this task (outside the scope; these exact paths only)\n- `docs/api.md`", brief, StringComparison.Ordinal);
    }
}
